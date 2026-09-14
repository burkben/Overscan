"""Integration tests: the real client against an independent DTLS server.

These are the tests that would have caught the two bugs that actually happened
while this was written -- the wrong cipher-suite code point, and resetting
message_seq after the cookie exchange.  Neither is visible from a unit test,
because both are about agreeing with another implementation.

Skipped, not failed, where no OpenSSL 3 is installed: macOS ships LibreSSL,
which has no DTLS-PSK server.
"""

from __future__ import annotations

import json
import os
import socket
import subprocess
import sys
import threading
import time
import unittest

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from huesync import huestream  # noqa: E402
from huesync.config import Config  # noqa: E402
from huesync.dtls import DtlsError, DtlsPskClient  # noqa: E402
from huesync.service import SyncService  # noqa: E402
from tests import mock_bridge  # noqa: E402

OPENSSL = mock_bridge.openssl_binary()
requires_openssl = unittest.skipIf(
    OPENSSL is None,
    "needs OpenSSL 3 for a DTLS-PSK server (macOS system openssl is LibreSSL)")


class DtlsPskServer:
    """`openssl s_server` as a DTLS-PSK peer, with its received data captured."""

    def __init__(self, identity: str, psk_hex: str):
        self.identity = identity
        self.psk_hex = psk_hex
        self.port = mock_bridge.free_port(socket.SOCK_DGRAM)
        self.proc = None
        self._buf = bytearray()
        self._reader = None

    def __enter__(self):
        self.proc = subprocess.Popen(
            [OPENSSL, "s_server", "-dtls1_2", "-listen",
             "-accept", str(self.port), "-nocert",
             "-psk_identity", self.identity, "-psk", self.psk_hex,
             "-cipher", "PSK-AES128-GCM-SHA256", "-quiet"],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL)

        def pump():
            while True:
                chunk = self.proc.stdout.read(1)
                if not chunk:
                    return
                self._buf += chunk

        self._reader = threading.Thread(target=pump, daemon=True)
        self._reader.start()
        time.sleep(0.6)
        return self

    def __exit__(self, *exc):
        if self.proc is None:
            return
        self.proc.terminate()
        try:
            self.proc.wait(timeout=3)
        except subprocess.TimeoutExpired:
            self.proc.kill()
            self.proc.wait(timeout=3)
        for pipe in (self.proc.stdin, self.proc.stdout):
            if pipe is not None:
                try:
                    pipe.close()
                except OSError:
                    pass

    @property
    def received(self) -> bytes:
        return bytes(self._buf)


@requires_openssl
class TestDtlsHandshake(unittest.TestCase):
    IDENTITY = "huesync-test-identity"
    PSK_HEX = "0123456789abcdef0123456789abcdef"

    def test_handshake_and_application_data(self):
        with DtlsPskServer(self.IDENTITY, self.PSK_HEX) as server:
            client = DtlsPskClient("127.0.0.1", server.port,
                                   self.IDENTITY.encode(),
                                   bytes.fromhex(self.PSK_HEX))
            client.connect()
            self.assertTrue(client.connected)
            client.send(b"first\n")
            client.send(b"second\n")
            time.sleep(0.8)
            client.close()
            self.assertIn(b"first", server.received)
            self.assertIn(b"second", server.received)

    def test_many_records_in_sequence(self):
        """Record sequence numbers and GCM nonces must keep advancing; a reused
        nonce or a stalled counter would show up as dropped records here."""
        with DtlsPskServer(self.IDENTITY, self.PSK_HEX) as server:
            with DtlsPskClient("127.0.0.1", server.port, self.IDENTITY.encode(),
                               bytes.fromhex(self.PSK_HEX)) as client:
                for i in range(200):
                    client.send(b"%04d\n" % i)
                    time.sleep(0.002)
                time.sleep(1.0)
            got = server.received
        # UDP on loopback should not lose anything, but assert on the shape
        # rather than on perfection.
        self.assertIn(b"0000", got)
        self.assertIn(b"0199", got)
        self.assertGreater(got.count(b"\n"), 190)

    def test_wrong_psk_is_rejected(self):
        with DtlsPskServer(self.IDENTITY, self.PSK_HEX) as server:
            client = DtlsPskClient("127.0.0.1", server.port,
                                   self.IDENTITY.encode(),
                                   bytes.fromhex("ffffffffffffffffffffffffffffffff"),
                                   timeout=6.0)
            with self.assertRaises(DtlsError):
                client.connect()


def parse_huestream_stream(blob: bytes):
    """Recover whole HueStream messages from a byte stream.

    `s_server` writes application data as an undelimited stream, so messages are
    found by magic and fixed length rather than assumed to be framed.
    """
    out = []
    idx = 0
    while True:
        idx = blob.find(huestream.HEADER_MAGIC, idx)
        if idx < 0:
            return out
        rest = blob[idx:]
        # Try each plausible channel count; the configuration id gives a strong
        # check that the length guess was right.
        for n in range(1, huestream.MAX_CHANNELS + 1):
            size = huestream.HEADER_SIZE + n * huestream.CHANNEL_RECORD_SIZE
            if len(rest) < size:
                break
            candidate = rest[:size]
            nxt = blob.find(huestream.HEADER_MAGIC, idx + 1)
            if nxt >= 0 and nxt - idx != size:
                continue
            try:
                out.append(huestream.decode(candidate))
            except huestream.HueStreamError:
                continue
            break
        idx += 1


@requires_openssl
class TestEndToEnd(unittest.TestCase):
    """The whole service, driven by a simulated TV, against a mock bridge.

    This is the acceptance test for WP3: after the service starts, and with no
    further intervention, the bridge receives HueStream frames at 25 Hz that
    follow what the TV is sending at 15 fps.
    """

    RUN_SECONDS = 6.0
    TV_FPS = 15.0

    def setUp(self):
        self.bridge = mock_bridge.MockBridge()
        self.bridge.start_https()
        self.bridge.start_stream_endpoint(OPENSSL)
        self.udp_port = mock_bridge.free_port(socket.SOCK_DGRAM)

        self.config = Config({
            "bridge": {
                "ip": "127.0.0.1",
                "id": mock_bridge.BRIDGE_ID,
                "username": mock_bridge.USERNAME,
                "clientkey": mock_bridge.CLIENTKEY,
                "https_port": self.bridge.https_port,
                "stream_port": self.bridge.stream_port,
            },
            "area": {"id": mock_bridge.AREA_ID, "name": "Mock TV area"},
            "input": {"port": self.udp_port, "bind": "127.0.0.1"},
            "output": {"rate_hz": 25.0, "stats_interval_s": 1e9},
        }, path=os.path.join(self.bridge.tmpdir, "hue.json"))

    def tearDown(self):
        self.bridge.stop()

    def _run_service_with_tv(self):
        service = SyncService(self.config)
        thread = threading.Thread(target=service.run, daemon=True)
        thread.start()

        tv = subprocess.Popen(
            [sys.executable,
             os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
                          "tools", "edge_sim.py"),
             "--host", "127.0.0.1", "--port", str(self.udp_port),
             "--fps", str(self.TV_FPS), "--pattern", "bars",
             "--duration", str(self.RUN_SECONDS)],
            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            time.sleep(self.RUN_SECONDS)
        finally:
            tv.terminate()
            try:
                tv.wait(timeout=5)
            except subprocess.TimeoutExpired:
                tv.kill()
                tv.wait(timeout=5)
            service.stop()
            thread.join(timeout=10)
        if os.environ.get("HUESYNC_TEST_VERBOSE"):
            print("\n    " + service.stats.line(service.receiver.frames_received))
        return service

    def test_streams_each_captured_frame_promptly(self):
        service = self._run_service_with_tv()

        self.assertEqual(self.bridge.stream_started, 1,
                         "the service must start the entertainment stream itself")
        self.assertEqual(self.bridge.stream_stopped, 1,
                         "and hand the lights back on shutdown")

        messages = parse_huestream_stream(self.bridge.stream_bytes())
        self.assertGreater(len(messages), 0, "the bridge received no HueStream data")

        # Rate: 25 Hz over the run, with generous tolerance for process startup
        # and the DTLS handshake eating into the window.
        # Measure against the sender's own window, not the wall clock of the
        # whole test, which also contains process start-up and the handshake.
        streaming_seconds = service.stats.ended - service.stats.started
        rate = len(messages) / streaming_seconds

        # The contract is a *cap*, not a target. The bridge holds the last frame
        # it received and applies it at each of its own Zigbee slots, so sending
        # a captured frame once, promptly, conveys everything a stream of
        # repeats would -- and repeating at the cap costs latency, because a
        # send at every period boundary re-anchors the phase and makes the next
        # fresh frame wait for it.
        self.assertLessEqual(rate, 25.0 * 1.1,
                             "send rate %.1f Hz exceeds the 25 Hz cap; the "
                             "bridge would discard the surplus" % rate)
        self.assertGreater(rate, self.TV_FPS * 0.7,
                           "send rate %.1f Hz is well below the %.1f fps source"
                           % (rate, self.TV_FPS))

        # Content: every message addresses our area and all nine channels.
        cfg_id, channels = messages[len(messages) // 2]
        self.assertEqual(cfg_id, mock_bridge.AREA_ID)
        self.assertEqual([c[0] for c in channels], list(range(9)))

        # Decoupling still holds, but is now visible as freshness rather than
        # repeat count: nearly every send should carry a frame not sent before.
        self.assertGreater(service.stats.fresh, 0,
                           "no fresh frames reached the sender")
        fresh_rate = service.stats.fresh / self.RUN_SECONDS
        self.assertGreater(fresh_rate, self.TV_FPS * 0.6,
                           "only %.1f of %.1f captured frames per second reached "
                           "the bridge" % (fresh_rate, self.TV_FPS))

        # Staleness is the point of the change. Sending on arrival should put
        # the mean age at send time far inside one capture interval -- under the
        # old fixed-phase scheme it sat at roughly half a send period on top of
        # however long the frame had been waiting.
        carried = service.stats.fresh + service.stats.repeats
        mean_age = service.stats.age_total / carried
        self.assertLess(mean_age, 0.5 / self.TV_FPS,
                        "mean frame age at send time is %.0f ms, which is more "
                        "than half a capture interval" % (mean_age * 1000))

    def test_transition_time_is_zeroed_on_every_light(self):
        self._run_service_with_tv()
        expected = {s["rid"] for s in self.bridge.area["light_services"]}
        self.assertEqual(set(self.bridge.transition_zero_lights), expected,
                         "every light in the area must be set to an instant "
                         "transition before streaming starts")
        # And it must happen before the stream starts, or the first second smears.
        puts = [p for p in self.bridge.requests if p[0] == "PUT"]
        first_start = next(i for i, p in enumerate(puts)
                           if (p[2] or {}).get("action") == "start")
        # Specifically the zeroing writes. The restore at the end of a session
        # also carries `dynamics` -- with a 400 ms duration, deliberately -- so
        # matching on the key alone would find that instead and compare the
        # wrong end of the run.
        last_dynamics = max(i for i, p in enumerate(puts)
                            if ((p[2] or {}).get("dynamics") or {}).get("duration") == 0)
        self.assertLess(last_dynamics, first_start)


class TestBridgeIdentity(unittest.TestCase):
    """Certificate pinning, without needing the DTLS half."""

    def setUp(self):
        self.bridge = mock_bridge.MockBridge()
        self.bridge.start_https()

    def tearDown(self):
        self.bridge.stop()

    def test_reads_config_and_extracts_the_common_name(self):
        from huesync import bridge as bridge_mod
        info = bridge_mod.unauthenticated_config("127.0.0.1",
                                                 port=self.bridge.https_port)
        self.assertEqual(info["bridgeid"].lower(), mock_bridge.BRIDGE_ID)

        der = bridge_mod.fetch_certificate("127.0.0.1", port=self.bridge.https_port)
        # Must be the *subject* CN. A bridge certificate also carries an issuer
        # CN of "root-bridge", which comes first in the encoding and identifies
        # no particular bridge.
        self.assertEqual(bridge_mod.certificate_common_name(der).lower(),
                         mock_bridge.BRIDGE_ID)
        self.assertNotEqual(bridge_mod.certificate_common_name(der).lower(),
                            "root-bridge")

    def test_pin_mismatch_is_refused(self):
        from huesync import bridge as bridge_mod
        client = bridge_mod.Bridge("127.0.0.1", bridge_id=mock_bridge.BRIDGE_ID,
                                   cert_fingerprint="00" * 32,
                                   port=self.bridge.https_port)
        with self.assertRaises(bridge_mod.CertificatePinMismatch):
            client.verify_identity()

    def test_pin_match_is_accepted(self):
        from huesync import bridge as bridge_mod
        der = bridge_mod.fetch_certificate("127.0.0.1", port=self.bridge.https_port)
        client = bridge_mod.Bridge(
            "127.0.0.1", bridge_id=mock_bridge.BRIDGE_ID,
            cert_fingerprint=bridge_mod.certificate_fingerprint(der),
            port=self.bridge.https_port)
        self.assertEqual(client.verify_identity(),
                         bridge_mod.certificate_fingerprint(der))

    def test_pairing_waits_for_the_link_button(self):
        from huesync import bridge as bridge_mod
        self.bridge.require_link_button = True
        client = bridge_mod.Bridge("127.0.0.1", bridge_id=mock_bridge.BRIDGE_ID,
                                   port=self.bridge.https_port)
        with self.assertRaises(bridge_mod.LinkButtonNotPressed):
            client.pair()
        with self.assertRaises(bridge_mod.LinkButtonNotPressed):
            client.pair()
        username, clientkey = client.pair()
        self.assertEqual(username, mock_bridge.USERNAME)
        self.assertEqual(clientkey.lower(), mock_bridge.CLIENTKEY)


if __name__ == "__main__":
    unittest.main()


@requires_openssl
class TestIdleBehaviour(unittest.TestCase):
    """What the service does when the TV is not sending.

    Two failure modes are easy to write and hard to notice: seizing the lights
    and holding them at black while the TV is off, and -- once the idle release
    exists -- releasing and immediately re-taking them in a tight loop, which
    hammers the bridge and flickers the room.
    """

    def setUp(self):
        self.bridge = mock_bridge.MockBridge()
        self.bridge.start_https()
        self.bridge.start_stream_endpoint(OPENSSL)
        self.udp_port = mock_bridge.free_port(socket.SOCK_DGRAM)
        self.config = Config({
            "bridge": {
                "ip": "127.0.0.1", "id": mock_bridge.BRIDGE_ID,
                "username": mock_bridge.USERNAME,
                "clientkey": mock_bridge.CLIENTKEY,
                "https_port": self.bridge.https_port,
                "stream_port": self.bridge.stream_port,
            },
            "area": {"id": mock_bridge.AREA_ID},
            "input": {"port": self.udp_port, "bind": "127.0.0.1"},
            "output": {"rate_hz": 25.0, "stats_interval_s": 1e9,
                       "idle_after_s": 0.5, "idle_fade_ms": 200.0,
                       "release_after_idle_s": 1.5},
        }, path=os.path.join(self.bridge.tmpdir, "hue.json"))

    def tearDown(self):
        self.bridge.stop()

    def _send_frames(self, seconds):
        sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        end = time.time() + seconds
        payload = bytes([16, 9]) + bytes([120, 40, 200] * 50)
        while time.time() < end:
            sock.sendto(payload, ("127.0.0.1", self.udp_port))
            time.sleep(1 / 15.0)
        sock.close()

    def test_does_not_take_the_lights_until_the_tv_sends(self):
        service = SyncService(self.config)
        thread = threading.Thread(target=service.run, daemon=True)
        thread.start()
        try:
            time.sleep(3.0)
            self.assertEqual(self.bridge.stream_started, 0,
                             "the area was seized while the TV was silent; the "
                             "lights would be held at black")
            self._send_frames(1.5)
            time.sleep(0.8)
            self.assertEqual(self.bridge.stream_started, 1)
        finally:
            service.stop()
            thread.join(timeout=10)

    def test_releases_when_the_tv_stops_and_resumes_when_it_returns(self):
        service = SyncService(self.config)
        thread = threading.Thread(target=service.run, daemon=True)
        thread.start()
        try:
            self._send_frames(1.5)
            time.sleep(0.5)
            self.assertEqual(self.bridge.stream_started, 1)

            # Silence for longer than release_after_idle_s: the lights go back.
            time.sleep(3.5)
            self.assertEqual(self.bridge.stream_stopped, 1)
            # And critically, it must not have re-taken them meanwhile. Without
            # the wait-for-frames gate this is a start/stop loop running as fast
            # as the bridge will answer.
            self.assertEqual(self.bridge.stream_started, 1,
                             "the service re-took the lights while the TV was "
                             "still silent (%d starts)" % self.bridge.stream_started)

            self._send_frames(1.5)
            time.sleep(0.8)
            self.assertEqual(self.bridge.stream_started, 2,
                             "the service did not resume when frames returned")
        finally:
            service.stop()
            thread.join(timeout=10)

    def test_switching_off_releases_the_lights_immediately(self):
        """Off has to mean off while the television is still playing.

        The sender loop used to test `enabled` only between sessions, so a
        switch-off during a film changed nothing: the loop went on streaming and
        the area was only released when `release_after_idle_s` expired -- a full
        minute, and only once the frames had stopped as well. Throughout it the
        bridge still regarded us as the area's owner, so the Hue app could not
        drive those lights either. The three seconds asserted here are an order
        of magnitude inside that window.
        """
        service = SyncService(self.config)
        thread = threading.Thread(target=service.run, daemon=True)
        thread.start()
        feeder = threading.Thread(target=self._send_frames, args=(8.0,),
                                  daemon=True)
        feeder.start()
        try:
            time.sleep(1.5)
            self.assertEqual(self.bridge.stream_started, 1,
                             "the test never got as far as streaming")

            service.pause("test")
            deadline = time.time() + 3.0
            while time.time() < deadline and self.bridge.stream_stopped < 1:
                time.sleep(0.05)
            self.assertEqual(
                self.bridge.stream_stopped, 1,
                "the area was still held 3s after being switched off, with "
                "frames still arriving; the Hue app cannot touch these lights "
                "until we let go")

            # And it stays released: nothing may re-take the area while off.
            time.sleep(1.0)
            self.assertEqual(self.bridge.stream_started, 1)
        finally:
            service.stop()
            thread.join(timeout=10)
            feeder.join(timeout=10)

    def test_the_lights_go_back_to_how_they_were_found(self):
        """Handing the area back is not the same as putting the lights back."""
        before = {rid: json.loads(json.dumps(light))
                  for rid, light in self.bridge.lights.items()}
        service = SyncService(self.config)
        thread = threading.Thread(target=service.run, daemon=True)
        thread.start()
        try:
            self._send_frames(1.5)
            time.sleep(0.5)
            self.assertEqual(self.bridge.stream_started, 1)
            service.pause("test")
            deadline = time.time() + 3.0
            while time.time() < deadline and not self.bridge.light_writes:
                time.sleep(0.05)
        finally:
            service.stop()
            thread.join(timeout=10)

        written = dict(self.bridge.light_writes)
        self.assertEqual(set(written), set(before),
                         "not every light in the area was restored")

        for rid, body in written.items():
            was = before[rid]
            self.assertEqual(body["on"]["on"], was["on"]["on"],
                             "%s came back on the wrong power state" % rid)
            self.assertNotEqual(
                body.get("dynamics", {}).get("duration"), 0,
                "%s snapped back instantly; the restore is the one change here "
                "that should be a fade" % rid)
            if not was["on"]["on"]:
                # The light was off. Writing brightness or colour to it would
                # switch it on, which is the single worst way to fail here.
                self.assertNotIn("dimming", body)
                self.assertNotIn("color", body)
                self.assertNotIn("color_temperature", body)
                continue
            self.assertAlmostEqual(body["dimming"]["brightness"],
                                   was["dimming"]["brightness"], places=3)
            if was["color_temperature"]["mirek_valid"]:
                self.assertEqual(body["color_temperature"]["mirek"],
                                 was["color_temperature"]["mirek"],
                                 "a white light was restored as an xy colour")
                self.assertNotIn("color", body)
            else:
                self.assertAlmostEqual(body["color"]["xy"]["x"],
                                       was["color"]["xy"]["x"], places=4)
                self.assertAlmostEqual(body["color"]["xy"]["y"],
                                       was["color"]["xy"]["y"], places=4)

    def test_holding_freezes_the_lights_on_the_last_picture(self):
        """The control screen is itself something the camera sees.

        Capture cannot tell an app from a film, so with the panel open the room
        follows the panel -- which is dark. Holding keeps the last colours the
        programme produced, and must not let the idle fade or the release timer
        run while it does.
        """
        seen = []
        service = SyncService(self.config, on_frame=lambda c: seen.append(c))
        thread = threading.Thread(target=service.run, daemon=True)
        thread.start()
        try:
            self._send_frames(1.5)
            time.sleep(0.4)
            self.assertTrue(seen, "nothing was ever rendered")
            frozen_at = len(seen)

            service.hold(5.0)
            # Feed a completely different picture for longer than both
            # idle_after_s and release_after_idle_s.
            sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
            payload = bytes([16, 9]) + bytes([255, 0, 0] * 50)
            end = time.time() + 2.5
            while time.time() < end:
                sock.sendto(payload, ("127.0.0.1", self.udp_port))
                time.sleep(1 / 15.0)
            sock.close()

            self.assertEqual(len(seen), frozen_at,
                             "the hold let new pictures through")
            self.assertEqual(self.bridge.stream_stopped, 0,
                             "the release timer ran during a hold; the lights "
                             "were dropped while the panel was open")

            service.release_hold()
            time.sleep(0.5)
            self._send_frames(0.8)
            time.sleep(0.4)
            self.assertGreater(len(seen), frozen_at,
                               "the lights never thawed")
        finally:
            service.stop()
            thread.join(timeout=10)

    def test_a_hold_expires_on_its_own(self):
        """A television that is switched off mid-hold must not freeze the room
        for ever. The hold is a lease, so it lapses with nobody to renew it."""
        service = SyncService(self.config)
        service.hold(0.3)
        self.assertTrue(service.holding)
        time.sleep(0.5)
        self.assertFalse(service.holding)


class TestLightResolution(unittest.TestCase):
    def setUp(self):
        self.bridge = mock_bridge.MockBridge()
        self.bridge.start_https()

    def tearDown(self):
        self.bridge.stop()

    def _client(self):
        from huesync import bridge as bridge_mod
        return bridge_mod.Bridge("127.0.0.1",
                                 application_key=mock_bridge.USERNAME,
                                 bridge_id=mock_bridge.BRIDGE_ID,
                                 port=self.bridge.https_port)

    def test_uses_light_services_when_present(self):
        client = self._client()
        ids = client.light_ids_for(self.bridge.area)
        self.assertEqual(set(ids),
                         {s["rid"] for s in self.bridge.area["light_services"]})

    def test_falls_back_through_entertainment_services(self):
        """Older firmware omits light_services. The fallback must go via the
        entertainment resources -- channel members are entertainment services,
        never lights, so filtering members on rtype == "light" resolves
        nothing."""
        expected = {s["rid"] for s in self.bridge.area["light_services"]}
        del self.bridge.area["light_services"]
        ids = self._client().light_ids_for(self.bridge.area)
        self.assertEqual(set(ids), expected)


class TestControlServer(unittest.TestCase):
    """The HTTP control surface: power, settings, and what it must not reveal."""

    def setUp(self):
        from huesync import webui
        self.webui = webui
        self.port = mock_bridge.free_port()
        self.config = Config({
            "bridge": {"ip": "192.168.1.2", "id": "abc",
                       "username": "SECRET-USERNAME",
                       "clientkey": "0123456789abcdef0123456789abcdef"},
            "area": {"id": "area-1", "name": "Synthetic cinema"},
            "input": {"port": mock_bridge.free_port(socket.SOCK_DGRAM),
                      "respond_to_discovery": False},
            "web": {"enabled": True, "port": self.port, "bind": "127.0.0.1"},
        }, path=os.path.join(mock_bridge.tempfile.mkdtemp(), "hue.json"))
        self.service = SyncService(self.config)
        self.assertTrue(self.service.control.start())

    def tearDown(self):
        self.service.control.stop()

    def _get(self, path):
        import urllib.request
        with urllib.request.urlopen("http://127.0.0.1:%d%s" % (self.port, path),
                                    timeout=5) as r:
            return r.status, r.read().decode()

    def _post(self, path, payload):
        import urllib.request
        req = urllib.request.Request(
            "http://127.0.0.1:%d%s" % (self.port, path),
            data=json.dumps(payload).encode(),
            headers={"Content-Type": "application/json"}, method="POST")
        try:
            with urllib.request.urlopen(req, timeout=5) as r:
                return r.status, json.loads(r.read().decode())
        except urllib.error.HTTPError as e:
            return e.code, json.loads(e.read().decode())

    def test_never_serves_the_pre_shared_key(self):
        """The clientkey is the PSK; anyone holding it can drive the lights
        directly. The page is unauthenticated, so this is the boundary."""
        for path in ("/", "/api/status", "/api/mapping"):
            _, body = self._get(path)
            self.assertNotIn("SECRET-USERNAME", body, "%s leaked the username" % path)
            self.assertNotIn("0123456789abcdef", body, "%s leaked the PSK" % path)

    def test_status_reports_the_essentials(self):
        _, body = self._get("/api/status")
        s = json.loads(body)
        self.assertTrue(s["enabled"])
        self.assertEqual(s["area"]["name"], "Synthetic cinema")
        self.assertEqual(s["bridge"]["ip"], "192.168.1.2")
        self.assertIn("send_hz", s["output"])

    def test_power_off_and_on(self):
        code, s = self._post("/api/power", {"enabled": False})
        self.assertEqual(code, 200)
        self.assertFalse(s["enabled"])
        self.assertFalse(self.service.enabled)
        self.assertTrue(s["paused_reason"])

        _, s = self._post("/api/power", {"enabled": True})
        self.assertTrue(s["enabled"])
        self.assertTrue(self.service.enabled)

    def test_power_rejects_nonsense(self):
        code, s = self._post("/api/power", {"enabled": "yes please"})
        self.assertEqual(code, 400)
        self.assertIn("error", s)
        self.assertTrue(self.service.enabled, "a bad request changed the state")

    def test_settings_round_trip_and_persist(self):
        _, s = self._post("/api/settings", {"brightness": 0.4, "fit": "stretch"})
        self.assertIn("brightness", s["changed"])
        self.assertIn("fit", s["changed"])
        self.assertAlmostEqual(s["settings"]["brightness"], 0.4)
        reloaded = Config.load(self.config.path)
        self.assertAlmostEqual(float(reloaded.output["brightness"]), 0.4)
        self.assertEqual(reloaded.output["fit"], "stretch")

    def test_settings_clamp_and_validate(self):
        _, s = self._post("/api/settings", {"brightness": 5})
        self.assertAlmostEqual(s["settings"]["brightness"], 1.0)
        code, s = self._post("/api/settings", {"fit": "squish"})
        self.assertIn("error", s)

    def test_changing_fit_rebuilds_the_zone_map(self):
        """The weight matrix is precomputed, so a fit change that did not drop
        it would report the new setting while still using the old mapping."""
        self.service._zone_map = object()
        self._post("/api/settings", {"fit": "stretch"})
        self.assertIsNone(self.service._zone_map)

    def test_page_is_self_contained(self):
        """It has to work on a phone on a LAN with no internet, so nothing may
        be fetched from outside at load time."""
        _, page = self._get("/")
        for token in ("http://", "https://", "cdn", "<script src"):
            self.assertNotIn(token, page.lower().replace('"http://127.0.0.1"', ""),
                             "page references %r" % token)

    def test_unknown_paths_404(self):
        import urllib.request, urllib.error
        with self.assertRaises(urllib.error.HTTPError) as cm:
            urllib.request.urlopen("http://127.0.0.1:%d/nope" % self.port, timeout=5)
        self.assertEqual(cm.exception.code, 404)

    def test_a_busy_port_does_not_take_the_service_down(self):
        second = self.webui.ControlServer(self.service, port=self.port,
                                          bind="127.0.0.1")
        self.assertFalse(second.start())

    def test_off_survives_a_restart(self):
        """An off switch that turns itself back on when the service restarts is
        not an off switch. This is the whole point of persisting it."""
        self._post("/api/power", {"enabled": False})
        revived = SyncService(Config.load(self.config.path))
        try:
            self.assertFalse(revived.enabled,
                             "the service came back up driving the lights")
            self.assertTrue(revived.paused_reason)
        finally:
            revived.stop()

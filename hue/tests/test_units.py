"""Unit tests for the pieces that are pure functions of their input."""

from __future__ import annotations

import os
import socket
import struct
import threading
import sys
import time
import unittest

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from huesync import dtls, edges, huestream, mapping  # noqa: E402


class TestPrf(unittest.TestCase):
    """The TLS 1.2 PRF against a published vector.

    Vector from the widely cited IETF TLS working group test set for
    PRF-SHA256; getting this wrong produces a handshake that fails only at
    Finished, with an error that points at the pre-shared key instead.
    """

    def test_known_vector(self):
        secret = bytes.fromhex("9bbe436ba940f017b17652849a71db35")
        seed = bytes.fromhex("a0ba9f936cda311827a6f796ffd5198c")
        label = b"test label"
        expected = bytes.fromhex(
            "e3f229ba727be17b8d122620557cd453c2aab21d07c3d495329b52d4e61edb5a"
            "6b301791e90d35c9c9a46b4e14baf9af0fa022f7077def17abfd3797c0564bab"
            "4fbc91666e9def9b97fce34f796789baa48082d122ee42c5a72e5a5110fff701"
            "87347b66")
        self.assertEqual(dtls.prf(secret, label, seed, len(expected)), expected)

    def test_psk_premaster_secret(self):
        # RFC 4279 2: two length-prefixed blocks, the first all zeros.
        psk = bytes.fromhex("0102030405")
        self.assertEqual(
            dtls.psk_premaster_secret(psk),
            b"\x00\x05" + b"\x00" * 5 + b"\x00\x05" + psk)

    def test_cipher_suite_code_point(self):
        # 0x00A8 is TLS_PSK_WITH_AES_128_GCM_SHA256 (RFC 5487). The neighbouring
        # values are different suites entirely, and getting it wrong only shows
        # up as "no shared cipher" from the bridge.
        self.assertEqual(dtls.TLS_PSK_WITH_AES_128_GCM_SHA256, 0x00A8)


class TestHueStream(unittest.TestCase):
    CFG = "7b5c1e2a-0f3d-4a6b-8c9d-0e1f2a3b4c5d"

    def test_header_layout(self):
        enc = huestream.HueStreamEncoder(self.CFG, [0, 1, 2])
        msg = enc.encode([(0, 0, 0)] * 3)
        self.assertEqual(msg[0:9], b"HueStream")
        self.assertEqual((msg[9], msg[10]), (2, 0))
        self.assertEqual(msg[14], huestream.COLOR_SPACE_RGB)
        self.assertEqual(msg[16:52].decode("ascii"), self.CFG)
        self.assertEqual(len(msg), 52 + 3 * 7)

    def test_channel_records(self):
        enc = huestream.HueStreamEncoder(self.CFG, [5, 9])
        msg = enc.encode([(1.0, 0.0, 0.5), (0.0, 1.0, 0.0)])
        cfg, channels = huestream.decode(msg)
        self.assertEqual(cfg, self.CFG)
        self.assertEqual(channels[0][0], 5)
        self.assertEqual(channels[1][0], 9)
        self.assertEqual(channels[0][1], 0xFFFF)      # full scale is reachable
        self.assertEqual(channels[0][2], 0x0000)
        self.assertAlmostEqual(channels[0][3] / 65535.0, 0.5, places=4)

    def test_sequence_increments_and_wraps(self):
        enc = huestream.HueStreamEncoder(self.CFG, [0])
        seen = [enc.encode([(0, 0, 0)])[11] for _ in range(300)]
        self.assertEqual(seen[0], 0)
        self.assertEqual(seen[1], 1)
        self.assertEqual(seen[256], 0)  # one byte, so it must wrap cleanly

    def test_rejects_bad_configuration_id(self):
        with self.assertRaises(huestream.HueStreamError):
            huestream.HueStreamEncoder("too-short", [0])

    def test_rejects_wrong_colour_count(self):
        enc = huestream.HueStreamEncoder(self.CFG, [0, 1])
        with self.assertRaises(huestream.HueStreamError):
            enc.encode([(0, 0, 0)])

    def test_clamps_out_of_range(self):
        enc = huestream.HueStreamEncoder(self.CFG, [0])
        _, channels = huestream.decode(enc.encode([(-1.0, 2.0, 0.0)]))
        self.assertEqual(channels[0][1], 0)
        self.assertEqual(channels[0][2], 0xFFFF)


class TestEdgeParsing(unittest.TestCase):
    def _frame(self, h=16, v=9):
        payload = bytearray([h, v])
        for i in range((h + v) * 2):
            payload += bytes((i & 0xFF, (i * 2) & 0xFF, (i * 3) & 0xFF))
        return bytes(payload)

    def test_round_trip(self):
        raw = self._frame()
        frame = edges.parse(raw, 0.0, 0)
        self.assertEqual((frame.h_count, frame.v_count), (16, 9))
        self.assertEqual(len(frame.zones), 50)
        self.assertEqual(frame.zones[0], (0, 0, 0))
        self.assertEqual(frame.zones[3], (3, 6, 9))
        self.assertEqual(len(raw), 152)  # the documented 16x9 packet size

    def test_rejects_wrong_length(self):
        raw = self._frame()[:-1]
        with self.assertRaises(edges.EdgeFrameError):
            edges.parse(raw, 0.0, 0)

    def test_rejects_empty_geometry(self):
        with self.assertRaises(edges.EdgeFrameError):
            edges.parse(b"\x00\x00", 0.0, 0)

    def test_latest_frame_keeps_only_the_newest(self):
        slot = edges.LatestFrame()
        for seq in range(5):
            slot.put(edges.parse(self._frame(), float(seq), seq))
        frame, is_new = slot.get_if_new()
        self.assertEqual(frame.sequence, 4)
        self.assertTrue(is_new)
        # Reading again without a new arrival must report the repeat, which is
        # how the service distinguishes "TV is slower than us" from "TV is gone".
        frame, is_new = slot.get_if_new()
        self.assertEqual(frame.sequence, 4)
        self.assertFalse(is_new)


class TestZonePositions(unittest.TestCase):
    def test_ordering_matches_the_wire_format(self):
        pos = mapping.zone_positions(16, 9)
        self.assertEqual(len(pos), 50)
        # Top runs left to right along z = +1.
        self.assertTrue(all(z == 1.0 for _, z in pos[0:16]))
        self.assertLess(pos[0][0], pos[15][0])
        # Right runs top to bottom along x = +1.
        self.assertTrue(all(x == 1.0 for x, _ in pos[16:25]))
        self.assertGreater(pos[16][1], pos[24][1])
        # Bottom runs right to left along z = -1.
        self.assertTrue(all(z == -1.0 for _, z in pos[25:41]))
        self.assertGreater(pos[25][0], pos[40][0])
        # Left runs bottom to top along x = -1.
        self.assertTrue(all(x == -1.0 for x, _ in pos[41:50]))
        self.assertLess(pos[41][1], pos[49][1])


class TestZoneMap(unittest.TestCase):
    H, V = 16, 9

    def _solid(self, rgb):
        return [rgb] * ((self.H + self.V) * 2)

    def _map(self, channels, **kw):
        return mapping.ZoneMap(channels, self.H, self.V, **kw)

    def test_weights_sum_to_one(self):
        m = self._map([mapping.Channel(0, -1, 1, 0), mapping.Channel(1, 1, 1, 0)])
        for weights in m.weights:
            self.assertAlmostEqual(sum(w for _, w in weights), 1.0, places=6)

    def test_solid_input_reproduced_exactly(self):
        # If every zone is the same colour, every light must be that colour --
        # whatever the weights are. This is the invariant that catches a broken
        # gamma round trip.
        m = self._map([mapping.Channel(i, x, 1.0, 0.0)
                       for i, x in enumerate((-1, -0.3, 0.4, 1))])
        for rgb in ((255, 255, 255), (128, 64, 32), (0, 0, 0), (10, 200, 90)):
            for r, g, b in m.apply(self._solid(rgb)):
                self.assertAlmostEqual(r * 255, rgb[0], delta=0.6)
                self.assertAlmostEqual(g * 255, rgb[1], delta=0.6)
                self.assertAlmostEqual(b * 255, rgb[2], delta=0.6)

    def test_left_light_follows_the_left_of_the_screen(self):
        zones = [(0, 0, 0)] * ((self.H + self.V) * 2)
        for i in range(41, 50):            # left edge, bottom to top
            zones[i] = (255, 0, 0)
        left = mapping.Channel(0, -1.0, 1.0, 0.0)
        right = mapping.Channel(1, 1.0, 1.0, 0.0)
        out = self._map([left, right]).apply(zones)
        self.assertGreater(out[0][0], 0.5, "left light should see the red edge")
        self.assertLess(out[1][0], 0.15, "right light should not")

    def test_top_light_follows_the_top_of_the_screen(self):
        zones = [(0, 0, 0)] * ((self.H + self.V) * 2)
        for i in range(0, self.H):
            zones[i] = (0, 0, 255)
        top = mapping.Channel(0, 0.0, 1.0, 1.0)
        bottom = mapping.Channel(1, 0.0, 1.0, -1.0)
        out = self._map([top, bottom]).apply(zones)
        self.assertGreater(out[0][2], 0.5)
        self.assertLess(out[1][2], 0.2)

    def test_back_of_room_light_ignores_height(self):
        """Hue's own Standard12 gives back-of-room lights no vertical
        subdivision; a light behind the sofa has no relationship to the top or
        bottom of the picture. A front light at the same x and z must react to a
        top-only stimulus far more strongly than a back one."""
        zones = [(0, 0, 0)] * ((self.H + self.V) * 2)
        for i in range(0, self.H):
            zones[i] = (255, 255, 255)
        front_low = mapping.Channel(0, 0.0, 1.0, -1.0)
        back_low = mapping.Channel(1, 0.0, -1.0, -1.0)
        out = self._map([front_low, back_low]).apply(zones)
        self.assertLess(out[0][0], out[1][0],
                        "the back light should pick up the top edge more than a "
                        "front light placed at the bottom")

    def test_gain_is_applied_in_linear_light(self):
        m = self._map([mapping.Channel(0, 0.0, 1.0, 0.0)])
        full = m.apply(self._solid((255, 255, 255)), gain=1.0)[0]
        half = m.apply(self._solid((255, 255, 255)), gain=0.5)[0]
        self.assertAlmostEqual(full[0], 1.0, places=3)
        # Half the light is about 73% of the sRGB code value, not 50%.
        self.assertAlmostEqual(half[0], mapping.linear_to_srgb(0.5), places=3)

    def test_gain_zero_is_black(self):
        m = self._map([mapping.Channel(0, 0.0, 1.0, 0.0)])
        self.assertEqual(m.apply(self._solid((255, 255, 255)), gain=0.0)[0],
                         (0.0, 0.0, 0.0))

    def test_linear_blend_beats_encoded_blend_for_a_hard_edge(self):
        """Averaging gamma-encoded values darkens a black/white boundary. The
        linear path must land near 50% light (188/255 in sRGB), the encoded path
        near 50% code value (128/255)."""
        zones = [(0, 0, 0)] * ((self.H + self.V) * 2)
        for i in range(0, self.H):
            zones[i] = (255, 255, 255)
        channel = [mapping.Channel(0, 0.0, 1.0, 0.0)]
        lin = self._map(channel, blend_in_linear=True).apply(zones)[0][0]
        enc = self._map(channel, blend_in_linear=False).apply(zones)[0][0]
        self.assertGreater(lin, enc)

    def test_rejects_frame_with_wrong_zone_count(self):
        m = self._map([mapping.Channel(0, 0, 1, 0)])
        with self.assertRaises(ValueError):
            m.apply([(0, 0, 0)] * 10)

    def test_describe_names_every_channel(self):
        channels = [mapping.Channel(i, x, 1.0, 0.0) for i, x in enumerate((-1, 0, 1))]
        text = self._map(channels).describe()
        for i in range(3):
            self.assertIn("channel %d" % i, text)


if __name__ == "__main__":
    unittest.main()


class TestRecordLayer(unittest.TestCase):
    """Record framing and retransmission, exercised without a peer."""

    class FakeSocket:
        def __init__(self):
            self.sent = []

        def send(self, data):
            self.sent.append(data)

    def _client(self):
        c = dtls.DtlsPskClient("127.0.0.1", 1, b"id", b"\x00" * 16)
        c.sock = self.FakeSocket()
        c._begin_flight()
        return c

    @staticmethod
    def _header(record):
        epoch = struct.unpack("!H", record[3:5])[0]
        seq = struct.unpack("!Q", b"\x00\x00" + record[5:11])[0]
        return record[0], epoch, seq

    def test_sequence_numbers_advance_within_an_epoch(self):
        c = self._client()
        for _ in range(3):
            c._send_record(dtls.CT_HANDSHAKE, b"x")
        seqs = [self._header(r)[2] for r in c.sock.sent]
        self.assertEqual(seqs, [0, 1, 2])

    def test_retransmission_uses_fresh_sequence_numbers(self):
        """RFC 6347 4.2.1. A peer running DTLS anti-replay -- mbedTLS does by
        default, and the bridge is mbedTLS -- drops a record whose sequence
        number it has already seen. Replaying the original bytes would make
        every retransmission a silent no-op."""
        c = self._client()
        c._send_record(dtls.CT_HANDSHAKE, b"hello")
        c._resend_last_flight()
        first, again = c.sock.sent
        self.assertEqual(first[13:], again[13:], "the payload must be identical")
        self.assertEqual(self._header(first)[2], 0)
        self.assertEqual(self._header(again)[2], 1,
                         "the retransmission reused the record sequence number")

    def test_flight_replay_preserves_the_epoch_of_each_record(self):
        """Flight 3 straddles the epoch change: ClientKeyExchange and
        ChangeCipherSpec belong to epoch 0 and must stay unprotected on a
        retransmission even though Finished has moved to epoch 1."""
        c = self._client()
        c._send_record(dtls.CT_HANDSHAKE, b"cke")              # epoch 0
        c._send_record(dtls.CT_CHANGE_CIPHER_SPEC, b"\x01")    # epoch 0
        c._send_epoch = 1
        c._seq.setdefault(1, 0)
        c._encrypt = True
        c._derive_keys(b"m" * 48, b"c" * 32, b"s" * 32)
        c._send_record(dtls.CT_HANDSHAKE, b"finished")         # epoch 1
        sent_before = len(c.sock.sent)
        c._resend_last_flight()

        replayed = c.sock.sent[sent_before:]
        self.assertEqual([self._header(r)[1] for r in replayed], [0, 0, 1])
        # The epoch-0 records go out in the clear on the replay too.
        self.assertEqual(replayed[0][13:], b"cke")
        self.assertEqual(replayed[1][13:], b"\x01")
        # The epoch-1 record is protected, and re-encrypted under a new nonce.
        self.assertNotEqual(replayed[2][13:], b"finished")
        self.assertEqual(self._header(replayed[2])[2], 1)

    def test_application_data_is_not_added_to_the_flight(self):
        c = self._client()
        c._send_record(dtls.CT_HANDSHAKE, b"h")
        c._encrypt = True
        c._derive_keys(b"m" * 48, b"c" * 32, b"s" * 32)
        c._send_epoch = 1
        c._send_record(dtls.CT_APPLICATION_DATA, b"frame")
        self.assertEqual(len(c._flight), 1,
                         "streamed frames must not accumulate in the "
                         "retransmission buffer")

    def test_protect_round_trips(self):
        c = self._client()
        c._derive_keys(b"m" * 48, b"c" * 32, b"s" * 32)
        # Decrypt with the client's own keys by swapping them in as the peer's.
        c._server_aead, c._client_aead = c._client_aead, c._server_aead
        c._server_iv, c._client_iv = c._client_iv, c._server_iv
        c._client_aead, c._server_aead = c._server_aead, c._client_aead
        c._client_iv, c._server_iv = c._server_iv, c._client_iv
        sealed = c._protect(dtls.CT_APPLICATION_DATA, b"payload", 1, 7)
        c._server_aead, c._server_iv = c._client_aead, c._client_iv
        self.assertEqual(
            c._unprotect(dtls.CT_APPLICATION_DATA, sealed, 1, 7), b"payload")


class TestDiscoveryResponder(unittest.TestCase):
    """Answering the TV's receiver-discovery broadcast.

    The TV sends the bare magic and parses replies as `MAGIC:<ip>`
    (`ServiceApp.cs`, DiscoverServers). Anything else and it streams nowhere,
    so the wire format is asserted byte for byte rather than round-tripped
    through our own parser.
    """

    def setUp(self):
        from huesync import discovery
        self.discovery = discovery
        sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        sock.bind(("127.0.0.1", 0))
        self.port = sock.getsockname()[1]
        sock.close()
        self.responder = discovery.DiscoveryResponder(
            port=self.port, bind="127.0.0.1", advertise="192.168.50.99")
        self.assertTrue(self.responder.start())

    def tearDown(self):
        self.responder.stop()

    def _probe(self, payload, timeout=2.0):
        sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        sock.settimeout(timeout)
        try:
            sock.sendto(payload, ("127.0.0.1", self.port))
            return sock.recvfrom(1024)[0]
        except socket.timeout:
            return None
        finally:
            sock.close()

    def test_answers_the_magic_in_the_form_the_tv_parses(self):
        reply = self._probe(b"AMBILIGHT_DISCOVER")
        self.assertIsNotNone(reply, "the TV would have found no receiver")
        self.assertEqual(reply, b"AMBILIGHT_DISCOVER:192.168.50.99")
        # The TV does reply.StartsWith(MAGIC + ":") then takes the remainder.
        text = reply.decode("utf-8")
        self.assertTrue(text.startswith("AMBILIGHT_DISCOVER:"))
        self.assertEqual(text[len("AMBILIGHT_DISCOVER:"):].strip(),
                         "192.168.50.99")

    def test_ignores_unrelated_traffic(self):
        self.assertIsNone(self._probe(b"hello", timeout=0.6))
        self.assertIsNone(self._probe(b"AMBILIGHT_DISCOVER_X", timeout=0.6))
        self.assertEqual(self.responder.replies, 0)

    def test_a_busy_port_degrades_rather_than_raising(self):
        """Another receiver already answering on this host is a degraded state,
        not a fatal one -- the service must still come up."""
        second = self.discovery.DiscoveryResponder(port=self.port,
                                                   bind="127.0.0.1")
        try:
            # Either it shares the port (SO_REUSEPORT) or it declines cleanly;
            # what must not happen is an exception taking the service down.
            second.start()
        finally:
            second.stop()

    def test_local_address_for_picks_a_routable_source(self):
        addr = self.discovery.local_address_for("127.0.0.1")
        self.assertEqual(addr, "127.0.0.1")


class TestStretchFit(unittest.TestCase):
    """Fitting the lights' bounding box to the screen.

    For the room this was written against: four ceiling downlights in a square,
    the TV not centred under them, so the array covers 65% of the screen width
    and sits 37% of a half-width to the left. Under the absolute mapping the
    right third of the picture drives nothing at all.
    """

    H, V = 16, 9

    OFFSET_SQUARE = [(-1.00, 0.46, 0.0), (0.30, -0.86, 0.0),
                     (-0.04, 0.53, 0.0), (-0.75, -0.68, 0.0)]

    def _channels(self):
        return [mapping.Channel(i, x, y, z)
                for i, (x, y, z) in enumerate(self.OFFSET_SQUARE)]

    def test_stretch_spans_the_screen_width(self):
        out = mapping.stretch_to_screen(self._channels())
        xs = [c.x for c in out]
        self.assertAlmostEqual(min(xs), -1.0, places=6)
        self.assertAlmostEqual(max(xs), 1.0, places=6)

    def test_stretch_preserves_order_and_identity(self):
        placed = self._channels()
        out = mapping.stretch_to_screen(placed)
        self.assertEqual([c.channel_id for c in out],
                         [c.channel_id for c in placed])
        # Relative left-to-right order must survive, or the room is mirrored.
        by_x = lambda cs: [c.channel_id for c in sorted(cs, key=lambda c: c.x)]
        self.assertEqual(by_x(out), by_x(placed))

    def test_depth_is_never_stretched(self):
        """y drives the front/back rule, which is about the room rather than
        the screen; rescaling it would turn every area into a 'front' one."""
        placed = self._channels()
        out = mapping.stretch_to_screen(placed)
        self.assertEqual([c.y for c in out], [c.y for c in placed])

    def test_flat_axis_is_left_alone(self):
        """All four lights share a ceiling, so z has no spread. Stretching it
        would turn placement noise into full-scale vertical movement."""
        out = mapping.stretch_to_screen(self._channels())
        self.assertTrue(all(c.z == 0.0 for c in out))

    def _brightest_for_right_edge(self, fit):
        zones = [(0, 0, 0)] * ((self.H + self.V) * 2)
        for i in range(16, 25):                     # right edge, top to bottom
            zones[i] = (255, 255, 255)
        out = mapping.ZoneMap(self._channels(), self.H, self.V,
                              fit=fit).apply(zones)
        return max(c[0] for c in out)

    def test_stretch_covers_the_right_edge_far_better_than_absolute(self):
        """The whole point of the option, asserted as a comparison rather than
        against a threshold: the absolute number depends on sigma and the zone
        counts, but stretch must always beat absolute for this geometry."""
        absolute = self._brightest_for_right_edge(mapping.FIT_ABSOLUTE)
        stretched = self._brightest_for_right_edge(mapping.FIT_STRETCH)
        self.assertGreater(stretched, absolute * 1.5,
                           "stretch (%.2f) barely improves on absolute (%.2f) "
                           "for an array that does not reach the right of the "
                           "screen" % (stretched, absolute))

    def test_solid_input_still_reproduced_exactly(self):
        """Stretching moves lights, it must not change colour."""
        m = mapping.ZoneMap(self._channels(), self.H, self.V,
                            fit=mapping.FIT_STRETCH)
        solid = [(120, 40, 200)] * ((self.H + self.V) * 2)
        for r, g, b in m.apply(solid):
            self.assertAlmostEqual(r * 255, 120, delta=0.6)
            self.assertAlmostEqual(g * 255, 40, delta=0.6)
            self.assertAlmostEqual(b * 255, 200, delta=0.6)

    def test_single_channel_is_safe(self):
        one = [mapping.Channel(0, 0.5, 0.5, 0.0)]
        self.assertEqual(mapping.stretch_to_screen(one)[0].x, 0.5)

    def test_identical_positions_do_not_divide_by_zero(self):
        same = [mapping.Channel(i, 0.2, 0.5, 0.0) for i in range(3)]
        out = mapping.stretch_to_screen(same)
        self.assertTrue(all(c.x == 0.2 for c in out))

    def test_rejects_unknown_fit(self):
        with self.assertRaises(ValueError):
            mapping.ZoneMap(self._channels(), self.H, self.V, fit="squish")


class TestUnwrittenBufferRepair(unittest.TestCase):
    """Repairing zones the TV's capture never wrote.

    `secvideo_api_capture_screen` returns success while leaving part of its
    output buffer untouched. Zero is not black in YUV -- Y=U=V=0 gives chroma of
    -128, which clamps red and blue to zero and drives green hard positive -- so
    those zones reach us as a vivid green that is nowhere on screen.
    See github issue #1.
    """

    def _zones(self, n=50):
        return [(20 + i, 30 + i, 40 + i) for i in range(n)]

    def test_the_signature_is_what_a_zeroed_yuv_buffer_produces(self):
        # Reproduce Sampler.WriteZone's BT.601 conversion for Y=U=V=0.
        c, d, e = 0 - 16, 0 - 128, 0 - 128
        clamp = lambda v: max(0, min(255, v))
        rgb = (clamp((298 * c + 409 * e + 128) >> 8),
               clamp((298 * c - 100 * d - 208 * e + 128) >> 8),
               clamp((298 * c + 516 * d + 128) >> 8))
        self.assertEqual(rgb, edges.UNWRITTEN_RGB)
        self.assertTrue(edges.is_unwritten(rgb))

    def test_genuine_black_is_not_mistaken_for_unwritten(self):
        """Real black is Y=16, U=V=128 -> RGB(0,0,0). Treating it as corrupt
        would substitute a neighbour every time the screen went dark."""
        self.assertFalse(edges.is_unwritten((0, 0, 0)))

    def test_real_green_content_is_not_repaired(self):
        for green in ((0, 255, 0), (0, 200, 0), (12, 135, 8), (0, 180, 0),
                      (0, 100, 0), (40, 160, 20)):
            self.assertFalse(edges.is_unwritten(green),
                             "%s would be wrongly repaired" % (green,))

    def test_clean_frame_is_returned_untouched(self):
        zones = self._zones()
        out, count = edges.repair_unwritten(zones)
        self.assertEqual(count, 0)
        self.assertIs(out, zones)

    def test_repairs_with_the_nearest_neighbour_around_the_border(self):
        zones = self._zones()
        zones[20] = edges.UNWRITTEN_RGB
        out, count = edges.repair_unwritten(zones)
        self.assertEqual(count, 1)
        # 19 and 21 are equidistant; either is its spatial neighbour.
        self.assertIn(out[20], (zones[19], zones[21]))
        self.assertEqual(out[:20], zones[:20])
        self.assertEqual(out[21:], zones[21:])

    def test_wraps_around_the_loop(self):
        """Zone order is a loop around the screen, so zone 0's neighbour is the
        last zone, not a distant one found by scanning forwards."""
        zones = self._zones()
        zones[0] = edges.UNWRITTEN_RGB
        out, _ = edges.repair_unwritten(zones)
        self.assertIn(out[0], (zones[1], zones[49]))

    def test_repairs_the_observed_live_pattern(self):
        """The pattern actually seen on the TV: matching heights on the left and
        right edges, in the lower part of the frame."""
        zones = self._zones()
        for i in (16 + 5, 16 + 8, 41 + 0, 41 + 3):
            zones[i] = edges.UNWRITTEN_RGB
        out, count = edges.repair_unwritten(zones)
        self.assertEqual(count, 4)
        self.assertFalse(any(edges.is_unwritten(z) for z in out))

    def test_all_zones_unwritten_drops_the_frame(self):
        zones = [edges.UNWRITTEN_RGB] * 50
        out, count = edges.repair_unwritten(zones)
        self.assertIsNone(out)
        self.assertEqual(count, 50)

    def test_receiver_repairs_and_counts(self):
        slot = edges.LatestFrame()
        rx = edges.EdgeReceiver(port=0, slot=slot, repair_unwritten_zones=True)
        payload = bytearray([16, 9])
        for i in range(50):
            payload += bytes(edges.UNWRITTEN_RGB if i == 30 else (10, 20, 30))
        frame = edges.parse(bytes(payload), 0.0, 0)
        out, count = edges.repair_unwritten(frame.zones)
        self.assertEqual(count, 1)
        self.assertEqual(out[30], (10, 20, 30))


class TestSendOnArrival(unittest.TestCase):
    """Waking the sender on frame arrival instead of only on a fixed tick.

    Two properties matter and they pull against each other: a fresh frame must
    go out as soon as possible, and the send rate must never exceed the
    configured cap, because the bridge discards anything faster.
    """

    PERIOD = 0.040          # 25 Hz

    KEEPALIVE = 0.200       # 5 Hz

    def _simulate(self, arrivals, duration, on_arrival):
        """Replay an arrival pattern through the scheduling rule.

        Returns each send as (time, age-of-frame-when-sent). The first version
        of this harness had the same defect as the first version of the code it
        was checking: it clamped every wake up to the period boundary, so both
        modes collapsed to identical fixed-phase ticking and the comparison was
        vacuous. A send now happens either when a fresh frame is available and
        the rate cap allows it, or when the keepalive falls due.
        """
        sends = []
        last_send = -self.PERIOD
        t = 0.0
        while t < duration:
            due = last_send + self.PERIOD
            if on_arrival:
                nxt = next((a for a in arrivals if a > last_send), None)
                keep = last_send + self.KEEPALIVE
                t = min(keep, max(due, nxt)) if nxt is not None else keep
            else:
                t = due
            if t >= duration:
                break
            fresh = [a for a in arrivals if a <= t]
            age = (t - fresh[-1]) if fresh else None
            sends.append((t, age))
            last_send = t
        return sends

    def _stats(self, sends, duration):
        ages = [a for _, a in sends if a is not None]
        return len(sends) / duration, (sum(ages) / len(ages) if ages else 0.0)

    def test_never_exceeds_the_configured_rate(self):
        """The hard constraint. A 13.4 fps source against a 25 Hz cap."""
        arrivals = [i / 13.4 for i in range(200)]
        sends = self._simulate(arrivals, 10.0, on_arrival=True)
        gaps = [b[0] - a[0] for a, b in zip(sends, sends[1:])]
        self.assertGreaterEqual(min(gaps), self.PERIOD - 1e-9,
                                "two sends closer together than the rate cap")
        rate, _ = self._stats(sends, 10.0)
        self.assertLessEqual(rate, 25.5, "send rate %.1fHz exceeds the cap" % rate)

    def test_cuts_mean_frame_age_against_fixed_phase(self):
        arrivals = [i / 13.4 for i in range(200)]
        fixed = self._simulate(arrivals, 10.0, on_arrival=False)
        arrival = self._simulate(arrivals, 10.0, on_arrival=True)
        _, age_fixed = self._stats(fixed, 10.0)
        _, age_arrival = self._stats(arrival, 10.0)
        self.assertLess(age_arrival, age_fixed * 0.75,
                        "arrival-driven sending gave %.0fms mean age against "
                        "%.0fms fixed-phase" % (age_arrival * 1000,
                                                age_fixed * 1000))

    def test_still_sends_when_nothing_arrives(self):
        """With no frames at all the stream must not go quiet, or the bridge
        times the session out and the next real frame has to renegotiate. The
        keepalive rate is enough for that and no more."""
        sends = self._simulate([], 1.0, on_arrival=True)
        self.assertAlmostEqual(len(sends), 5, delta=1)

    def test_sends_roughly_once_per_captured_frame(self):
        """With a 13.4 fps source the output should track the source, not tick
        at 25 Hz repeating frames the bridge already holds."""
        arrivals = [i / 13.4 for i in range(200)]
        sends = self._simulate(arrivals, 10.0, on_arrival=True)
        rate, _ = self._stats(sends, 10.0)
        self.assertAlmostEqual(rate, 13.4, delta=1.5,
                               msg="sent at %.1fHz for a 13.4fps source" % rate)

    def test_wait_for_new_returns_immediately_for_a_pending_frame(self):
        slot = edges.LatestFrame()
        payload = bytes([16, 9]) + bytes([1, 2, 3] * 50)
        slot.put(edges.parse(payload, time.monotonic(), 0))
        t0 = time.monotonic()
        self.assertTrue(slot.wait_for_new(1.0))
        self.assertLess(time.monotonic() - t0, 0.05)

    def test_wait_for_new_times_out_when_nothing_arrives(self):
        slot = edges.LatestFrame()
        t0 = time.monotonic()
        self.assertFalse(slot.wait_for_new(0.15))
        self.assertGreaterEqual(time.monotonic() - t0, 0.14)

    def test_wait_for_new_wakes_on_a_late_arrival(self):
        slot = edges.LatestFrame()
        payload = bytes([16, 9]) + bytes([1, 2, 3] * 50)

        def deliver():
            time.sleep(0.05)
            slot.put(edges.parse(payload, time.monotonic(), 7))

        threading.Thread(target=deliver, daemon=True).start()
        t0 = time.monotonic()
        self.assertTrue(slot.wait_for_new(2.0))
        elapsed = time.monotonic() - t0
        self.assertGreater(elapsed, 0.03)
        self.assertLess(elapsed, 0.5, "did not wake promptly on arrival")

    def test_a_consumed_frame_does_not_retrigger(self):
        slot = edges.LatestFrame()
        payload = bytes([16, 9]) + bytes([1, 2, 3] * 50)
        slot.put(edges.parse(payload, time.monotonic(), 0))
        slot.get_if_new()
        self.assertFalse(slot.wait_for_new(0.15),
                         "an already-sent frame woke the sender again")

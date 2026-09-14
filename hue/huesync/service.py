"""The service: receive edge frames, send HueStream at a steady 25 Hz.

Why the two rates are separate
------------------------------
Screen capture on the TV costs a fixed ~66 ms per frame -- it is a pipeline
latency, not per-pixel work -- so the TV emits about 15 frames a second.  The
bridge pushes to Zigbee at 25 Hz and ignores anything faster.  Tying the sender
to the receiver would give up a third of the bridge's update slots; tying the
receiver to the sender would make the sender wait on a slower producer.

So they do not touch.  The receiver overwrites a single slot as fast as frames
arrive (`edges.LatestFrame`).  The sender runs on its own absolute-deadline
clock and, on every tick, transmits whatever is in the slot at that instant.
When capture is slower than the send rate, some frames go out twice; that is not
a defect but the point -- the alternative is a stale or missing update.  Mean
frame age at the moment of sending is reported in the stats line so the
staleness is measured rather than assumed.
"""

from __future__ import annotations

import logging
import threading
import time
from typing import Callable, List, Optional, Tuple

from . import bridge as bridge_mod
from . import discovery, edges, huestream, mapping, webui
from .config import Config
from .dtls import DtlsError, DtlsPskClient

log = logging.getLogger(__name__)

# The bridge needs a moment between accepting `action: start` and being ready to
# answer a DTLS ClientHello on 2100.
STREAM_START_SETTLE_S = 0.35
DTLS_CONNECT_ATTEMPTS = 3

RECONNECT_BACKOFF_S = [1.0, 2.0, 5.0, 10.0, 20.0, 30.0]


class Stats:
    """Counters for one streaming session."""

    def __init__(self) -> None:
        self.reset()

    def reset(self) -> None:
        self.started = time.monotonic()
        # Set when the sender loop exits. Without it, `line()` would divide the
        # tick count by a window that also contains the teardown -- stopping the
        # stream, closing the socket, joining the receiver -- and under-report
        # the send rate by a couple of Hz. This number is the evidence that the
        # 25 Hz requirement is met, so it has to measure only the sending.
        self.ended: Optional[float] = None
        self.ticks = 0
        self.fresh = 0          # ticks that carried a frame not sent before
        self.repeats = 0        # ticks that resent the previous frame
        self.idle_ticks = 0     # ticks with no usable frame at all
        self.age_total = 0.0
        self.age_max = 0.0
        self.late_ticks = 0     # sends held up by us for more than one period

    def record(self, is_new: bool, age: Optional[float], late: bool) -> None:
        self.ticks += 1
        if age is None:
            self.idle_ticks += 1
        else:
            self.age_total += age
            self.age_max = max(self.age_max, age)
            if is_new:
                self.fresh += 1
            else:
                self.repeats += 1
        if late:
            self.late_ticks += 1

    def finish(self) -> None:
        self.ended = time.monotonic()

    def line(self, received: int) -> str:
        end = self.ended if self.ended is not None else time.monotonic()
        elapsed = max(1e-6, end - self.started)
        sent_hz = self.ticks / elapsed
        recv_hz = received / elapsed
        carried = self.fresh + self.repeats
        mean_age = (self.age_total / carried * 1000.0) if carried else 0.0
        return ("sent=%.1fHz received=%.1ffps fresh=%d repeated=%d idle=%d "
                "age_mean=%.0fms age_max=%.0fms late=%d"
                % (sent_hz, recv_hz, self.fresh, self.repeats, self.idle_ticks,
                   mean_age, self.age_max * 1000.0, self.late_ticks))


class SyncService:
    """Owns the whole run loop: bridge session, DTLS, and the 25 Hz sender."""

    def __init__(self, config: Config, dry_run: bool = False,
                 on_frame: Optional[Callable[[List[Tuple[float, float, float]]], None]] = None):
        self.config = config
        self.dry_run = dry_run
        self.on_frame = on_frame

        self.receiver = edges.EdgeReceiver(
            port=int(config.input["port"]), bind=str(config.input["bind"]),
            repair_unwritten_zones=bool(
                config.input.get("repair_unwritten_zones", True)))
        self.responder = (
            discovery.DiscoveryResponder(
                port=int(config.input.get("discovery_port",
                                          discovery.DEFAULT_PORT)),
                bind=str(config.input["bind"]),
                advertise=config.input.get("advertise_ip"))
            if config.input.get("respond_to_discovery", True) else None)
        self.control = (
            webui.ControlServer(self,
                                port=int(config.web.get("port", webui.DEFAULT_PORT)),
                                bind=str(config.web.get("bind", "0.0.0.0")))
            if config.web.get("enabled", True) else None)
        self.stats = Stats()
        self._stop = threading.Event()
        # Set means "drive the lights". Cleared releases the entertainment area
        # and stops sending, while leaving the receiver up so the UI can still
        # report whether the TV is sending. Distinct from _stop, which ends the
        # process: this is a state the service sits in indefinitely.
        self._enabled = threading.Event()
        if bool(config.output.get("enabled", True)):
            self._enabled.set()
        self.paused_reason = "" if self.enabled else "turned off previously"
        # A deadline, not a flag. Hold is asked for by the television's own
        # screen -- and a screen can be switched off, crash, or lose the network
        # mid-hold, none of which produce a release. A flag would leave the room
        # frozen indefinitely with nothing left running that could unfreeze it;
        # a deadline expires on its own.
        self._hold_until = 0.0
        self._zone_map: Optional[mapping.ZoneMap] = None
        self._encoder: Optional[huestream.HueStreamEncoder] = None

    def stop(self) -> None:
        self._stop.set()
        self._enabled.set()          # release anything blocked on the pause gate

    @property
    def enabled(self) -> bool:
        return self._enabled.is_set()

    def pause(self, reason: str = "paused") -> None:
        """Release the lights and stop sending, without exiting."""
        self.paused_reason = reason
        self._enabled.clear()
        self.receiver.slot.wake()    # unblock a sender waiting on arrival
        self._persist_enabled(False)

    def resume(self) -> None:
        self.paused_reason = ""
        self._enabled.set()
        self._persist_enabled(True)

    # -- hold ----------------------------------------------------------------

    def hold(self, seconds: float = 60.0) -> float:
        """Freeze the lights at their current colours for `seconds`.

        This exists because of what the television is showing while someone is
        using the on-screen control: itself.  Capture does not know the
        difference between a film and an app, so opening the control panel
        drains the room to whatever that panel is painted -- and the panel is
        dark, so the lights go out at exactly the moment the user is trying to
        decide whether to turn them off.  Their first sight of the control is it
        appearing to have already fired.

        Holding is the right answer rather than pausing: the lights keep the
        last colours the *programme* produced, so the room looks untouched while
        the panel is open, and nothing has to be restored when it closes.
        """
        self._hold_until = time.monotonic() + max(0.0, float(seconds))
        return self._hold_until

    def release_hold(self) -> None:
        self._hold_until = 0.0
        self.receiver.slot.wake()

    @property
    def holding(self) -> bool:
        return self._hold_until > time.monotonic()

    def _persist_enabled(self, value: bool) -> None:
        self.config.output["enabled"] = value
        try:
            self.config.save()
        except OSError as exc:
            log.warning("could not persist the on/off state: %s", exc)

    # -- top level -----------------------------------------------------------

    def run(self) -> int:
        """Run until stopped. Returns a process exit code.

        Every failure below is transient by assumption -- the bridge rebooted,
        the Wi-Fi dropped, the TV was switched off -- so the loop backs off and
        tries again rather than exiting.  The exceptions are configuration
        errors, which will not fix themselves and are reported once.
        """
        self.receiver.start()
        if self.responder is not None:
            self.responder.start()
        if self.control is not None:
            self.control.start()
        attempt = 0
        try:
            while not self._stop.is_set():
                if not self._enabled.is_set():
                    # Nothing to retry and nothing to back off from; just wait.
                    self._enabled.wait(0.25)
                    continue
                try:
                    self._session()
                    attempt = 0
                except bridge_mod.CertificatePinMismatch as exc:
                    log.error("%s", exc)
                    return 2
                except (bridge_mod.BridgeError, DtlsError, OSError) as exc:
                    delay = RECONNECT_BACKOFF_S[min(attempt, len(RECONNECT_BACKOFF_S) - 1)]
                    attempt += 1
                    log.warning("session ended: %s -- retrying in %.0fs", exc, delay)
                    if self._stop.wait(delay):
                        break
        finally:
            if self.control is not None:
                self.control.stop()
            if self.responder is not None:
                self.responder.stop()
            self.receiver.stop()
        return 0

    # -- one bridge session --------------------------------------------------

    def _session(self) -> None:
        cfg = self.config
        cfg.require_paired()
        cfg.require_area()

        ip = self._resolve_bridge_ip()
        client = bridge_mod.Bridge(
            ip,
            application_key=cfg.bridge["username"],
            bridge_id=cfg.bridge.get("id"),
            cert_fingerprint=cfg.bridge.get("cert_sha256"),
            port=int(cfg.bridge.get("https_port", bridge_mod.HTTPS_PORT)))
        client.verify_identity()

        area_id = cfg.area["id"]
        area = client.entertainment_configuration(area_id)
        channels = parse_channels(area)
        log.info("entertainment area %r: %d channel(s)",
                 (area.get("metadata") or {}).get("name", area_id), len(channels))

        # Transition time first: the bridge must already be applying changes
        # instantly by the time the first streamed frame lands, or the opening
        # second of every session smears.
        light_ids = client.light_ids_for(area)

        # Read the lights before touching them. This has to happen before the
        # transition-time write as well as before the stream: both are changes,
        # and a snapshot taken after them records our own edits as the state to
        # go back to.
        previous = client.light_states(light_ids)

        applied = client.set_transition_time_zero(light_ids)
        log.info("transition time set to 0 on %d/%d light(s)", applied, len(light_ids))

        if self.dry_run:
            self._prepare_pipeline(channels, area_id)
            log.info("dry run: not starting the stream")
            self._sender_loop(None)
            return

        # Do not take the lights until the TV is actually sending. Starting the
        # stream first would seize the area and hold it at black whenever the TV
        # is off, which is both wrong and hard to explain to whoever is trying
        # to use their lamps. This is also what stops the idle release below
        # from turning into a start/stop loop: after releasing, the next session
        # blocks here until frames come back.
        if not self._wait_for_frames():
            return

        client.start_stream(area_id)
        log.info("stream started on %s", area_id)
        try:
            time.sleep(STREAM_START_SETTLE_S)
            dtls = self._connect_dtls(ip)
            try:
                self._prepare_pipeline(channels, area_id)
                self._sender_loop(dtls)
            finally:
                dtls.close()
        finally:
            # Always hand the lights back. Without this they hold the last
            # streamed colour until the bridge's own timeout expires.
            try:
                client.stop_stream(area_id)
                log.info("stream stopped on %s", area_id)
            except bridge_mod.BridgeError as exc:
                log.warning("could not stop the stream cleanly: %s", exc)
            # Handing the area back is not the same as putting the lights back.
            # `stop` ends our claim on them; it does not undo the last frame we
            # sent, so without this the room keeps whatever colour the picture
            # happened to end on -- usually near-black, which looks exactly like
            # the lights having been broken by us.
            self._restore(client, previous)

    def _restore(self, client, previous) -> None:
        """Put the lights back the way they were before we took the area."""
        if not previous:
            return
        try:
            restored = client.restore_light_states(previous)
        except bridge_mod.BridgeError as exc:
            log.warning("could not restore the lights: %s", exc)
            return
        log.info("restored %d/%d light(s) to their previous state",
                 restored, len(previous))

    def _wait_for_frames(self) -> bool:
        """Block until the TV is sending. False means we were asked to stop."""
        idle_after = float(self.config.output["idle_after_s"])
        frame = self.receiver.slot.get()
        if (frame is not None and frame.age() <= idle_after
                and not self.holding):
            return True
        baseline = self.receiver.frames_received
        log.info("waiting for edge frames on udp/%s:%s",
                 self.config.input["bind"], self.config.input["port"])
        while not self._stop.is_set() and self._enabled.is_set():
            # A hold defers taking the area as well as freezing it. Switching
            # the lights on from the television's own control panel would
            # otherwise seize them at the instant the only thing on screen is
            # the panel: there is no earlier picture to freeze on, so the room
            # would go black the moment the user asked for it to come alive.
            # Waiting means nothing happens until they leave the screen, and
            # until then the lights stay wherever the Hue app had them.
            if self.receiver.frames_received > baseline and not self.holding:
                log.info("edge frames arriving; taking the entertainment area")
                return True
            self._stop.wait(0.25)
        return False

    def _resolve_bridge_ip(self) -> str:
        """Prefer the stored address, but survive a DHCP change on our own."""
        cfg = self.config
        ip = cfg.bridge.get("ip")
        bridge_id = cfg.bridge.get("id")
        if ip:
            try:
                info = bridge_mod.unauthenticated_config(
                    ip, port=int(cfg.bridge.get("https_port", bridge_mod.HTTPS_PORT)))
                if not bridge_id or str(info.get("bridgeid", "")).lower() == bridge_id.lower():
                    return ip
                log.warning("%s is now a different bridge (%s); rediscovering",
                            ip, info.get("bridgeid"))
            except bridge_mod.BridgeError:
                log.warning("bridge not reachable at %s; rediscovering", ip)

        found = bridge_mod.discover(expected_bridge_id=bridge_id)
        if not found:
            raise bridge_mod.BridgeError(
                "no bridge found on the network%s"
                % (" matching id %s" % bridge_id if bridge_id else ""))
        new_ip, found_id = found[0]
        log.info("bridge %s found at %s", found_id, new_ip)
        cfg.bridge["ip"] = new_ip
        if not bridge_id:
            cfg.bridge["id"] = found_id
        try:
            cfg.save()
        except OSError as exc:
            log.warning("could not persist the new bridge address: %s", exc)
        return new_ip

    def _connect_dtls(self, ip: str) -> DtlsPskClient:
        port = int(self.config.bridge.get("stream_port",
                                          bridge_mod.ENTERTAINMENT_PORT))
        last: Optional[Exception] = None
        for attempt in range(DTLS_CONNECT_ATTEMPTS):
            client = DtlsPskClient(ip, port,
                                   self.config.psk_identity(), self.config.psk())
            try:
                client.connect()
                log.info("DTLS session established with %s:%d", ip, port)
                return client
            except DtlsError as exc:
                last = exc
                log.debug("DTLS attempt %d failed: %s", attempt + 1, exc)
                time.sleep(0.5 * (attempt + 1))
        raise DtlsError("could not establish a DTLS session with %s: %s" % (ip, last))

    def _prepare_pipeline(self, channels: List[mapping.Channel], area_id: str) -> None:
        out = self.config.output
        # The zone map depends on the frame geometry, which the TV declares in
        # each packet, so it is built lazily on the first frame and rebuilt if
        # the TV's zone counts ever change mid-run.
        self._channels = channels
        self._area_id = area_id
        self._zone_map = None
        self._encoder = huestream.HueStreamEncoder(area_id,
                                                   [c.channel_id for c in channels])

    def _ensure_map(self, frame: edges.EdgeFrame) -> mapping.ZoneMap:
        out = self.config.output
        if (self._zone_map is None
                or self._zone_map.h_count != frame.h_count
                or self._zone_map.v_count != frame.v_count):
            self._zone_map = mapping.ZoneMap(
                self._channels, frame.h_count, frame.v_count,
                sigma=float(out["sigma"]),
                blend_in_linear=bool(out["blend_in_linear"]),
                fit=str(out.get("fit", mapping.FIT_ABSOLUTE)))
            log.info("zone map built for %dx%d zones\n%s",
                     frame.h_count, frame.v_count, self._zone_map.describe())
        return self._zone_map

    # -- the 25 Hz sender ----------------------------------------------------

    def _sender_loop(self, dtls: Optional[DtlsPskClient]) -> None:
        out = self.config.output
        rate = float(out["rate_hz"])
        if rate <= 0:
            raise ValueError("output.rate_hz must be positive")
        period = 1.0 / rate
        brightness = max(0.0, min(1.0, float(out["brightness"])))
        idle_after = float(out["idle_after_s"])
        fade_s = max(1e-3, float(out["idle_fade_ms"]) / 1000.0)
        release_after = float(out["release_after_idle_s"])
        stats_interval = float(out["stats_interval_s"])
        self._send_on_arrival = bool(out.get("send_on_arrival", True))
        self._keepalive = 1.0 / max(0.5, float(out.get("keepalive_hz", 5.0)))

        assert self._encoder is not None
        self.stats.reset()
        received_at_start = self.receiver.frames_received
        try:
            self._tick_until_stopped(
                period, brightness, idle_after, fade_s, release_after,
                stats_interval, received_at_start, dtls)
        finally:
            self.stats.finish()

    def _tick_until_stopped(self, period, brightness, idle_after, fade_s,
                            release_after, stats_interval, received_at_start,
                            dtls):
        black = None
        last_message = None               # what went out on the previous tick
        now = time.monotonic()
        next_stats = now + stats_interval
        last_poll = now
        last_send = now - period          # the first frame need not wait

        # `_enabled` ends this loop as well as `_stop`. It used to be tested
        # only between sessions, which meant switching the lights off while the
        # television was actually playing did nothing at all: the loop kept
        # streaming, the picture kept driving the room, and the only thing that
        # eventually released the area was `release_after_idle_s` -- sixty
        # seconds later, and only if the frames had stopped too. For that whole
        # minute the Hue app could not drive those lights either, because the
        # bridge gives an entertainment area to one owner at a time and we were
        # still holding it. "Off" has to mean off now.
        while not self._stop.is_set() and self._enabled.is_set():
            # Wake on whichever comes first: a fresh frame, or the moment the
            # 25 Hz budget allows another send.
            #
            # The old loop waited only on a fixed-phase deadline, so a frame
            # arriving just after a tick sat for nearly a whole period before
            # going out -- half a period on average, and the largest single term
            # this service controls. Waiting on arrival instead lets a fresh
            # frame go out as soon as the rate cap permits.
            #
            # The cap is never exceeded: a send is only ever issued at or after
            # last_send + period, so the rate stays at or below 25 Hz whatever
            # the arrival pattern. Anything faster is discarded by the bridge.
            now = time.monotonic()
            due = last_send + period                 # the 25 Hz cap
            if self._send_on_arrival:
                # Wake on a fresh frame, or on the keepalive, whichever is
                # sooner -- then hold until the rate cap allows a send.
                #
                # The keepalive is deliberately much slower than the send cap.
                # An earlier version of this repeated the previous frame at the
                # full 25 Hz, which turned out to buy nothing: a repeat at every
                # period boundary re-anchors the phase, so a frame arriving just
                # afterwards still waited almost a whole period. Its own tests
                # measured no improvement at all.
                #
                # Repeats are not worth that. The bridge holds the last value it
                # received and applies it at each of its own Zigbee slots, so a
                # repeat carries nothing the bridge does not already have. What
                # the traffic is actually for is keeping the session from timing
                # out, and that needs a few hertz, not twenty-five.
                # Wait out to the *keepalive*, not to the send cap. Bounding
                # this by `due` was the bug that made the first version a no-op:
                # the wait ended at every period boundary, a repeat went out, and
                # the phase was re-anchored exactly as before.
                self.receiver.slot.wait_for_new(
                    max(0.0, (last_send + self._keepalive) - now))
                now = time.monotonic()
            if now < due:
                if self._stop.wait(due - now):
                    break
                now = time.monotonic()

            last_send = now

            if self._hold_until > now:
                # Frozen: keep sending the last colours so the session stays up
                # and the bridge keeps applying them, but do not look at what is
                # arriving. Neither the idle fade nor the release timer runs
                # here -- both measure "the television has stopped sending",
                # and it has not; we are choosing to ignore it.
                if last_message is None:
                    if black is None:
                        black = self._encoder.encode_black()
                    last_message = black
                self.stats.record(False, None, False)
                self._transmit(dtls, last_message)
                if dtls is not None and now - last_poll >= 1.0:
                    last_poll = now
                    dtls.poll()
                continue

            frame, is_new = self.receiver.slot.get_if_new()
            age = frame.age(now) if frame is not None else None

            # "Late" means the send was held up by us, not that frames arrived
            # unevenly. Under the old fixed-phase loop those were the same
            # thing, because a missed deadline was the only way to be delayed.
            # Sending on arrival removes the deadline, so measuring against one
            # counts ordinary capture jitter as a fault -- it read 246 late out
            # of 810 sends on a healthy stream. What is worth knowing is whether
            # a frame sat with us for longer than a send period before going
            # out, which is exactly the delay this service is responsible for.
            late = age is not None and age > period

            if frame is None:
                self.stats.record(False, None, late)
                # Nothing has ever arrived. Keep the session alive with black
                # rather than going quiet, or the bridge will time the stream
                # out and the next real frame would have to renegotiate.
                if black is None:
                    black = self._encoder.encode_black()
                last_message = black
                self._transmit(dtls, black)
            else:
                stale = age - idle_after
                if stale <= 0.0:
                    gain = brightness
                elif stale >= fade_s:
                    gain = 0.0
                else:
                    gain = brightness * (1.0 - stale / fade_s)

                zone_map = self._ensure_map(frame)
                colors = zone_map.apply(frame.zones, gain=gain)
                self.stats.record(is_new, age, late)
                if self.on_frame is not None:
                    self.on_frame(colors)
                last_message = self._encoder.encode(colors)
                self._transmit(dtls, last_message)

                if release_after > 0 and age > release_after:
                    log.info("no frames for %.0fs; releasing the lights", age)
                    return

            # Draining the socket catches an alert or a dead peer promptly;
            # once a second is often enough and keeps the tick cheap.
            if dtls is not None and now - last_poll >= 1.0:
                last_poll = now
                dtls.poll()

            if now >= next_stats:
                next_stats = now + stats_interval
                log.info("%s", self.stats.line(
                    self.receiver.frames_received - received_at_start))

    def _transmit(self, dtls: Optional[DtlsPskClient], message: bytes) -> None:
        if dtls is None:
            return
        dtls.send(message)


# ---------------------------------------------------------------------------
# Parsing an entertainment configuration
# ---------------------------------------------------------------------------


def parse_channels(area: dict) -> List[mapping.Channel]:
    """Pull (channel_id, position) out of a CLIP v2 entertainment configuration."""
    raw = area.get("channels") or []
    if not raw:
        raise bridge_mod.BridgeError(
            "entertainment configuration %s has no channels; open the Hue app "
            "and place at least one light in the area"
            % (area.get("id") or "?"))

    names = _light_names(area)
    channels: List[mapping.Channel] = []
    for entry in raw:
        cid = entry.get("channel_id")
        pos = entry.get("position") or {}
        if cid is None:
            continue
        name = ""
        for member in entry.get("members") or []:
            rid = (member.get("service") or {}).get("rid")
            if rid in names:
                name = names[rid]
                break
        channels.append(mapping.Channel(
            int(cid),
            float(pos.get("x", 0.0)),
            float(pos.get("y", 0.0)),
            float(pos.get("z", 0.0)),
            name))
    if not channels:
        raise bridge_mod.BridgeError("no usable channels in the entertainment "
                                     "configuration")
    return channels


def _light_names(area: dict) -> dict:
    """Best-effort rid -> name, purely so the mapping report is readable."""
    out = {}
    for loc in ((area.get("locations") or {}).get("service_locations") or []):
        svc = loc.get("service") or {}
        rid = svc.get("rid")
        if rid:
            out[rid] = loc.get("name") or ""
    return out

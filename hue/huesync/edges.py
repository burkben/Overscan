"""Receiving the TV's edge frames, and holding the freshest one.

The wire format is the one `tv/service/Sampler.cs` already emits on UDP 9001:

    [1B hCount][1B vCount][RGB * (hCount + vCount) * 2]

with the zones ordered around the screen: top left-to-right, right top-to-bottom,
bottom right-to-left, left bottom-to-top.  For the default 16x9 that is
2 + 50*3 = 152 bytes.

Capture on the TV runs at about 15 fps while the bridge wants 25 Hz, so the
receiver must not be in the sending path at all.  This module therefore does one
thing: it accepts datagrams as fast as they arrive and overwrites a single slot.
The sender reads that slot on its own clock and never waits for it.  Frames that
arrive between two sends are simply dropped -- which is the correct behaviour,
because the only frame worth sending is the newest one.
"""

from __future__ import annotations

import logging
import socket
import threading
import time
from typing import List, Optional, Tuple

log = logging.getLogger(__name__)

DEFAULT_PORT = 9001
HEADER_SIZE = 2
MAX_ZONES = 255

# The capture library on the TV returns success while leaving part of its output
# buffer untouched, so zones sampled from the unwritten tail carry whatever the
# allocation left there -- zeros. Zero is not black in YUV: Y=U=V=0 means chroma
# of -128, which drives red and blue negative (clamped to 0) and green hard
# positive, so the TV transmits a vivid mid-green.
#
#     Y=0,   U=0,   V=0     -> RGB(0, 135, 0)   unwritten memory
#     Y=0,   U=0,   V=9     -> RGB(0, 128, 0)   partially written chroma
#     Y=16,  U=128, V=128   -> RGB(0, 0, 0)     genuine black
#
# Real video cannot produce these: a saturated green renders around G=255 with
# Y=149, and averaging hundreds of pixels per zone will not land on a constant.
# Verified empirically against 358 live frames -- every zone matching this test
# was exactly (0, 135, 0), and no other zone came close.
#
# This is a workaround in
# the receiver, not a fix; the capture side is where it should stop happening.
UNWRITTEN_RGB = (0, 135, 0)
UNWRITTEN_GREEN_MIN = 126
UNWRITTEN_GREEN_MAX = 142


def is_unwritten(rgb: Tuple[int, int, int]) -> bool:
    r, g, b = rgb
    return r == 0 and b == 0 and UNWRITTEN_GREEN_MIN <= g <= UNWRITTEN_GREEN_MAX


def repair_unwritten(zones: List[Tuple[int, int, int]]
                     ) -> Tuple[Optional[List[Tuple[int, int, int]]], int]:
    """Replace unwritten zones with their nearest written neighbour.

    Zone-level repair rather than dropping the frame: the corruption currently
    reaches one or two zones out of fifty, so discarding the frame would throw
    away 96% good data and, over a run of bad frames, leave the lights holding a
    stale picture long enough for the idle fade to start.

    The substitute is the nearest good zone measured around the border, which is
    its spatial neighbour -- the zone order is a loop around the screen. That is
    both the closest available colour and stateless, so a repaired frame does not
    depend on what came before it.

    Returns (zones, repaired_count), or (None, n) when every zone is unwritten,
    which is a frame with nothing in it worth sending.
    """
    bad = [i for i, z in enumerate(zones) if is_unwritten(z)]
    if not bad:
        return zones, 0
    good = [i for i in range(len(zones)) if i not in set(bad)]
    if not good:
        return None, len(zones)
    n = len(zones)
    out = list(zones)
    for i in bad:
        nearest = min(good, key=lambda g: min(abs(g - i), n - abs(g - i)))
        out[i] = zones[nearest]
    return out, len(bad)


class EdgeFrame:
    """One decoded frame: `zones` is a list of (r, g, b) bytes in wire order."""

    __slots__ = ("h_count", "v_count", "zones", "received_at", "sequence", "source")

    def __init__(self, h_count: int, v_count: int,
                 zones: List[Tuple[int, int, int]],
                 received_at: float, sequence: int, source: str):
        self.h_count = h_count
        self.v_count = v_count
        self.zones = zones
        self.received_at = received_at
        self.sequence = sequence
        self.source = source

    @property
    def zone_count(self) -> int:
        return (self.h_count + self.v_count) * 2

    def age(self, now: Optional[float] = None) -> float:
        return (time.monotonic() if now is None else now) - self.received_at

    def __repr__(self) -> str:
        return "EdgeFrame(%dx%d, %d zones, seq=%d)" % (
            self.h_count, self.v_count, len(self.zones), self.sequence)


class EdgeFrameError(ValueError):
    pass


def parse(datagram: bytes, received_at: float, sequence: int,
          source: str = "") -> EdgeFrame:
    if len(datagram) < HEADER_SIZE:
        raise EdgeFrameError("datagram shorter than the 2-byte header")
    h_count, v_count = datagram[0], datagram[1]
    if h_count == 0 and v_count == 0:
        raise EdgeFrameError("frame declares no zones")
    expected = HEADER_SIZE + (h_count + v_count) * 2 * 3
    if len(datagram) != expected:
        raise EdgeFrameError(
            "frame declares %dx%d zones (%d bytes) but the datagram is %d bytes"
            % (h_count, v_count, expected, len(datagram)))
    zones = []
    for off in range(HEADER_SIZE, expected, 3):
        zones.append((datagram[off], datagram[off + 1], datagram[off + 2]))
    return EdgeFrame(h_count, v_count, zones, received_at, sequence, source)


class LatestFrame:
    """A single-slot mailbox: the writer overwrites, the reader takes what is
    there.  Deliberately not a queue -- a queue would let stale frames pile up
    behind the sender and every one of them would be worse than the newest."""

    def __init__(self) -> None:
        # A Condition rather than a Lock so the sender can *wait* for a frame
        # instead of only polling on its own deadline. Waking on arrival is what
        # lets a fresh frame go out immediately rather than sitting until the
        # next fixed-phase tick, which was costing about half a tick on average.
        self._cond = threading.Condition()
        self._frame: Optional[EdgeFrame] = None
        self._consumed_sequence = -1

    def put(self, frame: EdgeFrame) -> None:
        with self._cond:
            self._frame = frame
            self._cond.notify_all()

    def get(self) -> Optional[EdgeFrame]:
        with self._cond:
            return self._frame

    def get_if_new(self) -> Tuple[Optional[EdgeFrame], bool]:
        """Return (frame, is_new). `is_new` is False when the sender is ticking
        faster than the TV captures and this frame has already been sent -- the
        expected steady state at 13 fps in and 25 Hz out."""
        with self._cond:
            frame = self._frame
            if frame is None:
                return None, False
            is_new = frame.sequence != self._consumed_sequence
            self._consumed_sequence = frame.sequence
            return frame, is_new

    def wait_for_new(self, timeout: float) -> bool:
        """Block until an unconsumed frame exists, or `timeout` elapses.

        Tested against the sequence number rather than an Event flag: a frame
        arriving between a wait returning and the flag being cleared would be
        lost, and at 25 Hz that race would fire often enough to matter. The
        predicate is re-checked under the lock on every wake, so a frame that
        arrives before the wait even starts is seen immediately.
        """
        if timeout <= 0:
            return False
        deadline = time.monotonic() + timeout
        with self._cond:
            while True:
                if (self._frame is not None
                        and self._frame.sequence != self._consumed_sequence):
                    return True
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    return False
                self._cond.wait(remaining)

    def wake(self) -> None:
        """Wake anything blocked in wait_for_new without delivering a frame.

        Used when the service is paused: the sender may be parked for up to a
        keepalive period, and it should notice the state change now rather than
        finishing its nap first.
        """
        with self._cond:
            self._cond.notify_all()

    def clear(self) -> None:
        with self._cond:
            self._frame = None


class EdgeReceiver:
    """Background UDP listener for the TV's edge frames."""

    def __init__(self, port: int = DEFAULT_PORT, bind: str = "0.0.0.0",
                 slot: Optional[LatestFrame] = None,
                 repair_unwritten_zones: bool = True):
        self.port = port
        self.bind = bind
        self.slot = slot if slot is not None else LatestFrame()
        self.repair_unwritten_zones = repair_unwritten_zones

        self.frames_received = 0
        self.frames_rejected = 0
        self.frames_repaired = 0
        self.zones_repaired = 0
        self._last_repair_logged = 0.0
        self.last_error: Optional[str] = None
        self._last_error_logged = 0.0

        self._sock: Optional[socket.socket] = None
        self._thread: Optional[threading.Thread] = None
        self._stop = threading.Event()

    def start(self) -> None:
        sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        # A generous receive buffer costs nothing and absorbs a scheduling hiccup
        # without the kernel dropping the frame we were about to overwrite anyway.
        try:
            sock.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 1 << 18)
        except OSError:
            pass
        sock.bind((self.bind, self.port))
        sock.settimeout(0.5)
        self._sock = sock
        self._stop.clear()
        self._thread = threading.Thread(target=self._run, name="edge-receiver",
                                        daemon=True)
        self._thread.start()
        log.info("listening for edge frames on %s:%d", self.bind, self.port)

    def stop(self) -> None:
        self._stop.set()
        if self._thread is not None:
            self._thread.join(timeout=2.0)
            self._thread = None
        if self._sock is not None:
            self._sock.close()
            self._sock = None

    def _run(self) -> None:
        assert self._sock is not None
        sequence = 0
        while not self._stop.is_set():
            try:
                datagram, addr = self._sock.recvfrom(65535)
            except socket.timeout:
                continue
            except OSError as exc:
                if self._stop.is_set():
                    return
                log.warning("edge receive failed: %s", exc)
                continue
            now = time.monotonic()
            try:
                frame = parse(datagram, now, sequence, "%s:%d" % addr)
            except EdgeFrameError as exc:
                self.frames_rejected += 1
                # A misconfigured sender would otherwise fill the log at 15 Hz.
                if now - self._last_error_logged > 5.0:
                    self._last_error_logged = now
                    log.warning("ignoring malformed frame from %s:%d: %s",
                                addr[0], addr[1], exc)
                self.last_error = str(exc)
                continue
            if self.repair_unwritten_zones:
                repaired, count = repair_unwritten(frame.zones)
                if count:
                    self.frames_repaired += 1
                    self.zones_repaired += count
                    if repaired is None:
                        # Nothing salvageable; keep the previous frame rather
                        # than flooding the lights with unwritten memory.
                        self.frames_rejected += 1
                        if now - self._last_repair_logged > 30.0:
                            self._last_repair_logged = now
                            log.warning("dropped a frame in which all %d zones "
                                        "were unwritten capture buffer "
                                        "(github issue #1)", count)
                        continue
                    frame.zones = repaired
                    if now - self._last_repair_logged > 30.0:
                        self._last_repair_logged = now
                        log.info("repairing unwritten capture zones: %d frame(s), "
                                 "%d zone(s) so far -- the TV is sending green "
                                 "from an unfilled buffer (github issue #1)",
                                 self.frames_repaired, self.zones_repaired)

            sequence += 1
            self.frames_received += 1
            self.slot.put(frame)

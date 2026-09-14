#!/usr/bin/env python3
"""Synthetic edge-frame source: stands in for the TV.

Emits the legacy Python receiver's edge-frame packet -- [1B hCount][1B vCount]
[RGB * (h+v)*2], ordered top L-R, right T-B, bottom R-L, left B-T -- so the Hue
reference service can be exercised with no TV in the room. The native TV
runtime passes captured samples directly to its in-process pipeline.

The default rate is 15 fps, which is what the TV actually manages, because the
interesting property to test is what the sender does when its input is slower
than its output.

    python3 tools/edge_sim.py                      # 15 fps rainbow to localhost
    python3 tools/edge_sim.py --fps 15 --pattern bars --host 192.168.1.20
"""

from __future__ import annotations

import argparse
import colorsys
import math
import socket
import sys
import time


def rainbow(zone, total, phase, h, v):
    h = ((zone / total) + phase) % 1.0
    r, g, b = colorsys.hsv_to_rgb(h, 1.0, 1.0)
    return int(r * 255), int(g * 255), int(b * 255)


def bars(zone, total, phase, h, v):
    """Four hard-edged colours that rotate: makes a wrong zone ordering obvious
    at a glance, which a smooth gradient would hide."""
    palette = [(255, 0, 0), (0, 255, 0), (0, 0, 255), (255, 255, 255)]
    idx = int((zone / total + phase) * len(palette)) % len(palette)
    return palette[idx]


def sweep(zone, total, phase, h, v):
    """A single lit zone travelling around the border. The clearest way to check
    that each light follows the part of the screen it should."""
    pos = int(phase * total) % total
    distance = min(abs(zone - pos), total - abs(zone - pos))
    v = max(0.0, 1.0 - distance / 2.0)
    return int(255 * v), int(255 * v), int(255 * v)


def pulse(zone, total, phase, h, v):
    """Whole border in one colour, cycling. Isolates brightness and colour
    accuracy from any question of position."""
    r, g, b = colorsys.hsv_to_rgb(phase % 1.0, 1.0, 0.5 + 0.5 * math.sin(phase * 6.28))
    return int(r * 255), int(g * 255), int(b * 255)


def edges(zone, total, phase, h, v):
    """Light one screen edge at a time, in a fixed colour per edge.

    The commissioning test. Every other pattern shows that *something* is
    happening; this one answers the question that actually matters when the
    lights are on a ceiling and the positions were placed by hand in the Hue
    app -- does the light you believe is on the left respond to the left of the
    screen? Four seconds per edge is long enough to walk round and look.

        top    = red        right  = blue
        bottom = white      left   = green
    """
    # Wire order: top (h), right (v), bottom (h), left (v).
    step = int(phase * 4) % 4
    if zone < h:
        edge, colour = 0, (255, 0, 0)          # top
    elif zone < h + v:
        edge, colour = 1, (0, 0, 255)          # right
    elif zone < 2 * h + v:
        edge, colour = 2, (255, 255, 255)      # bottom
    else:
        edge, colour = 3, (0, 255, 0)          # left
    return colour if edge == step else (0, 0, 0)


PATTERNS = {"rainbow": rainbow, "bars": bars, "sweep": sweep, "pulse": pulse,
            "edges": edges}


def build(h_count: int, v_count: int, pattern, phase: float) -> bytes:
    total = (h_count + v_count) * 2
    out = bytearray([h_count, v_count])
    for zone in range(total):
        r, g, b = pattern(zone, total, phase, h_count, v_count)
        out += bytes((r & 0xFF, g & 0xFF, b & 0xFF))
    return bytes(out)


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--host", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=9001)
    ap.add_argument("--fps", type=float, default=15.0,
                    help="frames per second (default: the TV's real ~15)")
    ap.add_argument("--h-zones", type=int, default=16)
    ap.add_argument("--v-zones", type=int, default=9)
    ap.add_argument("--pattern", choices=sorted(PATTERNS), default="rainbow")
    ap.add_argument("--speed", type=float, default=0.15,
                    help="pattern cycles per second")
    ap.add_argument("--duration", type=float, default=0.0,
                    help="seconds to run; 0 means until interrupted")
    args = ap.parse_args(argv)

    pattern = PATTERNS[args.pattern]
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    period = 1.0 / args.fps
    start = time.monotonic()
    next_tick = start
    sent = 0
    print("sending %dx%d zones, %s at %.1f fps -> %s:%d"
          % (args.h_zones, args.v_zones, args.pattern, args.fps,
             args.host, args.port), file=sys.stderr)
    try:
        while True:
            now = time.monotonic()
            if args.duration and now - start >= args.duration:
                break
            if next_tick > now:
                time.sleep(next_tick - now)
            next_tick += period
            phase = (time.monotonic() - start) * args.speed
            sock.sendto(build(args.h_zones, args.v_zones, pattern, phase),
                        (args.host, args.port))
            sent += 1
    except KeyboardInterrupt:
        pass
    finally:
        elapsed = max(1e-6, time.monotonic() - start)
        print("\nsent %d frames in %.1fs (%.1f fps)"
              % (sent, elapsed, sent / elapsed), file=sys.stderr)
        sock.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())

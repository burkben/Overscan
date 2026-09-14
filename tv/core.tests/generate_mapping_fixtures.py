#!/usr/bin/env python3
"""Generate C# port fixtures by running the unchanged Python implementation.

From the repository root:
    python3 tv/core.tests/generate_mapping_fixtures.py
    python3 tv/core.tests/generate_mapping_fixtures.py --check

Python's standard library is sufficient. No bridge, config, or secrets are read.
Input construction lives here; ALL expected results come from huesync itself.
"""

import argparse
import difflib
import hashlib
from itertools import islice
import json
import math
from pathlib import Path
import random
import sys

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "hue"))
from huesync import huestream, mapping  # noqa: E402

DESTINATION = Path(__file__).resolve().parent / "fixtures" / "mapping.json"
AREA = "7b5c1e2a-0f3d-4a6b-8c9d-0e1f2a3b4c5d"


def channel_values(channel):
    return dict(id=channel.channel_id, x=channel.x, y=channel.y, z=channel.z,
                name=channel.name, frontness=channel.frontness)


def make_case(name, channels, h=16, v=9, **options):
    zone_map = mapping.ZoneMap([mapping.Channel(**c) for c in channels], h, v,
                               **options)
    encoder = huestream.HueStreamEncoder(AREA, zone_map.channel_ids)
    n = zone_map.zone_count
    rng = random.Random(8128)
    edge_frame = ([(255, 0, 0)] * h + [(0, 255, 0)] * v
                  + [(0, 0, 255)] * h + [(255, 255, 255)] * v)
    stimuli = [
        ("black", [(0, 0, 0)] * n, 1.0),
        ("white", [(255, 255, 255)] * n, 1.0),
        ("solid", [(128, 64, 32)] * n, 1.0),
        ("srgb-knee", [(10, 11, 12)] * n, 1.0),
        ("edges", edge_frame, 1.0),
        ("top-only", [(255, 255, 255)] * h + [(0, 0, 0)] * (n - h), 1.0),
        ("half-white", [(255, 255, 255)] * n, 0.5),
        ("fade", edge_frame, 0.01),
        ("off", edge_frame, 0.0),
        ("negative-gain", edge_frame, -0.5),
        ("overdrive", edge_frame, 2.5),
        ("random", [tuple(rng.randrange(256) for _ in range(3)) for _ in range(n)], 0.37),
    ]
    # A separate stimulus at every perimeter index detects indexing mistakes
    # even when a symmetric scene would hide them.
    if name == "regions-linear":
        stimuli += [("impulse-%d" % i,
                     [(255, 127, 11) if j == i else (0, 0, 0) for j in range(n)], 1.0)
                    for i in range(n)]
    frames = []
    for frame_name, zones, gain in stimuli:
        colours = zone_map.apply(zones, gain=gain)
        frames.append(dict(name=frame_name, zones_hex=bytes(c for rgb in zones for c in rgb).hex(), gain=gain,
                           colours=colours, message=encoder.encode(colours).hex()))
    return dict(name=name, h=h, v=v, sigma=zone_map.sigma,
                blend_in_linear=zone_map.blend_in_linear, fit=zone_map.fit,
                input_channels=channels,
                placed=[channel_values(c) for c in zone_map.placed],
                channels=[channel_values(c) for c in zone_map.channels],
                channel_ids=zone_map.channel_ids, positions=zone_map.zones,
                weights=zone_map.weights,
                labels=[zone_map.zone_label(i) for i in range(n)],
                description=zone_map.describe(), frames=frames)


def ch(cid, x, y, z, name=""):
    return dict(channel_id=cid, x=x, y=y, z=z, name=name)


def generate():
    region_and_column = [
        ch(7, -1, 1, 0, "left"), ch(2, 1, 1, 0, "right"),
        ch(19, 0, 1, 1, "top"), ch(0, 0, 1, -1, "bottom"),
        ch(255, 0, -1, -1, "back low"), ch(9, 0, -1, 1, "back high"),
        ch(11, -0.3, 0.1, 0.8, "threshold"),
        ch(12, -0.3, 0.55, 0.8, "mid-depth"),
        ch(13, -0.3, 0.100001, 0.8, "just forward"),
        ch(14, -0.3, 0.099999, 0.8, "just behind"),
        ch(42, -3, 2, -4, "clamped"),
    ]
    offset_square = [ch(i, x, y, 0, "ceiling %d" % i) for i, (x, y) in enumerate(
        [(-1, 0.46), (0.3, -0.86), (-0.04, 0.53), (-0.75, -0.68)])]
    cases = [
        make_case("regions-linear", region_and_column),
        make_case("regions-encoded", region_and_column, blend_in_linear=False),
        make_case("offset-absolute", offset_square),
        make_case("offset-stretch", offset_square, fit="stretch"),
        make_case("stretch-both-axes", [ch(9, -0.7, 0.55, -0.4),
                  ch(2, 0.3, -1, 0.5), ch(6, -0.2, 1, 0.1)], h=4, v=3, fit="stretch"),
        make_case("stretch-at-threshold", [ch(8, 0, -0.5, 0),
                  ch(3, 0.25, 0.5, 0.249999)], h=3, v=2, fit="stretch"),
        make_case("stretch-identical", [ch(9, 0.2, 0.5, 0),
                  ch(4, 0.2, 0.5, 0)], h=2, v=1, fit="stretch"),
        make_case("single-channel", [ch(7, 0.5, 0.5, 0)], h=1, v=1, fit="stretch"),
        make_case("horizontal-only", [ch(4, -0.2, 0.8, 0.4)], h=3, v=0),
        make_case("vertical-only", [ch(8, 0.6, 1, -0.8)], h=0, v=3),
        make_case("narrow-pruning", region_and_column[:4], sigma=0.08),
        make_case("gaussian-underflow", [ch(0, 0, 1, 0)], h=2, v=1, sigma=0.001),
        make_case("wide-kernel", region_and_column[:4], h=3, v=2, sigma=10),
    ]
    rng = random.Random(20260910)
    for i in range(8):
        channels = [ch(cid, *(rng.uniform(-1.5, 1.5) for _ in range(3)))
                    for cid in rng.sample(range(256), 20)]
        cases.append(make_case("random-%d" % i, channels,
                              h=rng.randrange(1, 6), v=rng.randrange(1, 5),
                              sigma=rng.choice([0.12, 0.45, 0.9]),
                              fit="stretch" if i % 2 else "absolute",
                              blend_in_linear=i % 4 < 2))

    invalid = []
    for name, args in [("empty", dict(channels=[])),
                       ("negative-h", dict(h_count=-1)),
                       ("negative-v", dict(v_count=-1)),
                       ("empty-geometry", dict(h_count=0, v_count=0)),
                       ("zero-sigma", dict(sigma=0)),
                       ("negative-sigma", dict(sigma=-0.1)),
                       ("unknown-fit", dict(fit="squish"))]:
        kwargs = dict(channels=[mapping.Channel(0, 0, 1, 0)], h_count=16, v_count=9)
        kwargs.update(args)
        try:
            mapping.ZoneMap(**kwargs)
        except ValueError as exc:
            invalid.append(dict(name=name, args=args, error=str(exc)))
        else:
            raise AssertionError("Python accepted invalid fixture " + name)
    for count in (0, 49, 51):
        try:
            mapping.ZoneMap([mapping.Channel(0, 0, 1, 0)], 16, 9).apply([(0, 0, 0)] * count)
        except ValueError as exc:
            invalid.append(dict(name="frame-count-%d" % count, frame_count=count, error=str(exc)))
        else:
            raise AssertionError("Python accepted wrong frame count")

    # Include both branches and the exact thresholds, with adjacent doubles.
    def around(knee):
        return [math.nextafter(knee, 0), knee, math.nextafter(knee, 1)]

    floats = [-1, 0, 1e-9] + around(0.04045) + [0.5, 1, 2]
    linear = [-1, 0, 1e-9] + around(0.0031308) + [0.5, 1, 2]
    return dict(
        provenance={str(p.relative_to(ROOT)): hashlib.sha256(p.read_bytes()).hexdigest()
                    for p in (ROOT / "hue/huesync/mapping.py", ROOT / "hue/huesync/huestream.py")},
        area=AREA,
        transfer=dict(bytes=[[i, mapping.srgb_to_linear(i)] for i in range(256)],
                      floats=[[c, mapping._srgb_f_to_linear(c)] for c in floats],
                      linear=[[c, mapping.linear_to_srgb(c)] for c in linear]),
        cases=cases, invalid=invalid)


def render(value, depth=0):
    """Readable JSON, keeping numeric triples and sparse weights on one line."""
    if isinstance(value, dict):
        items = [json.dumps(k) + ": " + render(v, depth + 1) for k, v in value.items()]
        delimiters = "{}"
    elif isinstance(value, (list, tuple)) and any(isinstance(v, (dict, list, tuple)) for v in value):
        items = [render(v, depth + 1) for v in value]
        delimiters = "[]"
    else:
        return json.dumps(value, allow_nan=False, ensure_ascii=False)
    return (delimiters[0] + "\n" + "  " * (depth + 1)
            + (",\n" + "  " * (depth + 1)).join(items)
            + "\n" + "  " * depth + delimiters[1])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="fail if the committed oracle is stale")
    args = parser.parse_args()
    payload = render(generate()) + "\n"
    if args.check:
        if not DESTINATION.exists() or DESTINATION.read_text() != payload:
            if DESTINATION.exists():
                difference = difflib.unified_diff(DESTINATION.read_text().splitlines(),
                    payload.splitlines(), fromfile="committed oracle", tofile="current Python", n=1)
                print("\n".join(islice(difference, 60)), file=sys.stderr)
            raise SystemExit("mapping fixtures are stale; regenerate and review the diff")
        print("Mapping fixtures match Python.")
    else:
        DESTINATION.parent.mkdir(exist_ok=True)
        DESTINATION.write_text(payload)
        print("Generated " + str(DESTINATION.relative_to(ROOT)))


if __name__ == "__main__":
    main()

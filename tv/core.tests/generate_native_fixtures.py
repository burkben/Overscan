#!/usr/bin/env python3
"""Run the Python bridge, repair, and real sender loop to produce port oracles."""
import argparse
import hashlib
import json
from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "hue"))
from huesync import bridge, config, edges, service  # noqa: E402
from tests.mock_bridge import default_area, make_self_signed  # noqa: E402
from generate_mapping_fixtures import render  # noqa: E402

HERE = Path(__file__).resolve().parent / "fixtures"


def certificates():
    from cryptography import x509
    from cryptography.hazmat.primitives.serialization import Encoding
    out = []
    for name, cn in [("bridge", "001788fffe000001"), ("changed", "001788fffe000001"),
                     ("wrong-subject", "001788fffe000002")]:
        path = HERE / (name + ".der")
        # Persist only PUBLIC certificates. Reuse them on regeneration so
        # --check remains deterministic; temporary signing keys are discarded.
        if not path.exists():
            with tempfile.TemporaryDirectory() as directory:
                cert_path, _ = make_self_signed(cn, directory)
                path.write_bytes(x509.load_pem_x509_certificate(Path(cert_path).read_bytes()).public_bytes(Encoding.DER))
        der = path.read_bytes()
        out.append(dict(name=name, file=path.name, cn=bridge.certificate_common_name(der),
                        sha256=bridge.certificate_fingerprint(der)))
    return out


def sender_case(name, arrival_times, duration=1.0, on_arrival=True, send_cost=0, hold=None, idle=False):
    area = default_area([(-1, 1, 0), (1, 1, 0)])
    cfg = config.Config({"area": {"id": area["id"]}, "output": {
        "send_on_arrival": on_arrival, "idle_after_s": 0.12 if idle else 3,
        "idle_fade_ms": 200 if idle else 1000, "release_after_idle_s": 0.65 if idle else 60}})
    frames = [dict(at=t, h=2, v=1,
                   zones=[((i * 41 + j * 23) % 256, (i * 13 + j * 59) % 256, (i * 83 + j * 7) % 256)
                          for j in range(6)]) for i, t in enumerate(arrival_times)]

    class Clock:
        now = 0.0

        def advance(self, target):
            self.now = max(self.now, target)
            if hold and self.now >= hold[0]:
                sync._hold_until = hold[1]

    clock = Clock()

    class Stop:
        def is_set(self):
            return clock.now >= duration

        def wait(self, seconds):
            clock.advance(min(duration, clock.now + seconds))
            return self.is_set()

    class Slot:
        consumed = -1

        def latest(self):
            return next(((i, f) for i, f in reversed(list(enumerate(frames))) if f["at"] <= clock.now), (-1, None))

        def wait_for_new(self, timeout):
            if self.latest()[0] != self.consumed:
                return True
            nxt = next((f["at"] for f in frames if f["at"] > clock.now), float("inf"))
            clock.advance(min(clock.now + timeout, nxt))
            return self.latest()[0] != self.consumed

        def get_if_new(self):
            i, frame = self.latest()
            fresh = i != self.consumed
            self.consumed = i
            return (None if frame is None else edges.EdgeFrame(frame["h"], frame["v"], frame["zones"], frame["at"], i, "fixture"), fresh)

    sends = []
    with patch.object(service.time, "monotonic", lambda: clock.now):
        sync = service.SyncService(cfg)
        sync.receiver = SimpleNamespace(slot=Slot(), frames_received=0)
        sync._stop = Stop()
        sync._prepare_pipeline(service.parse_channels(area), area["id"])
        sync._send_on_arrival = on_arrival
        sync._keepalive = 1 / cfg.output["keepalive_hz"]

        def transmit(_, message):
            sends.append(dict(at=clock.now, message=message.hex()))
            clock.advance(clock.now + send_cost)

        sync._transmit = transmit
        sync._tick_until_stopped(1 / cfg.output["rate_hz"], cfg.output["brightness"],
                                cfg.output["idle_after_s"], cfg.output["idle_fade_ms"] / 1000,
                                cfg.output["release_after_idle_s"], 30, 0, None)
    return dict(name=name, area=area, output=cfg.output, frames=frames, hold=hold,
                send_cost=send_cost, sends=sends)


def generate():
    area = default_area()
    # Force two channels to share a light, and nontrivial names/order.
    area["channels"][1]["members"] = area["channels"][0]["members"]
    sparse = {"id": area["id"], "channels": [{"position": {"x": 1}},
              {"channel_id": 19}, {"channel_id": 3, "position": {"x": -3, "y": 2, "z": 0.4}}]}
    parsed = []
    for value in (area, sparse):
        parsed.append(dict(area=value, channels=[dict(id=c.channel_id, x=c.x, y=c.y, z=c.z, name=c.name)
                                                for c in service.parse_channels(value)]))

    lights = [
        {"id": "off", "on": {"on": False}, "dimming": {"brightness": 80}, "color": {"xy": {"x": .2, "y": .3}}},
        {"id": "white", "on": {"on": True}, "dimming": {"brightness": 54}, "color": {"xy": {"x": .3, "y": .4}},
         "color_temperature": {"mirek": 233, "mirek_valid": True}},
        {"id": "colour", "on": {"on": True}, "dimming": {"brightness": 67}, "color": {"xy": {"x": .4, "y": .2}},
         "color_temperature": {"mirek": 300, "mirek_valid": False}},
        {"id": "minimal"}, {"id": "on", "on": {"on": True}},
    ]
    states = [bridge._light_state(light) for light in lights]
    restore = []
    client = bridge.Bridge("127.0.0.1")
    client._clip_v2 = lambda method, path, body=None: restore.append(dict(method=method, path="/clip/v2" + path, body=body))
    client.restore_light_states(states)

    repairs = []
    samples = [[(0, 135, 0)] * 6, [(0, 0, 0)] * 6,
               [(0, 135, 0), (255, 0, 0), (0, 135, 0), (0, 0, 255)],
               [(0, 135, 0), (0, 135, 0), (1, 2, 3), (0, 135, 0), (4, 5, 6)],
               [(0, g, 0) for g in (0, 125, 126, 135, 142, 143, 255)],
               [(1, 135, 0), (0, 135, 1), (0, 135, 0)]]
    for zones in samples:
        fixed, count = edges.repair_unwritten(zones)
        repairs.append(dict(zones=zones, repaired=fixed, count=count))

    outputs = [sender_case("arrival-13fps", [i / 13.4 for i in range(20)]),
               sender_case("fixed-25hz", [i / 13.4 for i in range(20)], on_arrival=False),
               sender_case("fast-capture", [i / 60 for i in range(70)]),
               sender_case("empty-keepalive", []),
               sender_case("slow-send", [i / 13.4 for i in range(20)], send_cost=.06),
               sender_case("hold-expiry", [i / 13.4 for i in range(20)], hold=[.15, .4]),
               sender_case("idle-fade-release", [0], duration=2, idle=True)]
    # Config's untouched sections share DEFAULTS. Isolate the mutable output
    # section so exercising pause() cannot turn off every subsequent fixture.
    failing_config = config.Config({"output": {"enabled": True}})
    power = service.SyncService(failing_config)
    with patch.object(failing_config, "save", side_effect=OSError("synthetic storage failure")), patch.object(service.log, "warning"):
        power.pause()
    # Use actual sender messages above for fade; these are the defaults imported
    # alongside them, rather than a second implementation of gain arithmetic.
    return dict(provenance={str(p.relative_to(ROOT)): hashlib.sha256(p.read_bytes()).hexdigest()
                           for p in (ROOT / "hue/huesync/bridge.py", ROOT / "hue/huesync/service.py", ROOT / "hue/huesync/edges.py")},
                certificates=certificates(), parsed=parsed, lights=lights, states=states,
                restore=restore, repairs=repairs, sender=outputs, defaults=config.DEFAULTS,
                power_persistence_failure=dict(enabled=power.enabled, config_enabled=failing_config.output["enabled"]))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    path = HERE / "native.json"
    if args.check and any(not (HERE / (name + ".der")).exists() for name in ("bridge", "changed", "wrong-subject")):
        raise SystemExit("A committed public certificate fixture is missing.")
    payload = render(generate()) + "\n"
    if args.check:
        if not path.exists() or path.read_text() != payload:
            raise SystemExit("Native fixtures are stale; regenerate and review the Python changes.")
        print("Native fixtures match Python.")
    else:
        path.write_text(payload)
        print("Generated native fixtures from Python.")


if __name__ == "__main__":
    main()

#!/usr/bin/env python3
"""Execute Python's entertainment-area listing API for the TV picker oracle."""
import argparse
from copy import deepcopy
import hashlib
import json
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "hue"))
from huesync import bridge  # noqa: E402
from tests.mock_bridge import default_area  # noqa: E402


def generate():
    upstairs = default_area()
    upstairs["metadata"] = {"name": "Upstairs"}
    downstairs = deepcopy(upstairs)
    downstairs["id"] = "00000000-0000-0000-0000-000000000099"
    downstairs["metadata"] = {"name": "Downstairs"}
    cases = []
    for name, payload in [
        ("two-areas", {"errors": [], "data": [upstairs, downstairs]}),
        ("empty", {"errors": [], "data": []}),
        ("rejected", {"errors": [{"description": "synthetic rejection"}], "data": []}),
    ]:
        requests = []
        client = bridge.Bridge("127.0.0.1")

        def request(method, path, body=None):
            requests.append({"method": method, "path": path, "body": body})
            return payload

        client._request = request
        try:
            result = client.entertainment_configurations()
            failed = False
        except bridge.BridgeError:
            result, failed = None, True
        cases.append(dict(name=name, payload=payload, requests=requests, result=result, failed=failed))
    return {"python_sha256": hashlib.sha256((ROOT / "hue/huesync/bridge.py").read_bytes()).hexdigest(), "cases": cases}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    path = Path(__file__).parent / "fixtures/area-listing.json"
    rendered = json.dumps(generate(), indent=2) + "\n"
    if args.check:
        if path.read_text() != rendered:
            raise SystemExit("Area-listing fixtures differ from Python.")
        print("Area-listing fixtures match Python.")
    else:
        path.write_text(rendered)
        print("Generated area-listing fixtures from Python.")

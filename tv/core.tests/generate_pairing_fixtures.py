#!/usr/bin/env python3
"""Execute unchanged Python pairing with synthetic HTTP responses, never a real bridge."""
import argparse
import hashlib
import io
import json
from pathlib import Path
import sys
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "hue"))
from huesync import bridge  # noqa: E402


def generate():
    responses = {
        "button": [{"error": {"type": 101, "description": "link button not pressed"}}],
        "success": [{"success": {"username": "pairing-oracle-user", "clientkey": "00112233445566778899AABBCCDDEEFF"}}],
        "missing-clientkey": [{"success": {"username": "pairing-oracle-user"}}],
        "rejected": [{"error": {"type": 1, "description": "synthetic rejection"}}],
        "empty": [],
        "object": {},
    }
    cases = []
    for name, response in responses.items():
        requests = []

        def respond(request, **kwargs):
            requests.append(dict(method=request.get_method(), path="/api",
                                 body=json.loads(request.data),
                                 authenticated=request.has_header("Hue-application-key")))
            return io.BytesIO(json.dumps(response).encode())

        client = bridge.Bridge("127.0.0.1")
        result = None
        with patch.object(bridge, "urlopen", side_effect=respond):
            try:
                result = client.pair("tizenhuesync#tv")
                outcome = "success"
            except bridge.LinkButtonNotPressed:
                outcome = "button"
            except bridge.BridgeError:
                outcome = "error"
        cases.append(dict(name=name, response=response, requests=requests, outcome=outcome, credentials=result))
    return dict(provenance={"hue/huesync/bridge.py": hashlib.sha256((ROOT / "hue/huesync/bridge.py").read_bytes()).hexdigest()}, cases=cases)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    path = Path(__file__).parent / "fixtures/pairing.json"
    payload = json.dumps(generate(), indent=2, sort_keys=True) + "\n"
    if args.check:
        if path.read_text() != payload:
            raise SystemExit("Pairing fixtures are stale. Regenerate and review.")
        print("Pairing fixtures match unchanged Python.")
    else:
        path.write_text(payload)
        print("Generated synthetic pairing fixtures from Python.")

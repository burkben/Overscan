"""Compare synthetic oracles across host math libraries without changing packets.

The C# parity tests use the same absolute 1e-12 tolerance for intermediate
doubles. Source hashes, types, structure, integers and encoded wire messages
remain exact. Never regenerate expected values merely to pass a port test.
"""
import json
import math

FLOAT_TOLERANCE = 1e-12


def mismatch(expected, actual, path="$"):
    if type(expected) is not type(actual):
        return path + ": type differs"
    if isinstance(expected, dict):
        if expected.keys() != actual.keys():
            return path + ": keys differ"
        for key in expected:
            difference = mismatch(expected[key], actual[key], path + "." + key)
            if difference:
                return difference
    elif isinstance(expected, list):
        if len(expected) != len(actual):
            return path + ": length differs"
        for index, (left, right) in enumerate(zip(expected, actual)):
            difference = mismatch(left, right, path + "[" + str(index) + "]")
            if difference:
                return difference
    elif isinstance(expected, float):
        if (not math.isfinite(expected) or not math.isfinite(actual)
                or not math.isclose(expected, actual, rel_tol=0, abs_tol=FLOAT_TOLERANCE)):
            return path + ": floating result differs beyond 1e-12"
    elif expected != actual:
        return path + ": value differs"
    return None


def check_fixture(path, payload):
    if not path.exists():
        raise SystemExit("Missing fixture: " + path.name)
    difference = mismatch(json.loads(path.read_text()), json.loads(payload))
    if difference:
        raise SystemExit(path.name + ": " + difference + "; review the reference changes.")

"""On-disk configuration.

Everything the service needs to start unattended lives in one JSON file: which
bridge, which credentials, which entertainment area, and the tuning.  Pairing
writes it; `huesync run` reads it and needs nothing else.  That is what makes
"no manual steps after the service starts" achievable -- there is no interactive
step left in the run path.
"""

from __future__ import annotations

import json
import os
import stat
from typing import Any, Dict, Optional

DEFAULT_PATH = os.path.join(
    os.environ.get("XDG_CONFIG_HOME") or os.path.expanduser("~/.config"),
    "tizenhuesync", "hue.json")


class ConfigError(Exception):
    pass


DEFAULTS: Dict[str, Any] = {
    "bridge": {
        "ip": None,
        "id": None,
        "cert_sha256": None,
        "username": None,     # PSK identity, and the CLIP v2 application key
        "clientkey": None,    # PSK, 32 hex characters
        # Overridable only so the whole stack can be pointed at the mock bridge
        # in tests; a real bridge is always 443 and 2100.
        "https_port": 443,
        "stream_port": 2100,
    },
    "area": {
        "id": None,
        "name": None,
    },
    "input": {
        "port": 9001,
        "bind": "0.0.0.0",
        # The TV broadcasts AMBILIGHT_DISCOVER on 9003 and streams to whoever
        # answers. Without a reply it never learns this host exists.
        "respond_to_discovery": True,
        "discovery_port": 9003,
        # Normally worked out per-request from the route back to the TV; set it
        # only where that is wrong (unusual NAT, or a container without host
        # networking).
        "advertise_ip": None,
        # Workaround for github issue #1: the TV's capture returns success while
        # leaving part of its buffer unwritten, and those zones arrive as a
        # vivid green that is not on screen. Substitute the nearest good
        # neighbour rather than transmitting unwritten memory. Harmless once the
        # capture side stops doing it -- it simply never triggers.
        "repair_unwritten_zones": True,
    },
    # The control page and its API. On by default: without it the only way to
    # stop the lights is an SSH session, which is the wrong answer when someone
    # just wants to watch television.
    "web": {
        "enabled": True,
        "port": 9080,
        "bind": "0.0.0.0",
    },
    "output": {
        # Whether to drive the lights at all. Persisted, so turning it off from
        # the control page survives a restart of the service or the host --
        # an off switch that silently turns itself back on is not an off switch.
        "enabled": True,
        # The bridge pushes to Zigbee at 25 Hz. Streaming faster is accepted by
        # the API and then discarded, so it buys nothing and costs CPU and Wi-Fi
        # airtime.
        "rate_hz": 25.0,
        # Wake the sender when a frame arrives rather than only on a fixed-phase
        # tick. Never exceeds rate_hz; it only removes the wait between a frame
        # landing and the next tick boundary, which was the largest latency term
        # this service controls. Set false to go back to fixed-phase ticking.
        "send_on_arrival": True,
        # How often to repeat the last frame when nothing new has arrived. Only
        # needs to be often enough that the bridge does not time the stream out;
        # the bridge already holds the last value between packets, so repeating
        # at the full send rate adds traffic without adding information -- and
        # anchors the send phase in a way that costs latency.
        "keepalive_hz": 5.0,
        "brightness": 1.0,
        "sigma": 0.45,
        "blend_in_linear": True,
        # "absolute" trusts the positions from the Hue app. "stretch" fits the
        # lights' own bounding box to the screen, for rooms where the array does
        # not surround the TV -- otherwise part of the picture drives nothing.
        "fit": "absolute",
        # When the TV stops sending: fade out rather than freeze on the last
        # frame, then release the lights entirely so they return to whatever
        # they were doing before.
        "idle_after_s": 3.0,
        "idle_fade_ms": 1000.0,
        "release_after_idle_s": 60.0,
        "stats_interval_s": 30.0,
    },
}


def _merge(base: Dict[str, Any], override: Dict[str, Any]) -> Dict[str, Any]:
    out = dict(base)
    for key, value in override.items():
        if isinstance(value, dict) and isinstance(out.get(key), dict):
            out[key] = _merge(out[key], value)
        else:
            out[key] = value
    return out


class Config:
    def __init__(self, data: Optional[Dict[str, Any]] = None,
                 path: str = DEFAULT_PATH):
        self.path = path
        self.data = _merge(DEFAULTS, data or {})

    # -- persistence ---------------------------------------------------------

    @classmethod
    def load(cls, path: str = DEFAULT_PATH) -> "Config":
        if not os.path.exists(path):
            return cls({}, path)
        try:
            with open(path, "r", encoding="utf-8") as fh:
                data = json.load(fh)
        except (OSError, ValueError) as exc:
            raise ConfigError("could not read %s: %s" % (path, exc))
        if not isinstance(data, dict):
            raise ConfigError("%s does not contain a JSON object" % path)
        return cls(data, path)

    def save(self) -> None:
        directory = os.path.dirname(self.path)
        if directory:
            os.makedirs(directory, exist_ok=True)
        tmp = self.path + ".tmp"
        with open(tmp, "w", encoding="utf-8") as fh:
            json.dump(self.data, fh, indent=2, sort_keys=True)
            fh.write("\n")
        # The clientkey is the PSK: anyone holding it can drive the lights.
        os.chmod(tmp, stat.S_IRUSR | stat.S_IWUSR)
        os.replace(tmp, self.path)

    # -- typed accessors -----------------------------------------------------

    @property
    def bridge(self) -> Dict[str, Any]:
        return self.data["bridge"]

    @property
    def area(self) -> Dict[str, Any]:
        return self.data["area"]

    @property
    def input(self) -> Dict[str, Any]:
        return self.data["input"]

    @property
    def output(self) -> Dict[str, Any]:
        return self.data["output"]

    @property
    def web(self) -> Dict[str, Any]:
        return self.data["web"]

    @property
    def is_paired(self) -> bool:
        return bool(self.bridge.get("username") and self.bridge.get("clientkey"))

    def psk(self) -> bytes:
        key = self.bridge.get("clientkey") or ""
        try:
            return bytes.fromhex(key)
        except ValueError:
            raise ConfigError("clientkey in %s is not hexadecimal" % self.path)

    def psk_identity(self) -> bytes:
        username = self.bridge.get("username") or ""
        return username.encode("ascii")

    def require_paired(self) -> None:
        if not self.is_paired:
            raise ConfigError(
                "no bridge credentials in %s.\nRun `huesync pair` first: it "
                "finds the bridge, asks you to press the link button once, and "
                "stores the key." % self.path)

    def require_area(self) -> None:
        if not self.area.get("id"):
            raise ConfigError(
                "no entertainment area selected in %s.\nRun `huesync areas` to "
                "list them and `huesync select <id>` to choose one." % self.path)

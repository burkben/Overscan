"""Talking to the Hue bridge over HTTPS: discovery, pairing, entertainment areas.

Everything here is the control plane.  The streaming itself never touches this
module -- it goes over DTLS on UDP 2100 once an entertainment configuration has
been started.

Certificate handling
--------------------
Bridge certificates are self-signed under a Signify root whose own validity
expired in November 2020, so ordinary chain validation cannot succeed and every
client in the wild does something else.  What we do:

  * The leaf's Common Name must equal the bridge id.  A bridge cannot present
    another bridge's certificate and be accepted as this one.
  * The leaf is pinned on first contact and checked on every later connection,
    so a substituted bridge on the same address is refused.

That is trust-on-first-use.  It is honest about what it gives you -- protection
after the first connection, not before -- and it is strictly better than the
`verify=False` this would otherwise be.
"""

from __future__ import annotations

import hashlib
import json
import logging
import platform
import socket
import ssl
import struct
import time
from typing import Any, Dict, List, Optional, Tuple
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen

log = logging.getLogger(__name__)

HTTPS_PORT = 443
ENTERTAINMENT_PORT = 2100
DISCOVERY_URL = "https://discovery.meethue.com"
MDNS_SERVICE = "_hue._tcp.local"

# The bridge returns this while it waits for the physical link button.
ERR_LINK_BUTTON_NOT_PRESSED = 101


class BridgeError(Exception):
    pass


class LinkButtonNotPressed(BridgeError):
    pass


class CertificatePinMismatch(BridgeError):
    pass


# ---------------------------------------------------------------------------
# Discovery
# ---------------------------------------------------------------------------


def _mdns_query(timeout: float = 3.0) -> List[str]:
    """Ask for `_hue._tcp.local` over multicast DNS and collect the A records.

    Written against raw sockets rather than a dependency because the whole point
    of this service is that it starts unattended on a Mac or a Linux box with
    nothing installed but Python.  Only what we need is parsed: the answer
    section's A records.
    """
    name = MDNS_SERVICE.split(".")
    qname = b"".join(bytes([len(p)]) + p.encode("ascii") for p in name if p) + b"\x00"
    # id=0, flags=0 (standard query), 1 question, PTR (12), class IN (1)
    query = struct.pack("!HHHHHH", 0, 0, 1, 0, 0, 0) + qname + struct.pack("!HH", 12, 1)

    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    sock.settimeout(0.4)
    found: List[str] = []
    try:
        sock.sendto(query, ("224.0.0.251", 5353))
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            try:
                data, addr = sock.recvfrom(65535)
            except socket.timeout:
                continue
            if b"hue" not in data.lower() and b"Philips" not in data:
                continue
            # The responder's own source address is the bridge; parsing the full
            # record set to rediscover that would be effort for nothing.
            if addr[0] not in found:
                found.append(addr[0])
    except OSError as exc:
        log.debug("mDNS discovery unavailable: %s", exc)
    finally:
        sock.close()
    return found


def _discovery_service(timeout: float = 5.0) -> List[str]:
    try:
        with urlopen(DISCOVERY_URL, timeout=timeout) as resp:
            entries = json.loads(resp.read().decode("utf-8"))
        return [e["internalipaddress"] for e in entries if e.get("internalipaddress")]
    except (URLError, HTTPError, ValueError, KeyError, socket.timeout) as exc:
        log.debug("discovery.meethue.com unavailable: %s", exc)
        return []


def discover(expected_bridge_id: Optional[str] = None,
             timeout: float = 6.0) -> List[Tuple[str, str]]:
    """Find bridges on the LAN. Returns [(ip, bridge_id), ...].

    mDNS first: it works with no internet connection, which is the case that
    matters for a service that has to come back up on its own after a router
    reboot.  The cloud discovery endpoint is the fallback.
    """
    candidates: List[str] = []
    for ip in _mdns_query(min(timeout, 3.0)):
        if ip not in candidates:
            candidates.append(ip)
    for ip in _discovery_service(timeout):
        if ip not in candidates:
            candidates.append(ip)

    out: List[Tuple[str, str]] = []
    for ip in candidates:
        try:
            cfg = unauthenticated_config(ip)
        except BridgeError as exc:
            log.debug("%s did not answer as a bridge: %s", ip, exc)
            continue
        bridge_id = str(cfg.get("bridgeid", "")).lower()
        if expected_bridge_id and bridge_id != expected_bridge_id.lower():
            log.debug("%s is bridge %s, not %s", ip, bridge_id, expected_bridge_id)
            continue
        out.append((ip, bridge_id))
    return out


def unauthenticated_config(ip: str, timeout: float = 4.0,
                           port: int = HTTPS_PORT) -> Dict[str, Any]:
    """`/api/config` is readable without a key and identifies the bridge."""
    ctx = _permissive_context()
    url = "https://%s:%d/api/config" % (ip, port)
    try:
        with urlopen(Request(url), timeout=timeout, context=ctx) as resp:
            return json.loads(resp.read().decode("utf-8"))
    except (URLError, HTTPError, ValueError, socket.timeout, ssl.SSLError) as exc:
        raise BridgeError("could not read %s: %s" % (url, exc))


# ---------------------------------------------------------------------------
# TLS
# ---------------------------------------------------------------------------


def _permissive_context() -> ssl.SSLContext:
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    ctx.check_hostname = False
    ctx.verify_mode = ssl.CERT_NONE
    # Bridge firmware negotiates TLS 1.2 with a limited suite list; on a modern
    # OpenSSL the default security level rejects it outright.
    try:
        ctx.set_ciphers("DEFAULT@SECLEVEL=1")
    except ssl.SSLError:
        pass
    return ctx


def fetch_certificate(ip: str, timeout: float = 4.0,
                      port: int = HTTPS_PORT) -> bytes:
    """The bridge's leaf certificate in DER form."""
    ctx = _permissive_context()
    try:
        with socket.create_connection((ip, port), timeout=timeout) as raw:
            with ctx.wrap_socket(raw, server_hostname=ip) as tls:
                der = tls.getpeercert(binary_form=True)
    except (OSError, ssl.SSLError) as exc:
        raise BridgeError("could not read the certificate of %s: %s" % (ip, exc))
    if not der:
        raise BridgeError("%s presented no certificate" % ip)
    return der


def certificate_fingerprint(der: bytes) -> str:
    return hashlib.sha256(der).hexdigest()


def certificate_common_name(der: bytes) -> str:
    """The leaf's *subject* Common Name, which on a Hue bridge is its bridge id.

    Parsed properly rather than by scanning the DER for the CN object
    identifier.  A real bridge certificate carries two Common Names --

        subject: CN=001788fffe000001, O=Philips Hue, C=NL
        issuer:  CN=root-bridge,      O=Philips Hue, C=NL

    -- and the issuer comes first in the encoding, so a scan for the first match
    returns `root-bridge` for every bridge ever made, which identifies nothing.
    `cryptography` is already required for AES-GCM in the DTLS client, so there
    is no dependency to save here.
    """
    from cryptography import x509
    from cryptography.x509.oid import NameOID

    try:
        cert = x509.load_der_x509_certificate(der)
        attrs = cert.subject.get_attributes_for_oid(NameOID.COMMON_NAME)
    except Exception as exc:                 # malformed certificate
        log.debug("could not parse the bridge certificate: %s", exc)
        return ""
    if not attrs:
        return ""
    value = attrs[0].value
    return value if isinstance(value, str) else value.decode("utf-8", "replace")


# ---------------------------------------------------------------------------
# Bridge client
# ---------------------------------------------------------------------------


class Bridge:
    """CLIP v2 client for one bridge."""

    def __init__(self, ip: str, application_key: Optional[str] = None,
                 bridge_id: Optional[str] = None,
                 cert_fingerprint: Optional[str] = None,
                 timeout: float = 6.0, port: int = HTTPS_PORT):
        self.ip = ip
        self.port = port
        self.application_key = application_key
        self.bridge_id = (bridge_id or "").lower()
        self.cert_fingerprint = cert_fingerprint
        self.timeout = timeout
        self._ctx = _permissive_context()

    # -- identity ------------------------------------------------------------

    def verify_identity(self) -> str:
        """Check the certificate against the pin and the bridge id.

        Returns the fingerprint, so a caller pairing for the first time can
        store it.
        """
        der = fetch_certificate(self.ip, self.timeout, self.port)
        fingerprint = certificate_fingerprint(der)

        if self.cert_fingerprint and fingerprint != self.cert_fingerprint:
            raise CertificatePinMismatch(
                "the certificate at %s does not match the one pinned for this "
                "bridge.\n  pinned: %s\n  seen:   %s\nIf the bridge was "
                "replaced or factory reset, pair again to re-pin it."
                % (self.ip, self.cert_fingerprint, fingerprint))

        cn = certificate_common_name(der).lower()
        if self.bridge_id and cn and cn != self.bridge_id:
            raise BridgeError(
                "%s presents a certificate for bridge %s, but this "
                "configuration is for %s" % (self.ip, cn, self.bridge_id))
        return fingerprint

    # -- HTTP ----------------------------------------------------------------

    def _request(self, method: str, path: str, body: Optional[Any] = None,
                 authenticated: bool = True) -> Any:
        url = "https://%s:%d%s" % (self.ip, self.port, path)
        headers = {"Accept": "application/json"}
        data = None
        if body is not None:
            data = json.dumps(body).encode("utf-8")
            headers["Content-Type"] = "application/json"
        if authenticated:
            if not self.application_key:
                raise BridgeError("no application key; run `huesync pair` first")
            headers["hue-application-key"] = self.application_key

        req = Request(url, data=data, headers=headers, method=method)
        try:
            with urlopen(req, timeout=self.timeout, context=self._ctx) as resp:
                raw = resp.read().decode("utf-8")
        except HTTPError as exc:
            detail = exc.read().decode("utf-8", "replace")[:400]
            raise BridgeError("%s %s -> HTTP %d: %s" % (method, path, exc.code, detail))
        except (URLError, socket.timeout, ssl.SSLError) as exc:
            raise BridgeError("%s %s failed: %s" % (method, path, exc))
        if not raw:
            return None
        try:
            return json.loads(raw)
        except ValueError:
            raise BridgeError("%s %s returned non-JSON: %.200r" % (method, path, raw))

    def _clip_v2(self, method: str, path: str, body: Optional[Any] = None) -> List[Any]:
        payload = self._request(method, "/clip/v2" + path, body)
        if not isinstance(payload, dict):
            raise BridgeError("unexpected CLIP v2 response for %s" % path)
        errors = payload.get("errors") or []
        if errors:
            raise BridgeError("bridge rejected %s %s: %s"
                              % (method, path,
                                 "; ".join(str(e.get("description", e)) for e in errors)))
        return payload.get("data") or []

    # -- pairing -------------------------------------------------------------

    def pair(self, device_type: Optional[str] = None) -> Tuple[str, str]:
        """One attempt at creating an application key.

        Raises LinkButtonNotPressed if the bridge is still waiting for the
        button; the caller decides how long to keep trying.
        """
        if device_type is None:
            host = platform.node().split(".")[0] or "host"
            device_type = ("tizenhuesync#%s" % host)[:40]
        payload = self._request("POST", "/api",
                                {"devicetype": device_type,
                                 "generateclientkey": True},
                                authenticated=False)
        if not isinstance(payload, list) or not payload:
            raise BridgeError("unexpected pairing response: %r" % (payload,))
        entry = payload[0]
        if "error" in entry:
            err = entry["error"]
            if err.get("type") == ERR_LINK_BUTTON_NOT_PRESSED:
                raise LinkButtonNotPressed(err.get("description", "link button not pressed"))
            raise BridgeError("pairing failed: %s" % err.get("description", err))
        success = entry.get("success") or {}
        username = success.get("username")
        clientkey = success.get("clientkey")
        if not username or not clientkey:
            raise BridgeError("bridge did not return both a username and a "
                              "clientkey; is this an older bridge without "
                              "entertainment support? got %r" % (success,))
        self.application_key = username
        return username, clientkey

    # -- entertainment configurations ----------------------------------------

    def entertainment_configurations(self) -> List[Dict[str, Any]]:
        return self._clip_v2("GET", "/resource/entertainment_configuration")

    def entertainment_configuration(self, config_id: str) -> Dict[str, Any]:
        data = self._clip_v2("GET",
                             "/resource/entertainment_configuration/%s" % config_id)
        if not data:
            raise BridgeError("no entertainment configuration with id %s" % config_id)
        return data[0]

    def start_stream(self, config_id: str) -> None:
        self._clip_v2("PUT", "/resource/entertainment_configuration/%s" % config_id,
                      {"action": "start"})

    def stop_stream(self, config_id: str) -> None:
        self._clip_v2("PUT", "/resource/entertainment_configuration/%s" % config_id,
                      {"action": "stop"})

    def light_ids_for(self, config: Dict[str, Any]) -> List[str]:
        """Light resource ids backing an entertainment configuration.

        `light_services` is the direct list and is what current firmware
        returns.  The fallback has to go via the `entertainment` resources,
        because a channel's members reference *entertainment* services, never
        lights -- so matching members on `rtype == "light"` would look like a
        fallback while resolving nothing at all.  Each entertainment service
        names its light in `renderer_reference`.
        """
        ids: List[str] = []
        for svc in config.get("light_services") or []:
            rid = svc.get("rid")
            if rid and rid not in ids:
                ids.append(rid)
        if ids:
            return ids

        try:
            renderers = self.entertainment_to_light()
        except BridgeError as exc:
            log.warning("could not resolve the area's lights: %s", exc)
            return []
        for channel in config.get("channels") or []:
            for member in channel.get("members") or []:
                svc = member.get("service") or {}
                light = renderers.get(svc.get("rid"))
                if light and light not in ids:
                    ids.append(light)
        return ids

    def entertainment_to_light(self) -> Dict[str, str]:
        """entertainment service rid -> the light resource it renders."""
        out: Dict[str, str] = {}
        for entry in self._clip_v2("GET", "/resource/entertainment"):
            rid = entry.get("id")
            ref = entry.get("renderer_reference") or {}
            if rid and ref.get("rtype") == "light" and ref.get("rid"):
                out[rid] = ref["rid"]
        return out

    def set_transition_time_zero(self, light_ids: List[str]) -> int:
        """Pin every light in the area to an instantaneous transition.

        The bridge's default transition is 400 ms.  At 25 Hz that is ten frames
        of Zigbee traffic spent crossfading towards a colour that has already
        been superseded nine times, and the visible result is a smeared, laggy
        wash rather than light that tracks the picture.  `dynamics.duration = 0`
        is the CLIP v2 spelling of `transitiontime: 0`.

        Returns the number of lights successfully set.  A light that refuses the
        property is logged and skipped rather than aborting the run: a partly
        applied setting still beats not starting at all, and the log says which
        light to look at.
        """
        applied = 0
        for rid in light_ids:
            try:
                self._clip_v2("PUT", "/resource/light/%s" % rid,
                              {"dynamics": {"duration": 0}})
                applied += 1
            except BridgeError as exc:
                log.warning("could not set transition time 0 on light %s: %s",
                            rid, exc)
        return applied

    # -- putting the lights back ---------------------------------------------

    def light_states(self, light_ids: List[str]) -> List[Dict[str, Any]]:
        """Read back enough of each light to put it the way we found it.

        Taking an entertainment area is not a read-only act: the bridge hands
        the lights to the streamer, and whatever colour the last streamed frame
        happened to carry is where they stay when it lets go.  Handing back a
        room full of lights frozen on the last frame of a film is not "off", and
        it is not what they looked like beforehand either.

        Only the four properties that describe what a light *looks* like are
        captured.  Anything else the bridge knows -- names, rooms, scenes,
        reachability -- streaming does not disturb, so restoring it would be
        writes with no effect and more chances to fail.
        """
        states: List[Dict[str, Any]] = []
        for rid in light_ids:
            try:
                data = self._clip_v2("GET", "/resource/light/%s" % rid)
            except BridgeError as exc:
                log.warning("could not read the state of light %s: %s", rid, exc)
                continue
            if data:
                states.append(_light_state(data[0]))
        return states

    def restore_light_states(self, states: List[Dict[str, Any]],
                             duration_ms: int = 400) -> int:
        """Put the lights back.  Returns the number restored.

        `duration_ms` is deliberately not 0.  Streaming pins these lights to an
        instantaneous transition because a 400 ms crossfade would smear a 25 Hz
        signal, but this is the opposite situation: one last change, watched by
        someone in the room, and a snap back to the previous colour reads as a
        glitch where a fade reads as the effect ending.
        """
        restored = 0
        for state in states:
            rid = state.get("id")
            if not rid:
                continue
            body: Dict[str, Any] = {"on": {"on": bool(state.get("on"))},
                                    "dynamics": {"duration": int(duration_ms)}}
            # Brightness and colour are only sent for a light that was on. The
            # bridge treats a dimming write as an implicit switch-on, so sending
            # them to a light that was off would turn it on -- the one outcome
            # this whole method exists to avoid.
            if state.get("on"):
                if state.get("brightness") is not None:
                    body["dimming"] = {"brightness": state["brightness"]}
                if state.get("mirek") is not None:
                    body["color_temperature"] = {"mirek": state["mirek"]}
                elif state.get("xy") is not None:
                    body["color"] = {"xy": state["xy"]}
            try:
                self._clip_v2("PUT", "/resource/light/%s" % rid, body)
                restored += 1
            except BridgeError as exc:
                log.warning("could not restore light %s: %s", rid, exc)
        return restored


def _light_state(light: Dict[str, Any]) -> Dict[str, Any]:
    """The visible state of one CLIP v2 light resource.

    A colour-temperature light reports *both* `color.xy` and
    `color_temperature`, so which one to restore is decided by `mirek_valid`:
    it is the bridge's own statement of which of the two is currently in
    effect.  Restoring xy on a light that was sitting on a white preset would
    put it back at a colour that merely approximates the white it had.
    """
    ct = light.get("color_temperature") or {}
    mirek = ct.get("mirek") if ct.get("mirek_valid") else None
    xy = (light.get("color") or {}).get("xy")
    return {
        "id": light.get("id"),
        "on": bool((light.get("on") or {}).get("on", False)),
        "brightness": (light.get("dimming") or {}).get("brightness"),
        "mirek": mirek,
        "xy": dict(xy) if isinstance(xy, dict) else None,
    }

"""A stand-in Hue bridge: CLIP v2 over HTTPS plus a DTLS-PSK stream endpoint.

Enough of a bridge to run the real service against, end to end, with no
hardware.  It answers `/api/config`, `/api` pairing, the entertainment
configuration resources and the light resources, and it accepts the DTLS session
on its own UDP port and records every HueStream message that arrives.

The DTLS half is `openssl s_server`, not a hand-written server.  That is
deliberate: the point of the exercise is to check our client against an
independent implementation, and a mock we wrote ourselves could agree with our
own bugs.
"""

from __future__ import annotations

import datetime
import json
import os
import shutil
import socket
import ssl
import subprocess
import tempfile
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from typing import Any, Dict, List, Optional, Tuple

BRIDGE_ID = "001788fffe000001"
USERNAME = "mockuser-0123456789abcdefghij"
CLIENTKEY = "0123456789abcdef0123456789abcdef"
AREA_ID = "7b5c1e2a-0f3d-4a6b-8c9d-0e1f2a3b4c5d"


def openssl_binary() -> Optional[str]:
    """An OpenSSL that can be a DTLS-PSK server.

    LibreSSL, which is what `openssl` is on macOS, cannot: it has no `-psk`
    server support.  Prefer Homebrew's OpenSSL 3 and only accept a binary that
    reports itself as OpenSSL.
    """
    for candidate in ("/opt/homebrew/opt/openssl@3/bin/openssl",
                      "/opt/homebrew/bin/openssl",
                      "/usr/local/opt/openssl@3/bin/openssl",
                      shutil.which("openssl")):
        if not candidate or not os.path.exists(candidate):
            continue
        try:
            out = subprocess.run([candidate, "version"], capture_output=True,
                                 timeout=5).stdout.decode()
        except (OSError, subprocess.SubprocessError):
            continue
        if out.startswith("OpenSSL 3") or out.startswith("OpenSSL 1.1"):
            return candidate
    return None


def free_port(kind: int = socket.SOCK_STREAM) -> int:
    s = socket.socket(socket.AF_INET, kind)
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
    s.close()
    return port


# ---------------------------------------------------------------------------
# Certificate
# ---------------------------------------------------------------------------


def make_self_signed(common_name: str, directory: str) -> Tuple[str, str]:
    """A certificate shaped like a real bridge's.

    The issuer CN is deliberately *not* the bridge id.  A real bridge presents

        subject: CN=001788fffe000001, O=Philips Hue, C=NL
        issuer:  CN=root-bridge,      O=Philips Hue, C=NL

    and an earlier version of this mock made both names the bridge id.  That
    hid a real bug: the client was reading whichever Common Name came first in
    the DER, which is the issuer's, so it would have rejected every genuine
    bridge while passing here.  A mock that is easier than the real thing is
    worse than no mock.
    """
    from cryptography import x509
    from cryptography.hazmat.primitives import hashes, serialization
    from cryptography.hazmat.primitives.asymmetric import rsa
    from cryptography.x509.oid import NameOID

    key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
    subject = x509.Name([
        x509.NameAttribute(NameOID.COMMON_NAME, common_name),
        x509.NameAttribute(NameOID.ORGANIZATION_NAME, "Philips Hue"),
        x509.NameAttribute(NameOID.COUNTRY_NAME, "NL"),
    ])
    issuer = x509.Name([
        x509.NameAttribute(NameOID.COMMON_NAME, "root-bridge"),
        x509.NameAttribute(NameOID.ORGANIZATION_NAME, "Philips Hue"),
        x509.NameAttribute(NameOID.COUNTRY_NAME, "NL"),
    ])
    now = datetime.datetime.utcnow()
    cert = (x509.CertificateBuilder()
            .subject_name(subject)
            .issuer_name(issuer)
            .public_key(key.public_key())
            .serial_number(x509.random_serial_number())
            .not_valid_before(now - datetime.timedelta(days=1))
            .not_valid_after(now + datetime.timedelta(days=365))
            .sign(key, hashes.SHA256()))

    cert_path = os.path.join(directory, "bridge.crt")
    key_path = os.path.join(directory, "bridge.key")
    with open(cert_path, "wb") as fh:
        fh.write(cert.public_bytes(serialization.Encoding.PEM))
    with open(key_path, "wb") as fh:
        fh.write(key.private_bytes(serialization.Encoding.PEM,
                                   serialization.PrivateFormat.TraditionalOpenSSL,
                                   serialization.NoEncryption()))
    return cert_path, key_path


# ---------------------------------------------------------------------------
# CLIP v2 over HTTPS
# ---------------------------------------------------------------------------


def default_area(channel_positions: Optional[List[Tuple[float, float, float]]] = None
                 ) -> Dict[str, Any]:
    """An entertainment configuration shaped like a real one.

    Default layout is a plausible living room: a gradient strip spread behind
    the TV, a lamp each side at the front, and two at the back of the room.
    """
    if channel_positions is None:
        channel_positions = [
            (-0.80, 1.00, 0.00),   # gradient strip, left of screen
            (-0.40, 1.00, 0.20),
            (0.00, 1.00, 0.30),
            (0.40, 1.00, 0.20),
            (0.80, 1.00, 0.00),    # gradient strip, right of screen
            (-1.00, 0.60, -0.40),  # floor lamp, front left
            (1.00, 0.60, -0.40),   # floor lamp, front right
            (-1.00, -0.80, 0.30),  # back of the room, left
            (1.00, -0.80, 0.30),   # back of the room, right
        ]
    channels = []
    light_services = []
    service_locations = []
    for i, (x, y, z) in enumerate(channel_positions):
        rid = "light-%04d-0000-0000-0000-00000000%04d" % (i, i)
        channels.append({
            "channel_id": i,
            "position": {"x": x, "y": y, "z": z},
            "members": [{"service": {"rid": rid, "rtype": "entertainment"},
                         "index": 0}],
        })
        light_services.append({"rid": rid, "rtype": "light"})
        service_locations.append({"service": {"rid": rid, "rtype": "entertainment"},
                                  "name": "Light %d" % i,
                                  "positions": [{"x": x, "y": y, "z": z}]})
    return {
        "id": AREA_ID,
        "type": "entertainment_configuration",
        "metadata": {"name": "Mock TV area"},
        "status": "inactive",
        "configuration_type": "screen",
        "channels": channels,
        "light_services": light_services,
        "locations": {"service_locations": service_locations},
    }


class MockBridge:
    """Runs the HTTPS control plane and, optionally, the DTLS stream endpoint."""

    def __init__(self, area: Optional[Dict[str, Any]] = None,
                 require_link_button: bool = False):
        self.area = area if area is not None else default_area()
        self.require_link_button = require_link_button

        self.https_port = 0
        self.stream_port = 0
        self.tmpdir = tempfile.mkdtemp(prefix="mock-hue-")
        self.cert_path, self.key_path = make_self_signed(BRIDGE_ID, self.tmpdir)

        # Observed behaviour, for assertions.
        self.requests: List[Tuple[str, str, Any]] = []
        self.stream_started = 0
        self.stream_stopped = 0
        self.transition_zero_lights: List[str] = []
        self.pair_attempts = 0
        # Light state the service is expected to read before it takes the area
        # and write back after it lets go. Deliberately not uniform: one light
        # off, one on a colour-temperature white, the rest on xy colours. A
        # fixture where every light looks the same cannot tell a restore that
        # replays each light's own state from one that blanket-writes a single
        # value over all of them.
        self.lights: Dict[str, Dict[str, Any]] = {}
        for i, svc in enumerate(self.area.get("light_services") or []):
            rid = svc["rid"]
            on = (i != 1)
            white = (i == 2)
            self.lights[rid] = {
                "id": rid, "type": "light",
                "on": {"on": on},
                "dimming": {"brightness": 40.0 + i * 7.0},
                "color": {"xy": {"x": 0.30 + i * 0.02, "y": 0.32 + i * 0.01}},
                "color_temperature": {"mirek": 233 if white else None,
                                      "mirek_valid": white},
            }
        # Every light PUT that is not the transition-time pin, in order.
        self.light_writes: List[Tuple[str, Dict[str, Any]]] = []

        self._httpd: Optional[ThreadingHTTPServer] = None
        self._http_thread: Optional[threading.Thread] = None
        self._openssl: Optional[subprocess.Popen] = None
        self._stream_out = os.path.join(self.tmpdir, "stream.bin")

    # -- lifecycle -----------------------------------------------------------

    def start_https(self) -> int:
        bridge = self

        class Handler(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.1"

            def log_message(self, *args):  # keep the test output readable
                pass

            def _send(self, code: int, payload: Any) -> None:
                body = json.dumps(payload).encode("utf-8")
                self.send_response(code)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

            def _body(self) -> Any:
                length = int(self.headers.get("Content-Length") or 0)
                if not length:
                    return None
                return json.loads(self.rfile.read(length).decode("utf-8"))

            def do_GET(self):
                bridge.requests.append(("GET", self.path, None))
                if self.path == "/api/config":
                    return self._send(200, {
                        "name": "Mock Bridge", "bridgeid": BRIDGE_ID.upper(),
                        "modelid": "BSB002", "apiversion": "1.78.0",
                        "swversion": "1978074000", "factorynew": False})
                if self.path == "/clip/v2/resource/entertainment":
                    # Each entertainment service names the light it renders.
                    # This is the only route from a channel member to a light,
                    # and the only one available when light_services is absent.
                    return self._send(200, {"errors": [], "data": [
                        {"id": svc["service"]["rid"],
                         "type": "entertainment",
                         "renderer_reference": {"rid": svc["service"]["rid"],
                                                "rtype": "light"}}
                        for svc in bridge.area["locations"]["service_locations"]]})
                if self.path.startswith("/clip/v2/resource/light/"):
                    rid = self.path.rsplit("/", 1)[-1]
                    light = bridge.lights.get(rid)
                    if light is None:
                        return self._send(404, {"errors": [], "data": []})
                    return self._send(200, {"errors": [], "data": [light]})
                if self.path == "/clip/v2/resource/entertainment_configuration":
                    return self._send(200, {"errors": [], "data": [bridge.area]})
                if self.path == ("/clip/v2/resource/entertainment_configuration/"
                                 + bridge.area["id"]):
                    return self._send(200, {"errors": [], "data": [bridge.area]})
                return self._send(404, {"errors": [{"description": "not found"}],
                                        "data": []})

            def do_POST(self):
                body = self._body()
                bridge.requests.append(("POST", self.path, body))
                if self.path == "/api":
                    bridge.pair_attempts += 1
                    if bridge.require_link_button and bridge.pair_attempts < 3:
                        return self._send(200, [{"error": {
                            "type": 101, "address": "",
                            "description": "link button not pressed"}}])
                    return self._send(200, [{"success": {
                        "username": USERNAME, "clientkey": CLIENTKEY.upper()}}])
                return self._send(404, {"errors": [{"description": "not found"}]})

            def do_PUT(self):
                body = self._body()
                bridge.requests.append(("PUT", self.path, body))
                prefix = "/clip/v2/resource/entertainment_configuration/"
                if self.path.startswith(prefix):
                    action = (body or {}).get("action")
                    if action == "start":
                        bridge.stream_started += 1
                        bridge.area["status"] = "active"
                    elif action == "stop":
                        bridge.stream_stopped += 1
                        bridge.area["status"] = "inactive"
                    return self._send(200, {"errors": [], "data": [
                        {"rid": bridge.area["id"],
                         "rtype": "entertainment_configuration"}]})
                if self.path.startswith("/clip/v2/resource/light/"):
                    rid = self.path.rsplit("/", 1)[-1]
                    duration = ((body or {}).get("dynamics") or {}).get("duration")
                    if duration == 0 and set(body or {}) == {"dynamics"}:
                        bridge.transition_zero_lights.append(rid)
                    else:
                        bridge.light_writes.append((rid, body or {}))
                    return self._send(200, {"errors": [], "data": [
                        {"rid": rid, "rtype": "light"}]})
                return self._send(404, {"errors": [{"description": "not found"}]})

        self.https_port = free_port()
        httpd = ThreadingHTTPServer(("127.0.0.1", self.https_port), Handler)
        ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        ctx.load_cert_chain(self.cert_path, self.key_path)
        httpd.socket = ctx.wrap_socket(httpd.socket, server_side=True)
        self._httpd = httpd
        self._http_thread = threading.Thread(target=httpd.serve_forever,
                                             kwargs={"poll_interval": 0.1},
                                             daemon=True)
        self._http_thread.start()
        return self.https_port

    def start_stream_endpoint(self, openssl: str) -> int:
        """DTLS-PSK listener; received application data lands in a file."""
        self.stream_port = free_port(socket.SOCK_DGRAM)
        out = open(self._stream_out, "wb")
        self._openssl = subprocess.Popen(
            [openssl, "s_server", "-dtls1_2", "-listen",
             "-accept", "%d" % self.stream_port, "-nocert",
             "-psk_identity", USERNAME, "-psk", CLIENTKEY,
             "-cipher", "PSK-AES128-GCM-SHA256", "-quiet"],
            stdin=subprocess.PIPE, stdout=out, stderr=subprocess.DEVNULL)
        self._stream_file = out
        time.sleep(0.6)  # let it bind before anyone connects
        return self.stream_port

    def stream_bytes(self) -> bytes:
        try:
            self._stream_file.flush()
        except (AttributeError, ValueError):
            pass
        try:
            with open(self._stream_out, "rb") as fh:
                return fh.read()
        except OSError:
            return b""

    def stop(self) -> None:
        if self._httpd is not None:
            self._httpd.shutdown()
            self._httpd.server_close()
            self._httpd = None
        if self._openssl is not None:
            self._openssl.terminate()
            try:
                self._openssl.wait(timeout=3)
            except subprocess.TimeoutExpired:
                self._openssl.kill()
                self._openssl.wait(timeout=3)
            if self._openssl.stdin is not None:
                try:
                    self._openssl.stdin.close()
                except OSError:
                    pass
            self._openssl = None
        try:
            self._stream_file.close()
        except (AttributeError, ValueError):
            pass
        shutil.rmtree(self.tmpdir, ignore_errors=True)

    def __enter__(self) -> "MockBridge":
        return self

    def __exit__(self, *exc) -> None:
        self.stop()

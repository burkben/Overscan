#!/usr/bin/env python3
"""Expose the unchanged Python mock bridge to the laptop C# integration tests.

stdin/stdout are a private test-control channel. All credentials are the mock's
public synthetic fixtures, never the user's bridge configuration.
"""
import json
from pathlib import Path
import socket
import subprocess
import sys
import time

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "hue"))
from huesync import bridge as reference  # noqa: E402
from tests.mock_bridge import MockBridge, openssl_binary, free_port, BRIDGE_ID, USERNAME, CLIENTKEY  # noqa: E402
from cryptography import x509  # noqa: E402
from cryptography.hazmat.primitives.serialization import Encoding  # noqa: E402


def emit(value):
    print(json.dumps(value), flush=True)


class ObservedMockBridge(MockBridge):
    """Keep the Python HTTP oracle; expose OpenSSL's decoded close alerts too."""

    def start_https(self):
        port = super().start_https()
        bridge = self
        reference_handler = self._httpd.RequestHandlerClass

        class Handler(reference_handler):
            def do_GET(self):
                if self.path == "/clip/v2/resource/behavior_instance" and "--hue-scene" in sys.argv:
                    bridge.requests.append(("GET", self.path, None))
                    group = {"rid": bridge.area["id"], "rtype": "entertainment_configuration"}
                    return self._send(200, {"errors": [], "data": [{
                        "type": "behavior_instance", "enabled": True, "status": "running",
                        "script_id": "7719b841-6b3d-448d-a0e7-601ae9edb6a2",
                        "configuration": {"where": [{"group": group}], "end_state": "scene"},
                    }]})
                if self.path == "/clip/v2/resource/light":
                    bridge.requests.append(("GET", self.path, None))
                    return self._send(200, {"errors": [], "data": list(bridge.lights.values())})
                return super().do_GET()

        self._httpd.RequestHandlerClass = Handler
        return port

    def start_stream_endpoint(self, openssl):
        self.stream_port = free_port(socket.SOCK_DGRAM)
        self._stream_file = open(self._stream_out, "wb")
        self.alert_path = Path(self.tmpdir) / "alerts.log"
        # OpenSSL, rather than this test, decrypts and identifies close_notify.
        with self.alert_path.open("wb") as alerts:
            self._openssl = subprocess.Popen(
                [openssl, "s_server", "-dtls1_2", "-listen", "-accept", str(self.stream_port),
                 "-nocert", "-psk_identity", USERNAME, "-psk", CLIENTKEY,
                 "-cipher", "PSK-AES128-GCM-SHA256", "-quiet", "-state"],
                stdin=subprocess.PIPE, stdout=self._stream_file, stderr=alerts)
        time.sleep(0.6)
        return self.stream_port

    def received_close_notify(self):
        return "alert read:warning:close notify" in self.alert_path.read_text(errors="replace")


def main():
    openssl = openssl_binary()
    if not openssl:
        raise SystemExit("The mock bridge needs OpenSSL with DTLS-PSK support.")
    with ObservedMockBridge(require_link_button=True) as mock:
        mock.start_https()
        mock.start_stream_endpoint(openssl)
        certificate = x509.load_pem_x509_certificate(Path(mock.cert_path).read_bytes()).public_bytes(Encoding.DER)
        emit(dict(bridge=dict(ip="127.0.0.1", id=BRIDGE_ID, username=USERNAME, clientkey=CLIENTKEY,
                              cert_sha256=reference.certificate_fingerprint(certificate),
                              https_port=mock.https_port, stream_port=mock.stream_port),
                  area=dict(id=mock.area["id"], name="Mock area")))
        for line in sys.stdin:
            command = json.loads(line)["command"]
            if command == "quit":
                break
            if command == "state":
                expected = []
                client = reference.Bridge("127.0.0.1")
                client._clip_v2 = lambda method, path, body=None: expected.append([path.rsplit("/", 1)[-1], body])
                client.restore_light_states([reference._light_state(light) for light in mock.lights.values()])
                emit(dict(started=mock.stream_started, stopped=mock.stream_stopped,
                          requests=mock.requests, transitions=mock.transition_zero_lights,
                          light_writes=mock.light_writes, expected_restore=expected,
                          stream_hex=mock.stream_bytes().hex(), close_notify=mock.received_close_notify()))
            else:
                raise ValueError("Unknown test command")


if __name__ == "__main__":
    main()

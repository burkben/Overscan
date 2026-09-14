"""A minimal DTLS 1.2 client speaking exactly one cipher suite.

Why this exists
---------------
The Hue bridge's Entertainment endpoint (UDP 2100) is DTLS 1.2 with a
pre-shared key and offers a single cipher suite:

    TLS_PSK_WITH_AES_128_GCM_SHA256   (0x00A8)

No Python runtime ships DTLS: `ssl` is TLS-only, and every binding that does
support it (python-mbedtls, PyDTLS) is a compiled dependency this project would
have to build on both the Mac and a Linux host.  Against that, the handshake we
actually need is tiny.  With PSK there is no certificate chain, no signature to
verify, and no key agreement arithmetic -- the premaster secret is a fixed
function of the PSK.  What remains is bookkeeping: record framing, a transcript
hash, the TLS PRF, and AES-GCM, all of which the standard library plus
`cryptography` already provide.

So this module implements the client half of that one suite and nothing else.
It is deliberately narrow; it is not a general DTLS stack and must not be used
as one.

Shape of the handshake (RFC 6347 over RFC 5246, PSK per RFC 4279):

    -> ClientHello (no cookie)
    <- HelloVerifyRequest (cookie)
    -> ClientHello (cookie)
    <- ServerHello [, ServerKeyExchange (PSK identity hint)] , ServerHelloDone
    -> ClientKeyExchange (psk_identity), ChangeCipherSpec, Finished
    <- ChangeCipherSpec, Finished

Two DTLS-specific details that are easy to get wrong and are handled here:

  * The initial ClientHello and the HelloVerifyRequest are excluded from the
    handshake transcript (RFC 6347 4.2.1).  The transcript starts again at the
    second ClientHello.
  * The transcript hashes the *DTLS* handshake headers (12 bytes, including
    message_seq and the fragment fields), not the 4-byte TLS ones, and always
    as if the message were unfragmented.

Validated against `openssl s_server -dtls1_2 -listen -psk ...` (OpenSSL 3.6.3),
which exercises the cookie exchange, and against the mock bridge in
tests/mock_bridge.py.
"""

from __future__ import annotations

import hashlib
import hmac
import logging
import os
import socket
import struct
import time
from typing import Dict, List, Optional, Tuple

from cryptography.hazmat.primitives.ciphers.aead import AESGCM

log = logging.getLogger(__name__)

# ---------------------------------------------------------------------------
# Protocol constants
# ---------------------------------------------------------------------------

DTLS_1_2 = b"\xfe\xfd"
DTLS_1_0 = b"\xfe\xff"

CT_CHANGE_CIPHER_SPEC = 20
CT_ALERT = 21
CT_HANDSHAKE = 22
CT_APPLICATION_DATA = 23

HS_CLIENT_HELLO = 1
HS_SERVER_HELLO = 2
HS_HELLO_VERIFY_REQUEST = 3
HS_CERTIFICATE = 11
HS_SERVER_KEY_EXCHANGE = 12
HS_CERTIFICATE_REQUEST = 13
HS_SERVER_HELLO_DONE = 14
HS_CERTIFICATE_VERIFY = 15
HS_CLIENT_KEY_EXCHANGE = 16
HS_FINISHED = 20

# RFC 5487. Worth stating the number explicitly: the neighbouring code points are
# 0x00A9 = PSK_WITH_AES_256_GCM_SHA384 and 0x00AB = DHE_PSK_WITH_AES_256_GCM_SHA384,
# and offering one of those instead fails as "no shared cipher", which names
# nothing useful.
TLS_PSK_WITH_AES_128_GCM_SHA256 = 0x00A8

ALERT_LEVEL_WARNING = 1
ALERT_LEVEL_FATAL = 2
ALERT_CLOSE_NOTIFY = 0

RECORD_HEADER = 13
HANDSHAKE_HEADER = 12
GCM_EXPLICIT_NONCE = 8
GCM_TAG = 16

# Retransmission, per RFC 6347 4.2.4.1: start at 1s and double, capped.
INITIAL_TIMEOUT = 1.0
MAX_TIMEOUT = 8.0
MAX_FLIGHT_ATTEMPTS = 6


class DtlsError(Exception):
    """Any failure of the handshake or record layer."""


class DtlsAlert(DtlsError):
    def __init__(self, level: int, description: int):
        self.level = level
        self.description = description
        super().__init__("DTLS alert level=%d description=%d" % (level, description))


# ---------------------------------------------------------------------------
# TLS 1.2 PRF (RFC 5246 5), always SHA-256 for this suite
# ---------------------------------------------------------------------------


def p_hash(secret: bytes, seed: bytes, length: int) -> bytes:
    out = bytearray()
    a = seed
    while len(out) < length:
        a = hmac.new(secret, a, hashlib.sha256).digest()
        out += hmac.new(secret, a + seed, hashlib.sha256).digest()
    return bytes(out[:length])


def prf(secret: bytes, label: bytes, seed: bytes, length: int) -> bytes:
    return p_hash(secret, label + seed, length)


def psk_premaster_secret(psk: bytes) -> bytes:
    """RFC 4279 2: (0-filled block of len(psk)) || psk, each length-prefixed."""
    n = len(psk)
    return struct.pack("!H", n) + b"\x00" * n + struct.pack("!H", n) + psk


# ---------------------------------------------------------------------------
# Small binary helpers
# ---------------------------------------------------------------------------


def _u24(n: int) -> bytes:
    return struct.pack("!I", n)[1:]


def _r24(b: bytes, off: int) -> int:
    return struct.unpack("!I", b"\x00" + b[off : off + 3])[0]


def _u48(n: int) -> bytes:
    return struct.pack("!Q", n)[2:]


class _Reader:
    """Bounds-checked sequential reader; a short message raises rather than
    silently producing a truncated field."""

    def __init__(self, buf: bytes):
        self.buf = buf
        self.off = 0

    def take(self, n: int) -> bytes:
        if self.off + n > len(self.buf):
            raise DtlsError("truncated message: wanted %d bytes at offset %d of %d"
                            % (n, self.off, len(self.buf)))
        out = self.buf[self.off : self.off + n]
        self.off += n
        return out

    def u8(self) -> int:
        return self.take(1)[0]

    def u16(self) -> int:
        return struct.unpack("!H", self.take(2))[0]

    def vec8(self) -> bytes:
        return self.take(self.u8())

    def vec16(self) -> bytes:
        return self.take(self.u16())

    def remaining(self) -> int:
        return len(self.buf) - self.off


# ---------------------------------------------------------------------------
# Handshake message reassembly
# ---------------------------------------------------------------------------


class _Fragmenter:
    """Reassembles one handshake message from its DTLS fragments.

    Flights we receive are small enough that servers rarely fragment them, but a
    bridge behind a low-MTU link may, and a client that cannot reassemble would
    fail intermittently and confusingly.
    """

    def __init__(self, msg_type: int, length: int):
        self.msg_type = msg_type
        self.length = length
        self.body = bytearray(length)
        self.have = bytearray(length)  # per-byte coverage; messages here are tiny

    def add(self, offset: int, data: bytes) -> None:
        end = offset + len(data)
        if end > self.length:
            raise DtlsError("handshake fragment past end of message")
        self.body[offset:end] = data
        for i in range(offset, end):
            self.have[i] = 1

    def complete(self) -> bool:
        return all(self.have)


class HandshakeMessage:
    __slots__ = ("msg_type", "msg_seq", "body")

    def __init__(self, msg_type: int, msg_seq: int, body: bytes):
        self.msg_type = msg_type
        self.msg_seq = msg_seq
        self.body = body

    def transcript_bytes(self) -> bytes:
        """The message as the transcript hash sees it: DTLS header, unfragmented."""
        return (bytes([self.msg_type]) + _u24(len(self.body))
                + struct.pack("!H", self.msg_seq) + _u24(0) + _u24(len(self.body))
                + self.body)

    def __repr__(self) -> str:
        return "HandshakeMessage(type=%d seq=%d len=%d)" % (
            self.msg_type, self.msg_seq, len(self.body))


# ---------------------------------------------------------------------------
# The client
# ---------------------------------------------------------------------------


class DtlsPskClient:
    """A connected DTLS 1.2 client socket using TLS_PSK_WITH_AES_128_GCM_SHA256.

    Use :meth:`connect` to perform the handshake, then :meth:`send` to write
    application data.  The object is not thread-safe; the service uses it from a
    single sender thread.
    """

    def __init__(
        self,
        host: str,
        port: int,
        psk_identity: bytes,
        psk: bytes,
        timeout: float = 10.0,
        source_port: int = 0,
    ):
        self.host = host
        self.port = port
        self.psk_identity = psk_identity
        self.psk = psk
        self.handshake_timeout = timeout
        self.source_port = source_port

        self.sock: Optional[socket.socket] = None
        self._connected = False

        # Record layer state. Sequence numbers are per-epoch and restart at 0
        # when the epoch advances, so they are kept in a map rather than one
        # counter that would have to be reset at exactly the right moment.
        self._send_epoch = 0
        self._seq: Dict[int, int] = {0: 0}
        self._recv_epoch = 0
        self._client_key = b""
        self._server_key = b""
        self._client_iv = b""
        self._server_iv = b""
        self._client_aead: Optional[AESGCM] = None
        self._server_aead: Optional[AESGCM] = None
        self._encrypt = False
        self._decrypt = False

        # Handshake state.
        self._msg_seq = 0
        self._transcript: List[bytes] = []
        self._pending: Dict[int, _Fragmenter] = {}
        self._inbox: List[HandshakeMessage] = []
        self._seen_recv: set = set()
        self._flight: List[bytes] = []

    # -- connection lifecycle -------------------------------------------------

    def connect(self) -> None:
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        if self.source_port:
            self.sock.bind(("", self.source_port))
        self.sock.connect((self.host, self.port))
        deadline = time.monotonic() + self.handshake_timeout
        try:
            self._handshake(deadline)
        except Exception:
            self.close()
            raise
        self._connected = True

    def close(self) -> None:
        if self.sock is None:
            return
        try:
            if self._connected and self._encrypt:
                # Best effort: tell the bridge we are done so it frees the
                # stream promptly instead of waiting for its own timeout.
                self._send_record(CT_ALERT,
                                  bytes([ALERT_LEVEL_WARNING, ALERT_CLOSE_NOTIFY]))
        except OSError:
            pass
        try:
            self.sock.close()
        finally:
            self.sock = None
            self._connected = False

    def __enter__(self) -> "DtlsPskClient":
        self.connect()
        return self

    def __exit__(self, *exc) -> None:
        self.close()

    @property
    def connected(self) -> bool:
        return self._connected

    # -- application data -----------------------------------------------------

    def send(self, data: bytes) -> None:
        if not self._connected:
            raise DtlsError("not connected")
        self._send_record(CT_APPLICATION_DATA, data)

    def poll(self) -> List[bytes]:
        """Drain anything the peer sent.

        The bridge does not reply to HueStream packets, but it does send alerts,
        and an unread socket buffer hides a connection that has already died.
        Raises :class:`DtlsAlert` on a fatal alert or close_notify so the caller
        can reconnect instead of streaming into a closed session.
        """
        if not self._connected or self.sock is None:
            return []
        out: List[bytes] = []
        self.sock.settimeout(0)
        try:
            while True:
                try:
                    datagram = self.sock.recv(65535)
                except (BlockingIOError, socket.timeout):
                    break
                except ConnectionRefusedError:
                    # Linux reports an ICMP port-unreachable this way on a
                    # connected UDP socket: the peer is gone.
                    raise DtlsError("connection refused by peer")
                for ctype, payload in self._parse_datagram(datagram):
                    if ctype == CT_APPLICATION_DATA:
                        out.append(payload)
                    elif ctype == CT_ALERT:
                        self._handle_alert(payload)
        finally:
            if self.sock is not None:
                self.sock.settimeout(None)
        return out

    def _handle_alert(self, payload: bytes) -> None:
        if len(payload) < 2:
            return
        level, desc = payload[0], payload[1]
        if desc == ALERT_CLOSE_NOTIFY or level == ALERT_LEVEL_FATAL:
            self._connected = False
            raise DtlsAlert(level, desc)
        log.debug("ignoring warning alert %d", desc)

    # -- handshake ------------------------------------------------------------

    def _handshake(self, deadline: float) -> None:
        client_random = struct.pack("!I", int(time.time())) + os.urandom(28)
        cookie = b""

        # Flight 1: ClientHello without a cookie. Its only job is to draw out the
        # HelloVerifyRequest, and per RFC 6347 4.2.1 it is not hashed.
        self._begin_flight()
        hello = self._client_hello_body(client_random, cookie)
        self._send_handshake(HS_CLIENT_HELLO, hello, hash_it=False)

        hvr = self._await_message({HS_HELLO_VERIFY_REQUEST, HS_SERVER_HELLO}, deadline,
                                  retransmit=self._resend_last_flight)
        if hvr.msg_type == HS_HELLO_VERIFY_REQUEST:
            r = _Reader(hvr.body)
            r.take(2)  # server_version; DTLS 1.0 here is normal and not an error
            cookie = r.vec8()
            # The cookie exchange restarts the *transcript* but not the message
            # numbering: RFC 6347 4.2.2 numbers the second ClientHello 1, the
            # HelloVerifyRequest having been 0, and the server's ServerHello
            # continues from 1. Resetting message_seq here makes the server
            # silently ignore the retry -- it looks like a duplicate of a
            # message it has already handled.
            self._transcript = []
            self._inbox = []
            self._pending = {}
            self._seen_recv = set()
            self._begin_flight()
            hello = self._client_hello_body(client_random, cookie)
            self._send_handshake(HS_CLIENT_HELLO, hello, hash_it=True)
            server_hello = self._await_message({HS_SERVER_HELLO}, deadline,
                                               retransmit=self._resend_last_flight)
        else:
            # A server that skips the cookie exchange is legal. The first
            # ClientHello then *is* part of the transcript after all.
            self._transcript.insert(0, HandshakeMessage(
                HS_CLIENT_HELLO, 0, hello).transcript_bytes())
            server_hello = hvr

        server_random, cipher = self._parse_server_hello(server_hello.body)
        if cipher != TLS_PSK_WITH_AES_128_GCM_SHA256:
            raise DtlsError(
                "server chose cipher suite 0x%04X; this client only implements "
                "TLS_PSK_WITH_AES_128_GCM_SHA256 (0x00A8)" % cipher)

        # Rest of the server's flight. ServerKeyExchange is optional for PSK --
        # it carries only an identity hint, which we ignore because the identity
        # is already fixed by the bridge pairing.
        while True:
            msg = self._await_message(
                {HS_SERVER_KEY_EXCHANGE, HS_SERVER_HELLO_DONE, HS_CERTIFICATE,
                 HS_CERTIFICATE_REQUEST},
                deadline, retransmit=self._resend_last_flight)
            if msg.msg_type == HS_SERVER_HELLO_DONE:
                break
            if msg.msg_type == HS_CERTIFICATE_REQUEST:
                raise DtlsError("server asked for a client certificate; "
                                "this is a PSK-only client")

        # Flight 3: ClientKeyExchange, ChangeCipherSpec, Finished -- one flight,
        # so a retransmission must resend all three together.
        self._begin_flight()
        cke = struct.pack("!H", len(self.psk_identity)) + self.psk_identity
        self._send_handshake(HS_CLIENT_KEY_EXCHANGE, cke, hash_it=True)

        pms = psk_premaster_secret(self.psk)
        master = prf(pms, b"master secret", client_random + server_random, 48)
        self._derive_keys(master, client_random, server_random)

        verify = prf(master, b"client finished", self._transcript_hash(), 12)
        # Finished goes out encrypted under the new epoch, but is hashed into the
        # transcript that the server's own Finished will cover.
        finished_msg = HandshakeMessage(HS_FINISHED, self._msg_seq, verify)
        self._transcript.append(finished_msg.transcript_bytes())

        self._send_record(CT_CHANGE_CIPHER_SPEC, b"\x01")
        self._send_epoch = 1
        self._seq.setdefault(1, 0)
        self._encrypt = True
        self._send_handshake_raw(finished_msg)

        expected = prf(master, b"server finished", self._transcript_hash(), 12)

        # Flight 4: the server's ChangeCipherSpec then its Finished.
        server_finished = self._await_message({HS_FINISHED}, deadline,
                                              retransmit=self._resend_last_flight)
        if not hmac.compare_digest(server_finished.body, expected):
            raise DtlsError("server Finished did not verify; the pre-shared key "
                            "is probably wrong")

    def _resend_last_flight(self) -> None:
        log.debug("retransmitting flight of %d record(s)", len(self._flight))
        for epoch, ctype, payload in self._flight:
            self._emit(epoch, ctype, payload)

    def _client_hello_body(self, random: bytes, cookie: bytes) -> bytes:
        # No extensions. The bridge negotiates one suite and no extension
        # changes that; omitting them keeps the message inside one datagram and
        # removes a source of interop surprises.
        return (
            DTLS_1_2
            + random
            + b"\x00"                                   # empty session_id
            + bytes([len(cookie)]) + cookie
            + struct.pack("!HH", 2, TLS_PSK_WITH_AES_128_GCM_SHA256)
            + b"\x01\x00"                               # compression: null only
        )

    def _parse_server_hello(self, body: bytes) -> Tuple[bytes, int]:
        r = _Reader(body)
        r.take(2)          # server_version
        random = r.take(32)
        r.vec8()           # session_id
        cipher = r.u16()
        r.u8()             # compression_method
        return random, cipher

    def _derive_keys(self, master: bytes, client_random: bytes,
                     server_random: bytes) -> None:
        # AEAD suites have no MAC keys: 2 x 16-byte keys + 2 x 4-byte fixed IVs.
        kb = prf(master, b"key expansion", server_random + client_random, 40)
        self._client_key, self._server_key = kb[0:16], kb[16:32]
        self._client_iv, self._server_iv = kb[32:36], kb[36:40]
        self._client_aead = AESGCM(self._client_key)
        self._server_aead = AESGCM(self._server_key)

    def _transcript_hash(self) -> bytes:
        return hashlib.sha256(b"".join(self._transcript)).digest()

    # -- handshake I/O --------------------------------------------------------

    def _begin_flight(self) -> None:
        """Start recording a new flight.

        DTLS has no retransmission of its own: on timeout the client resends its
        whole last flight (RFC 6347 4.2.4).  Resending only the last *record*
        would leave the server waiting for a ClientKeyExchange it never sees,
        which is a hang rather than an error, so flights are tracked explicitly.

        Records are kept as (epoch, type, plaintext) rather than as finished
        bytes, because a retransmission is not a byte-for-byte replay.  The
        record sequence number must be fresh each time (RFC 6347 4.2.1): a peer
        running DTLS anti-replay -- mbedTLS does by default, and the bridge is
        mbedTLS -- silently discards a record whose sequence number it has
        already seen, so replaying the original bytes would make every
        retransmission a no-op and turn a single lost datagram into a failed
        handshake.  Keeping the epoch alongside matters too: flight 3 spans the
        epoch change, and its ClientKeyExchange and ChangeCipherSpec must go out
        unprotected under epoch 0 even after the Finished has moved to epoch 1.
        """
        self._flight: List[Tuple[int, int, bytes]] = []

    def _send_handshake(self, msg_type: int, body: bytes, hash_it: bool) -> None:
        msg = HandshakeMessage(msg_type, self._msg_seq, body)
        if hash_it:
            self._transcript.append(msg.transcript_bytes())
        self._send_handshake_raw(msg)

    def _send_handshake_raw(self, msg: HandshakeMessage) -> None:
        self._send_record(CT_HANDSHAKE, msg.transcript_bytes())
        self._msg_seq += 1

    def _send_record(self, ctype: int, payload: bytes) -> None:
        if ctype != CT_APPLICATION_DATA:
            self._flight.append((self._send_epoch, ctype, payload))
        self._emit(self._send_epoch, ctype, payload)

    def _emit(self, epoch: int, ctype: int, payload: bytes) -> None:
        seq = self._seq.get(epoch, 0)
        self._seq[epoch] = seq + 1
        # Epoch 0 is never protected: the ChangeCipherSpec is the last record of
        # the old epoch, so it goes out in the clear even though the keys exist.
        fragment = self._protect(ctype, payload, epoch, seq) if epoch else payload
        record = (bytes([ctype]) + DTLS_1_2
                  + struct.pack("!H", epoch) + _u48(seq)
                  + struct.pack("!H", len(fragment)) + fragment)
        self._raw_send(record)

    def _raw_send(self, record: bytes) -> None:
        assert self.sock is not None
        self.sock.send(record)

    def _protect(self, ctype: int, plaintext: bytes, epoch: int, seq: int) -> bytes:
        assert self._client_aead is not None
        explicit = struct.pack("!H", epoch) + _u48(seq)
        nonce = self._client_iv + explicit
        aad = explicit + bytes([ctype]) + DTLS_1_2 + struct.pack("!H", len(plaintext))
        return explicit + self._client_aead.encrypt(nonce, plaintext, aad)

    def _unprotect(self, ctype: int, fragment: bytes, epoch: int, seq: int) -> bytes:
        assert self._server_aead is not None
        if len(fragment) < GCM_EXPLICIT_NONCE + GCM_TAG:
            raise DtlsError("AEAD record too short")
        explicit, ct = fragment[:GCM_EXPLICIT_NONCE], fragment[GCM_EXPLICIT_NONCE:]
        nonce = self._server_iv + explicit
        plaintext_len = len(ct) - GCM_TAG
        aad = (struct.pack("!H", epoch) + _u48(seq) + bytes([ctype]) + DTLS_1_2
               + struct.pack("!H", plaintext_len))
        return self._server_aead.decrypt(nonce, ct, aad)

    def _parse_datagram(self, datagram: bytes) -> List[Tuple[int, bytes]]:
        """Split one datagram into (content_type, plaintext) records.

        DTLS permits several records per datagram, and servers routinely pack a
        whole flight into one, so this must loop rather than read a single
        record.
        """
        out: List[Tuple[int, bytes]] = []
        off = 0
        while off + RECORD_HEADER <= len(datagram):
            ctype = datagram[off]
            epoch = struct.unpack("!H", datagram[off + 3 : off + 5])[0]
            seq = struct.unpack("!Q", b"\x00\x00" + datagram[off + 5 : off + 11])[0]
            length = struct.unpack("!H", datagram[off + 11 : off + 13])[0]
            body = datagram[off + RECORD_HEADER : off + RECORD_HEADER + length]
            off += RECORD_HEADER + length
            if len(body) != length:
                raise DtlsError("truncated DTLS record")

            if ctype == CT_CHANGE_CIPHER_SPEC:
                # The server's CCS: everything after it in epoch 1 is encrypted.
                self._decrypt = True
                self._recv_epoch = 1
                continue

            if self._decrypt and epoch >= 1:
                try:
                    body = self._unprotect(ctype, body, epoch, seq)
                except Exception as exc:
                    # A replayed or reordered record is normal on UDP and must
                    # not tear down the session.
                    log.debug("dropping undecryptable record: %s", exc)
                    continue
            out.append((ctype, body))
        return out

    def _await_message(self, wanted: set, deadline: float, retransmit) -> HandshakeMessage:
        """Return the next handshake message, retransmitting our flight on
        timeout the way RFC 6347 4.2.4 requires."""
        attempt = 0
        timeout = INITIAL_TIMEOUT
        assert self.sock is not None
        while True:
            msg = self._take_buffered(wanted)
            if msg is not None:
                return msg

            now = time.monotonic()
            if now >= deadline:
                raise DtlsError("DTLS handshake timed out waiting for %s"
                                % sorted(wanted))
            self.sock.settimeout(min(timeout, deadline - now))
            try:
                datagram = self.sock.recv(65535)
            except socket.timeout:
                attempt += 1
                if attempt >= MAX_FLIGHT_ATTEMPTS:
                    raise DtlsError("no response after %d retransmissions"
                                    % attempt)
                timeout = min(timeout * 2, MAX_TIMEOUT)
                retransmit()
                continue
            except ConnectionRefusedError:
                raise DtlsError("connection refused: nothing is listening on "
                                "%s:%d" % (self.host, self.port))

            for ctype, payload in self._parse_datagram(datagram):
                if ctype == CT_ALERT:
                    self._handle_alert(payload)
                elif ctype == CT_HANDSHAKE:
                    self._absorb_handshake(payload)

    def _absorb_handshake(self, payload: bytes) -> None:
        off = 0
        while off + HANDSHAKE_HEADER <= len(payload):
            msg_type = payload[off]
            length = _r24(payload, off + 1)
            msg_seq = struct.unpack("!H", payload[off + 4 : off + 6])[0]
            frag_off = _r24(payload, off + 6)
            frag_len = _r24(payload, off + 9)
            data = payload[off + HANDSHAKE_HEADER : off + HANDSHAKE_HEADER + frag_len]
            off += HANDSHAKE_HEADER + frag_len
            if len(data) != frag_len:
                raise DtlsError("truncated handshake fragment")

            frag = self._pending.get(msg_seq)
            if frag is None or frag.length != length:
                frag = _Fragmenter(msg_type, length)
                self._pending[msg_seq] = frag
            frag.add(frag_off, data)
            if frag.complete():
                del self._pending[msg_seq]
                # The server retransmits its whole flight on our silence, so the
                # same message can arrive twice. Hashing it twice would corrupt
                # the transcript and fail Finished with a misleading "wrong PSK".
                if msg_seq in self._seen_recv:
                    continue
                self._seen_recv.add(msg_seq)
                self._inbox.append(
                    HandshakeMessage(msg_type, msg_seq, bytes(frag.body)))

    def _take_buffered(self, wanted: set) -> Optional[HandshakeMessage]:
        for i, msg in enumerate(self._inbox):
            if msg.msg_type in wanted:
                del self._inbox[i]
                # HelloVerifyRequest is never hashed (RFC 6347 4.2.1); nor is
                # the server Finished, whose verify_data covers the transcript
                # up to but not including itself.
                if msg.msg_type not in (HS_HELLO_VERIFY_REQUEST, HS_FINISHED):
                    self._transcript.append(msg.transcript_bytes())
                return msg
        return None

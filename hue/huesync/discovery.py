"""Answering the TV's receiver-discovery broadcast.

The TV does not have our address configured.  On startup it broadcasts

    AMBILIGHT_DISCOVER

to UDP 9003 and collects every reply of the form

    AMBILIGHT_DISCOVER:<ip>

then streams edge frames to each address it heard from (`ServiceApp.cs`,
`DiscoverServers`).  `tools/server.py` answers this, which is the only reason
the TV currently knows where to send anything.

So a Hue service that does not answer is invisible: it binds 9001 and waits
forever while the TV, having had no reply, sends nowhere.  That is the whole
difference between "no manual steps after the service starts" and "works only
on the one machine where the visualiser happens to be running".

Two useful properties fall out of the protocol being a broadcast:

  * Several receivers can answer, and the TV sends to all of them.  The Hue
    service on one host and the visualiser on another therefore coexist with no
    configuration -- which is the sane way to run both, since UDP 9001 itself
    can only ever be owned by one process per host.
  * The reply carries the address the TV should use, so it must be *our* address
    on the interface facing the TV, not whichever one happens to sort first.
"""

from __future__ import annotations

import logging
import socket
import threading
from typing import Optional

log = logging.getLogger(__name__)

DEFAULT_PORT = 9003
MAGIC = "AMBILIGHT_DISCOVER"


def local_address_for(peer: str) -> str:
    """Our source address for reaching `peer`.

    A UDP connect performs no I/O; it just fixes the route, which is exactly the
    question being asked.  This beats the usual trick of connecting to a public
    resolver: it works with no internet at all, and on a host with several
    interfaces it picks the one that actually faces the TV rather than the one
    that happens to reach the world.
    """
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    try:
        sock.connect((peer, 9))          # discard port; nothing is sent
        return sock.getsockname()[0]
    except OSError:
        return "127.0.0.1"
    finally:
        sock.close()


class DiscoveryResponder:
    """Replies to the TV's discovery broadcast so it knows where to send."""

    def __init__(self, port: int = DEFAULT_PORT, bind: str = "0.0.0.0",
                 advertise: Optional[str] = None):
        self.port = port
        self.bind = bind
        self.advertise = advertise       # override, for odd NAT/routing setups
        self.replies = 0

        self._sock: Optional[socket.socket] = None
        self._thread: Optional[threading.Thread] = None
        self._stop = threading.Event()

    def start(self) -> bool:
        """Returns False if the port is taken, rather than raising.

        A busy 9003 means another receiver on this host is already answering --
        `tools/server.py`, most likely.  That is a degraded state, not a fatal
        one: if the TV is already sending here for that reason, we still get the
        frames.  Refusing to start the whole service over it would be worse than
        saying so and carrying on.
        """
        sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        # On Linux, SO_REUSEADDR alone will not let two sockets share a UDP
        # port; SO_REUSEPORT will, and broadcast datagrams are then delivered to
        # every bound socket. That is what lets the visualiser and this service
        # both answer on one host.
        reuse_port = getattr(socket, "SO_REUSEPORT", None)
        if reuse_port is not None:
            try:
                sock.setsockopt(socket.SOL_SOCKET, reuse_port, 1)
            except OSError:
                pass
        try:
            sock.bind((self.bind, self.port))
        except OSError as exc:
            sock.close()
            log.warning("not answering TV discovery: udp/%d is in use (%s). "
                        "Another receiver on this host is answering instead; "
                        "the TV will send there.", self.port, exc)
            return False

        sock.settimeout(0.5)
        self._sock = sock
        self._stop.clear()
        self._thread = threading.Thread(target=self._run, name="tv-discovery",
                                        daemon=True)
        self._thread.start()
        log.info("answering TV discovery on udp/%d", self.port)
        return True

    def stop(self) -> None:
        self._stop.set()
        if self._thread is not None:
            self._thread.join(timeout=2.0)
            self._thread = None
        if self._sock is not None:
            self._sock.close()
            self._sock = None

    def _run(self) -> None:
        assert self._sock is not None
        expected = MAGIC.encode("utf-8")
        while not self._stop.is_set():
            try:
                data, addr = self._sock.recvfrom(1024)
            except socket.timeout:
                continue
            except OSError:
                if self._stop.is_set():
                    return
                continue
            if data.strip() != expected:
                continue
            advertise = self.advertise or local_address_for(addr[0])
            reply = ("%s:%s" % (MAGIC, advertise)).encode("utf-8")
            try:
                self._sock.sendto(reply, addr)
                self.replies += 1
                log.info("TV at %s asked for receivers; answered %s",
                         addr[0], advertise)
            except OSError as exc:
                log.warning("could not answer discovery from %s: %s", addr[0], exc)

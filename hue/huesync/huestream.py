"""HueStream v2 message encoding.

One message carries a colour for every channel of one entertainment
configuration.  The bridge applies whatever it last received at its own 25 Hz
Zigbee cadence; there is no acknowledgement and no per-message transition time.

Layout (HueStream API v2.0), big-endian throughout:

    off  len  field
      0    9  b"HueStream"
      9    1  protocol version major = 2
     10    1  protocol version minor = 0
     11    1  sequence id -- the bridge ignores it; useful in packet captures
     12    2  reserved
     14    1  colour space: 0 = RGB, 1 = xy + brightness
     15    1  reserved
     16   36  entertainment configuration id, ASCII UUID
     52  7*n  per channel: uint8 channel_id, uint16 R, uint16 G, uint16 B

Two consequences of the 16-bit channel values are worth stating, because they
decide how the rest of the pipeline should hand colours over:

  * The wire resolution is far finer than the 8-bit RGB arriving from the TV.
    Scaling 8-bit to 16-bit with `v * 257` (not `v << 8`) maps 255 to 0xFFFF
    exactly, so full white stays full white.
  * The extra headroom is real at the bottom of the range, where Zigbee
    dimming is most visible, so any blending is done in floating point and
    quantised once, here.
"""

from __future__ import annotations

import struct
from typing import Iterable, List, Sequence, Tuple

HEADER_MAGIC = b"HueStream"
PROTOCOL_VERSION = (2, 0)

COLOR_SPACE_RGB = 0x00
COLOR_SPACE_XY_BRIGHTNESS = 0x01

HEADER_SIZE = 52
CHANNEL_RECORD_SIZE = 7

MAX_CHANNELS = 20  # bridge limit for an entertainment configuration


class HueStreamError(ValueError):
    pass


def _u16(v: float) -> int:
    """Quantise a 0..1 float to the 16-bit wire range, clamped."""
    if v <= 0.0:
        return 0
    if v >= 1.0:
        return 0xFFFF
    # Round rather than truncate: truncation loses the top code and biases
    # every channel slightly dark.
    return int(v * 65535.0 + 0.5)


class HueStreamEncoder:
    """Builds HueStream v2 messages for one entertainment configuration.

    The buffer is allocated once and rewritten in place. At 25 Hz for hours on
    end that matters less for speed than for not handing the garbage collector
    a steady drip of short-lived byte strings.
    """

    def __init__(self, configuration_id: str, channel_ids: Sequence[int]):
        cfg = configuration_id.encode("ascii")
        if len(cfg) != 36:
            raise HueStreamError(
                "entertainment configuration id must be a 36-character UUID, "
                "got %r (%d chars)" % (configuration_id, len(cfg)))
        if not channel_ids:
            raise HueStreamError("entertainment configuration has no channels")
        if len(channel_ids) > MAX_CHANNELS:
            raise HueStreamError("%d channels exceeds the bridge limit of %d"
                                 % (len(channel_ids), MAX_CHANNELS))

        self.configuration_id = configuration_id
        self.channel_ids: List[int] = list(channel_ids)
        self._sequence = 0

        self._buf = bytearray(HEADER_SIZE + CHANNEL_RECORD_SIZE * len(self.channel_ids))
        self._buf[0:9] = HEADER_MAGIC
        self._buf[9] = PROTOCOL_VERSION[0]
        self._buf[10] = PROTOCOL_VERSION[1]
        self._buf[11] = 0                      # sequence id, rewritten per message
        self._buf[12:14] = b"\x00\x00"         # reserved
        self._buf[14] = COLOR_SPACE_RGB
        self._buf[15] = 0x00                   # reserved
        self._buf[16:52] = cfg
        for i, cid in enumerate(self.channel_ids):
            off = HEADER_SIZE + i * CHANNEL_RECORD_SIZE
            self._buf[off] = cid & 0xFF

    def __len__(self) -> int:
        return len(self._buf)

    def encode(self, colors: Sequence[Tuple[float, float, float]]) -> bytes:
        """Encode one frame. `colors` is one linear-agnostic RGB triple per
        channel, in the same order as `channel_ids`, each component 0..1."""
        if len(colors) != len(self.channel_ids):
            raise HueStreamError("expected %d colours, got %d"
                                 % (len(self.channel_ids), len(colors)))
        buf = self._buf
        buf[11] = self._sequence & 0xFF
        self._sequence += 1
        off = HEADER_SIZE
        for r, g, b in colors:
            struct.pack_into("!HHH", buf, off + 1, _u16(r), _u16(g), _u16(b))
            off += CHANNEL_RECORD_SIZE
        return bytes(buf)

    def encode_black(self) -> bytes:
        return self.encode([(0.0, 0.0, 0.0)] * len(self.channel_ids))


def decode(message: bytes) -> Tuple[str, List[Tuple[int, int, int, int]]]:
    """Parse a HueStream v2 message. Used by the tests and by `huesync sniff`;
    the bridge never sends these to us."""
    if len(message) < HEADER_SIZE or message[0:9] != HEADER_MAGIC:
        raise HueStreamError("not a HueStream message")
    if message[9] != 2:
        raise HueStreamError("unsupported HueStream version %d.%d"
                             % (message[9], message[10]))
    if message[14] != COLOR_SPACE_RGB:
        raise HueStreamError("only the RGB colour space is decoded here")
    cfg = message[16:52].decode("ascii")
    body = message[HEADER_SIZE:]
    if len(body) % CHANNEL_RECORD_SIZE:
        raise HueStreamError("trailing bytes: body is not a whole number of "
                             "channel records")
    out = []
    for off in range(0, len(body), CHANNEL_RECORD_SIZE):
        cid = body[off]
        r, g, b = struct.unpack_from("!HHH", body, off + 1)
        out.append((cid, r, g, b))
    return cfg, out

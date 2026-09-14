"""Mapping the TV's 16x9 edge zones onto an entertainment area's light positions.

Coordinate system
-----------------
Entertainment channel positions are 3D, in the room, normalised to [-1, 1]:

    x   -1 = left          +1 = right
    y   -1 = back of room  +1 = front, the TV end
    z   -1 = bottom        +1 = top

This is not guesswork.  Signify's own Entertainment SDK, decompiled in
`upstream-ambilight/decompile/EDK.cs`, defines its reference areas by two
corners named `LeftFrontTop = (-1, 1, 1)` and `RightBackBottom = (1, -1, -1)`,
which pins all three axes and their signs.

What that same file also shows is a design decision worth copying.  Its
`Standard12` layout subdivides the *front* of the room (y > 0.1) into left,
centre and right by top, centre and bottom -- nine areas that track regions of
the screen.  The *back* of the room (y <= 0.1) it subdivides only into left,
centre and right.  Height is deliberately ignored back there, and rightly so: a
lamp behind the sofa has no meaningful relationship to the top or the bottom of
the picture, so tying it to one is just a way of picking up noise.

The mapping below generalises that rule to arbitrary zone counts, and makes the
front/back distinction continuous rather than a hard cut, so a light near the
threshold does not change behaviour discontinuously if the user nudges it in the
Hue app.

Method
------
Each of the (h + v) * 2 edge zones is given its position on the perimeter of the
screen rectangle in the (x, z) plane.  Each channel then draws its colour from a
Gaussian-weighted average of the zones, using two distance measures blended by
how far forward the light sits:

  * front lights weight by full 2D distance in (x, z) -- they track a region;
  * back lights weight by horizontal distance only -- they track a column.

A weighted average rather than nearest-zone matters because entertainment areas
have far fewer channels than we have zones (at most 20, against 50 here).
Nearest-zone would throw away 60% of the picture and make each light jitter with
whatever happened to fall in one narrow strip.
"""

from __future__ import annotations

import math
from typing import Dict, Iterable, List, Optional, Sequence, Tuple

# Hue's own front/back split from EDK.cs Standard12.
BACK_THRESHOLD = 0.1

# Kernel width in screen units (the screen spans -1..1 on each axis). 0.45 is
# about a quarter of the screen width: wide enough that a handful of channels
# still cover the whole picture, narrow enough that a 7-segment gradient strip
# resolves distinct colours across its length.
DEFAULT_SIGMA = 0.45

# Weights below this fraction of a channel's peak contribute nothing visible and
# are dropped so the per-frame loop stays short.
WEIGHT_PRUNE = 1e-3


def _clamp(v: float, lo: float = -1.0, hi: float = 1.0) -> float:
    return lo if v < lo else (hi if v > hi else v)


def zone_positions(h_count: int, v_count: int) -> List[Tuple[float, float]]:
    """Screen-space (x, z) centre of each edge zone, in the wire order the TV
    sends: top left-to-right, right top-to-bottom, bottom right-to-left, left
    bottom-to-top."""
    if h_count < 0 or v_count < 0 or (h_count + v_count) == 0:
        raise ValueError("need at least one zone")
    pos: List[Tuple[float, float]] = []
    for i in range(h_count):                      # top, left to right
        pos.append((-1.0 + (2.0 * i + 1.0) / h_count, 1.0))
    for i in range(v_count):                      # right, top to bottom
        pos.append((1.0, 1.0 - (2.0 * i + 1.0) / v_count))
    for i in range(h_count):                      # bottom, right to left
        pos.append((1.0 - (2.0 * i + 1.0) / h_count, -1.0))
    for i in range(v_count):                      # left, bottom to top
        pos.append((-1.0, -1.0 + (2.0 * i + 1.0) / v_count))
    return pos


class Channel:
    """One entertainment channel and where its light sits in the room."""

    __slots__ = ("channel_id", "x", "y", "z", "name")

    def __init__(self, channel_id: int, x: float, y: float, z: float,
                 name: str = ""):
        self.channel_id = channel_id
        self.x = _clamp(x)
        self.y = _clamp(y)
        self.z = _clamp(z)
        self.name = name

    @property
    def frontness(self) -> float:
        """0 at or behind Hue's back-of-room threshold, 1 at the TV plane."""
        span = 1.0 - BACK_THRESHOLD
        return _clamp((self.y - BACK_THRESHOLD) / span, 0.0, 1.0)

    def __repr__(self) -> str:
        return "Channel(%d, (%.2f, %.2f, %.2f)%s)" % (
            self.channel_id, self.x, self.y, self.z,
            ", %r" % self.name if self.name else "")


# ---------------------------------------------------------------------------
# sRGB transfer function
# ---------------------------------------------------------------------------
# Blending several zones into one light is an average, and an average of
# gamma-encoded values is not the average of the light they represent -- it
# comes out systematically dark, and mixing a bright zone with a dark one
# produces mud rather than the bright-ish colour a viewer expects. So the blend
# is done in linear light. The result is re-encoded to sRGB before it goes on
# the wire, which makes this stage colour-transparent: a channel that draws from
# a single zone transmits exactly the bytes the TV sent, and only genuine blends
# are touched. Deciding what those bytes should be in the first place is the
# capture side's job (WP2), not this module's.

_SRGB_TO_LINEAR = [0.0] * 256
for _i in range(256):
    _c = _i / 255.0
    _SRGB_TO_LINEAR[_i] = _c / 12.92 if _c <= 0.04045 else ((_c + 0.055) / 1.055) ** 2.4


def srgb_to_linear(v: int) -> float:
    return _SRGB_TO_LINEAR[v]


def _srgb_f_to_linear(c: float) -> float:
    if c <= 0.0:
        return 0.0
    if c >= 1.0:
        return 1.0
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


def linear_to_srgb(v: float) -> float:
    if v <= 0.0:
        return 0.0
    if v >= 1.0:
        return 1.0
    return v * 12.92 if v <= 0.0031308 else 1.055 * (v ** (1.0 / 2.4)) - 0.055


FIT_ABSOLUTE = "absolute"
FIT_STRETCH = "stretch"

# Below this spread an axis is treated as having no meaningful extent, and
# stretching it would turn placement noise into full-scale movement. Ceiling
# downlights are all at one height, so this is the normal case for z.
MIN_STRETCH_SPAN = 0.25


def stretch_to_screen(channels: Sequence[Channel]) -> List[Channel]:
    """Rescale the lights' own bounding box to span the screen.

    The default mapping assumes the lights are arranged around the TV, so a
    light's absolute position says which part of the picture it should show.
    Real rooms often disagree.  Four ceiling downlights in a perfect square,
    with the TV not centred under them, produce an array that covers 65% of the
    screen width and sits well to one side -- so under the absolute mapping
    three lights crowd the left half and nothing at all responds to the right
    third of the picture.

    Stretching maps the leftmost light to the left edge and the rightmost to the
    right edge, spreading the rest proportionally.  It is less physically
    faithful: a light that is left of centre may show right-of-centre content.
    That trade is worth making when the alternative is losing a third of the
    picture entirely, which is why this is a choice and not the default.

    Only axes with real extent are touched. Lights sharing a ceiling have no
    vertical spread, and stretching that would amplify placement noise into
    full-scale movement.
    """
    if len(channels) < 2:
        return list(channels)

    def rescale(values: List[float]) -> Optional[Tuple[float, float]]:
        lo, hi = min(values), max(values)
        span = hi - lo
        if span < MIN_STRETCH_SPAN:
            return None
        return lo, span

    xs = rescale([c.x for c in channels])
    zs = rescale([c.z for c in channels])
    out: List[Channel] = []
    for c in channels:
        x = -1.0 + 2.0 * (c.x - xs[0]) / xs[1] if xs else c.x
        z = -1.0 + 2.0 * (c.z - zs[0]) / zs[1] if zs else c.z
        out.append(Channel(c.channel_id, x, c.y, z, c.name))
    return out


class ZoneMap:
    """A precomputed zone-to-channel weight matrix.

    Built once when the entertainment area is selected, then applied to every
    frame.  Weights are stored sparsely per channel so the hot loop touches only
    the zones that actually contribute.
    """

    def __init__(self, channels: Sequence[Channel], h_count: int, v_count: int,
                 sigma: float = DEFAULT_SIGMA, blend_in_linear: bool = True,
                 fit: str = FIT_ABSOLUTE):
        if not channels:
            raise ValueError("entertainment area has no channels to map onto")
        if sigma <= 0:
            raise ValueError("sigma must be positive")
        if fit not in (FIT_ABSOLUTE, FIT_STRETCH):
            raise ValueError("fit must be %r or %r, not %r"
                             % (FIT_ABSOLUTE, FIT_STRETCH, fit))
        self.fit = fit
        self.placed = list(channels)          # as the bridge reports them
        if fit == FIT_STRETCH:
            channels = stretch_to_screen(channels)
        self.channels = list(channels)
        self.h_count = h_count
        self.v_count = v_count
        self.sigma = sigma
        self.blend_in_linear = blend_in_linear
        self.zone_count = (h_count + v_count) * 2
        self.zones = zone_positions(h_count, v_count)
        self.weights: List[List[Tuple[int, float]]] = [
            self._weights_for(c) for c in self.channels
        ]

    @property
    def channel_ids(self) -> List[int]:
        return [c.channel_id for c in self.channels]

    def _weights_for(self, channel: Channel) -> List[Tuple[int, float]]:
        two_sigma_sq = 2.0 * self.sigma * self.sigma
        front = channel.frontness
        raw: List[float] = []
        for zx, zz in self.zones:
            dx = channel.x - zx
            dz = channel.z - zz
            # Region-tracking for front lights, column-tracking for back ones,
            # blended by how far forward the light sits.
            d_sq = front * (dx * dx + dz * dz) + (1.0 - front) * (dx * dx)
            raw.append(math.exp(-d_sq / two_sigma_sq))

        peak = max(raw)
        if peak <= 0.0:
            # Unreachable with a Gaussian, but a silently all-zero channel would
            # be an invisible bug, so make the fallback explicit.
            uniform = 1.0 / len(raw)
            return [(i, uniform) for i in range(len(raw))]

        kept = [(i, w) for i, w in enumerate(raw) if w >= peak * WEIGHT_PRUNE]
        total = sum(w for _, w in kept)
        return [(i, w / total) for i, w in kept]

    def apply(self, zones: Sequence[Tuple[int, int, int]], gain: float = 1.0
              ) -> List[Tuple[float, float, float]]:
        """Blend one frame's zones into one 0..1 RGB triple per channel.

        `gain` scales the result -- used for the master brightness and for the
        fade-out when the TV stops sending.  It is applied in linear light, so
        gain 0.5 halves the emitted light rather than halving a gamma-encoded
        number, which would look closer to a fifth.
        """
        if len(zones) != self.zone_count:
            raise ValueError("frame has %d zones, this map expects %d"
                             % (len(zones), self.zone_count))

        lut = _SRGB_TO_LINEAR
        if self.blend_in_linear:
            src = [(lut[r], lut[g], lut[b]) for r, g, b in zones]
        else:
            src = [(r / 255.0, g / 255.0, b / 255.0) for r, g, b in zones]

        out: List[Tuple[float, float, float]] = []
        for weights in self.weights:
            r = g = b = 0.0
            for idx, w in weights:
                zr, zg, zb = src[idx]
                r += zr * w
                g += zg * w
                b += zb * w
            if not self.blend_in_linear:
                # Get into linear light for the gain, then back, so that the two
                # blend modes at least agree about what "half brightness" means.
                r, g, b = _srgb_f_to_linear(r), _srgb_f_to_linear(g), _srgb_f_to_linear(b)
            if gain != 1.0:
                r *= gain
                g *= gain
                b *= gain
            out.append((linear_to_srgb(r), linear_to_srgb(g), linear_to_srgb(b)))
        return out

    # -- diagnostics ---------------------------------------------------------

    def zone_label(self, index: int) -> str:
        h, v = self.h_count, self.v_count
        if index < h:
            return "top[%d/%d]" % (index, h)
        index -= h
        if index < v:
            return "right[%d/%d]" % (index, v)
        index -= v
        if index < h:
            return "bottom[%d/%d]" % (index, h)
        index -= h
        return "left[%d/%d]" % (index, v)

    def describe(self, top_n: int = 4) -> str:
        """Human-readable summary of what each light will follow.

        Worth having: it is the only way to check the mapping is sane without a
        bridge, a TV and a dark room.
        """
        lines = ["%d channels, %dx%d zones, sigma=%.2f, fit=%s" % (
            len(self.channels), self.h_count, self.v_count, self.sigma,
            self.fit)]
        for placed, channel, weights in zip(self.placed, self.channels,
                                            self.weights):
            best = sorted(weights, key=lambda iw: -iw[1])[:top_n]
            share = ", ".join("%s %.0f%%" % (self.zone_label(i), w * 100)
                              for i, w in best)
            moved = ("" if (placed.x, placed.z) == (channel.x, channel.z)
                     else " [placed %+.2f,%+.2f]" % (placed.x, placed.z))
            lines.append(
                "  channel %-3d (%+.2f, %+.2f, %+.2f)%s front=%.2f%s -> %s"
                % (channel.channel_id, channel.x, channel.y, channel.z,
                   moved, channel.frontness,
                   "  %s" % channel.name if channel.name else "",
                   share))
        return "\n".join(lines)

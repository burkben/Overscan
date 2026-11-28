using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace TizenHueSync.Core
{
    /// <summary>
    /// Entertainment channel position: x left to right, y back to front,
    /// z bottom to top. Immutable because a ZoneMap precomputes its weights.
    /// </summary>
    public sealed class Channel
    {
        public const double BackThreshold = 0.1;

        public int ChannelId { get; }
        public double X { get; }
        public double Y { get; }
        public double Z { get; }
        public string Name { get; }
        /// <summary>
        /// The light this channel belongs to (its entertainment service), or
        /// empty when unknown. Several channels share one for a gradient strip.
        /// </summary>
        public string Light { get; }
        public double Frontness
        {
            get { return Clamp((Y - BackThreshold) / (1.0 - BackThreshold), 0.0, 1.0); }
        }

        public Channel(int channelId, double x, double y, double z, string name = "", string light = "")
        {
            ChannelId = channelId;
            X = Clamp(x); Y = Clamp(y); Z = Clamp(z);
            Name = name;
            Light = light ?? "";
        }

        private static double Clamp(double value, double lo = -1.0, double hi = 1.0)
        {
            return value < lo ? lo : (value > hi ? hi : value);
        }
    }

    public readonly struct ZonePosition
    {
        public double X { get; }
        public double Z { get; }
        public ZonePosition(double x, double z) { X = x; Z = z; }
    }

    public readonly struct ZoneWeight
    {
        public int Index { get; }
        public double Weight { get; }
        public ZoneWeight(int index, double weight) { Index = index; Weight = weight; }
    }

    /// <summary>
    /// Port of hue/huesync/mapping.py. Front lights follow a screen region;
    /// back lights follow a column, ignoring height. The sparse Gaussian
    /// weights are built once per area/geometry/settings change.
    /// </summary>
    public sealed class ZoneMap
    {
        public const double DefaultSigma = 0.45;
        public const double WeightPrune = 1e-3;
        public const double MinStretchSpan = 0.25;
        public const string FitAbsolute = "absolute";
        public const string FitStretch = "stretch";

        public int HCount { get; }
        public int VCount { get; }
        /// <summary>False when the frames leave the bottom edge out (see EdgeFrame.HasBottom); no light draws on it then.</summary>
        public bool HasBottom { get; }
        public int ZoneCount { get { return Zones.Count; } }
        public double Sigma { get; }
        public bool BlendInLinear { get; }
        public string Fit { get; }
        public IReadOnlyList<Channel> Placed { get; }
        public IReadOnlyList<Channel> Channels { get; }
        public IReadOnlyList<int> ChannelIds { get; }
        public IReadOnlyList<ZonePosition> Zones { get; }
        public IReadOnlyList<IReadOnlyList<ZoneWeight>> Weights { get; }

        public ZoneMap(IReadOnlyList<Channel> channels, int hCount, int vCount,
                       double sigma = DefaultSigma, bool blendInLinear = true,
                       string fit = FitAbsolute, bool hasBottom = true,
                       StripCalibration calibration = null, string areaId = null)
        {
            if (channels == null || channels.Count == 0)
                throw new ArgumentException("entertainment area has no channels to map onto");
            if (sigma <= 0.0)
                throw new ArgumentException("sigma must be positive");
            if (fit != FitAbsolute && fit != FitStretch)
                throw new ArgumentException("fit must be 'absolute' or 'stretch'");
            if (channels.Any(c => c == null))
                throw new ArgumentException("channel must not be null");

            HCount = hCount; VCount = vCount; Sigma = sigma; HasBottom = hasBottom;
            BlendInLinear = blendInLinear; Fit = fit;
            Placed = Array.AsReadOnly(channels.ToArray());
            Channels = Array.AsReadOnly(StripCalibration.Apply(fit == FitStretch
                ? StretchToScreen(Placed) : Placed.ToArray(), areaId, calibration));
            ChannelIds = Array.AsReadOnly(Channels.Select(c => c.ChannelId).ToArray());
            Zones = Array.AsReadOnly(ZonePositions(hCount, vCount));
            Weights = Array.AsReadOnly(Channels.Select(c =>
                (IReadOnlyList<ZoneWeight>)Array.AsReadOnly(WeightsFor(c))).ToArray());
        }

        /// <summary>Top L→R, right T→B, bottom R→L, left B→T.</summary>
        public static ZonePosition[] ZonePositions(int hCount, int vCount)
        {
            if (hCount < 0 || vCount < 0 || hCount + vCount == 0)
                throw new ArgumentException("need at least one zone");
            var positions = new ZonePosition[(hCount + vCount) * 2];
            int at = 0;
            for (int i = 0; i < hCount; i++)
                positions[at++] = new ZonePosition(-1.0 + (2.0 * i + 1.0) / hCount, 1.0);
            for (int i = 0; i < vCount; i++)
                positions[at++] = new ZonePosition(1.0, 1.0 - (2.0 * i + 1.0) / vCount);
            for (int i = 0; i < hCount; i++)
                positions[at++] = new ZonePosition(1.0 - (2.0 * i + 1.0) / hCount, -1.0);
            for (int i = 0; i < vCount; i++)
                positions[at++] = new ZonePosition(-1.0, -1.0 + (2.0 * i + 1.0) / vCount);
            return positions;
        }

        /// <summary>
        /// Whether any light sits along the bottom edge: its nearest zone, by the
        /// distance the weights use, is a bottom zone other than the two corner
        /// zones. Lights at the bottom corners are served by the lowest side zones,
        /// and back lights, which ignore height, by the top zones, so neither needs
        /// the bottom edge measured.
        /// </summary>
        public static bool NeedsBottom(IReadOnlyList<Channel> channels, int hCount, int vCount, string fit = FitAbsolute,
            StripCalibration calibration = null, string areaId = null)
        {
            if (channels == null || channels.Count == 0) return true;
            Channel[] placed = StripCalibration.Apply(fit == FitStretch ? StretchToScreen(channels) : channels.ToArray(), areaId, calibration);
            ZonePosition[] zones = ZonePositions(hCount, vCount);
            // Bottom runs right to left: its first and last zones are the corners.
            int firstCorner = hCount + vCount, lastCorner = firstCorner + hCount - 1;
            foreach (Channel channel in placed)
            {
                double front = channel.Frontness, best = double.MaxValue;
                int nearest = -1;
                for (int i = 0; i < zones.Length; i++)
                {
                    double dx = channel.X - zones[i].X, dz = channel.Z - zones[i].Z;
                    double distanceSq = front * (dx * dx + dz * dz) + (1.0 - front) * (dx * dx);
                    // Strictly nearer only: on a tie (a back light) the top zone wins.
                    if (distanceSq < best) { best = distanceSq; nearest = i; }
                }
                if (nearest > firstCorner && nearest < lastCorner) return true;
            }
            return false;
        }

        private bool IsBottom(int zone) { return zone >= HCount + VCount && zone < 2 * HCount + VCount; }

        /// <summary>
        /// Stretch the frame's x and z (see StretchFrame) to the screen when
        /// their span is at least 0.25, and every light with it. Depth is
        /// preserved, as are flat axes and single-light layouts.
        /// </summary>
        public static Channel[] StretchToScreen(IReadOnlyList<Channel> channels)
        {
            if (channels.Count < 2) return channels.ToArray();
            IReadOnlyList<Channel> frame = StretchFrame(channels);
            double xMin = frame.Min(c => c.X), xSpan = frame.Max(c => c.X) - xMin;
            double zMin = frame.Min(c => c.Z), zSpan = frame.Max(c => c.Z) - zMin;
            // Lights outside the frame land past the screen edge; Channel
            // clamps them onto it.
            return channels.Select(c => new Channel(c.ChannelId,
                xSpan >= MinStretchSpan ? -1.0 + 2.0 * (c.X - xMin) / xSpan : c.X,
                c.Y,
                zSpan >= MinStretchSpan ? -1.0 + 2.0 * (c.Z - zMin) / zSpan : c.Z,
                c.Name, c.Light)).ToArray();
        }

        /// <summary>
        /// The channels whose box is stretched onto the screen. A light with
        /// several channels that spans both width and height, such as a
        /// gradient strip around the TV, traces the screen itself, so its
        /// channels are the frame and every other light is placed relative to
        /// it. A single row or column of segments (a light tube under the TV, a
        /// gradient floor lamp) does not trace a screen, and neither do several
        /// of them together; when no light traces one, all lights are the
        /// frame, as in hue/huesync/mapping.py.
        /// </summary>
        public static IReadOnlyList<Channel> StretchFrame(IReadOnlyList<Channel> channels)
        {
            // Each light is judged on its own: gradient floor lamps either side
            // of the TV, or a strip and a light tube elsewhere, do not together
            // trace a screen.
            var screens = new HashSet<string>(channels
                .Where(c => c.Light.Length > 0)
                .GroupBy(c => c.Light)
                .Where(light => light.Count() > 1
                    && light.Max(c => c.X) - light.Min(c => c.X) >= MinStretchSpan
                    && light.Max(c => c.Z) - light.Min(c => c.Z) >= MinStretchSpan)
                .Select(light => light.Key));
            return screens.Count == 0 ? channels : channels.Where(c => screens.Contains(c.Light)).ToArray();
        }

        private ZoneWeight[] WeightsFor(Channel channel)
        {
            double twoSigmaSq = 2.0 * Sigma * Sigma;
            double front = channel.Frontness;
            var raw = new double[ZoneCount];
            double peak = 0.0;
            for (int i = 0; i < ZoneCount; i++)
            {
                if (!HasBottom && IsBottom(i)) continue;   // left out: never weighted
                double dx = channel.X - Zones[i].X, dz = channel.Z - Zones[i].Z;
                // Preserve Python's operation order, including the depth blend.
                double distanceSq = front * (dx * dx + dz * dz) + (1.0 - front) * (dx * dx);
                raw[i] = Math.Exp(-distanceSq / twoSigmaSq);
                peak = Math.Max(peak, raw[i]);
            }

            if (peak <= 0.0)
            {
                int[] usable = Enumerable.Range(0, ZoneCount).Where(i => HasBottom || !IsBottom(i)).ToArray();
                return usable.Select(i => new ZoneWeight(i, 1.0 / usable.Length)).ToArray();
            }

            var kept = new List<ZoneWeight>();
            double total = 0.0;
            for (int i = 0; i < ZoneCount; i++)
                if ((HasBottom || !IsBottom(i)) && raw[i] >= peak * WeightPrune)
                {
                    kept.Add(new ZoneWeight(i, raw[i]));
                    total += raw[i];
                }
            return kept.Select(w => new ZoneWeight(w.Index, w.Weight / total)).ToArray();
        }

        /// <summary>
        /// Blend one frame of 8-bit sRGB triples into one 0..1 sRGB triple per
        /// channel, in ChannelIds order, ready for HueStreamEncoder.Encode.
        /// Gain (brightness/fade) is applied in linear light in BOTH blend modes,
        /// after the optional lift of a brighter level (see BrightnessLevels).
        /// Returns a new array; neither the frame nor earlier results are modified.
        /// </summary>
        public double[][] Apply(byte[][] zones, double gain = 1.0, double lift = 1.0)
        {
            double[][] result = ApplyLinear(zones);
            foreach (double[] rgb in result)
            {
                double r = rgb[0], g = rgb[1], b = rgb[2];
                BrightnessLevels.Apply(ref r, ref g, ref b, gain, lift);
                rgb[0] = Colour.LinearToSrgb(r); rgb[1] = Colour.LinearToSrgb(g); rgb[2] = Colour.LinearToSrgb(b);
            }
            return result;
        }

        /// <summary>
        /// The same blend in linear light, before any gain or brightness level:
        /// what Apply finishes. The sender keeps it to show a held scene at
        /// another brightness level.
        /// </summary>
        public double[][] ApplyLinear(byte[][] zones)
        {
            if (zones == null || zones.Length != ZoneCount)
                throw new ArgumentException("frame has " + (zones == null ? 0 : zones.Length)
                    + " zones, this map expects " + ZoneCount);
            var source = new double[ZoneCount, 3];
            for (int i = 0; i < ZoneCount; i++)
            {
                if (zones[i] == null || zones[i].Length != 3)
                    throw new ArgumentException("zone " + i + " is not an RGB triple");
                for (int component = 0; component < 3; component++)
                    source[i, component] = BlendInLinear
                        ? Colour.SrgbToLinear(zones[i][component]) : zones[i][component] / 255.0;
            }

            var result = new double[Channels.Count][];
            for (int c = 0; c < Channels.Count; c++)
            {
                double r = 0.0, g = 0.0, b = 0.0;
                foreach (ZoneWeight weight in Weights[c])
                {
                    r += source[weight.Index, 0] * weight.Weight;
                    g += source[weight.Index, 1] * weight.Weight;
                    b += source[weight.Index, 2] * weight.Weight;
                }
                if (!BlendInLinear)
                {
                    r = Colour.SrgbToLinear(r);
                    g = Colour.SrgbToLinear(g);
                    b = Colour.SrgbToLinear(b);
                }
                result[c] = new[] { r, g, b };
            }
            return result;
        }

        public string ZoneLabel(int index)
        {
            if (index < HCount) return "top[" + index + "/" + HCount + "]";
            index -= HCount;
            if (index < VCount) return "right[" + index + "/" + VCount + "]";
            index -= VCount;
            if (index < HCount) return "bottom[" + index + "/" + HCount + "]";
            index -= HCount;
            return "left[" + index + "/" + VCount + "]";
        }

        /// <summary>Mapping diagnostics without needing a bridge or television.</summary>
        public string Describe(int topN = 4)
        {
            var culture = CultureInfo.InvariantCulture;
            var text = new StringBuilder(string.Format(culture,
                "{0} channels, {1}x{2} zones, sigma={3:F2}, fit={4}",
                Channels.Count, HCount, VCount, Sigma, Fit));
            for (int c = 0; c < Channels.Count; c++)
            {
                Channel placed = Placed[c], channel = Channels[c];
                string moved = placed.X == channel.X && placed.Z == channel.Z ? ""
                    : " [placed " + Signed(placed.X) + "," + Signed(placed.Z) + "]";
                // OrderByDescending is stable, like Python's sorted: ties keep
                // perimeter order. Explicit midpoint rounding matches Python %f.
                string share = string.Join(", ", Weights[c].OrderByDescending(w => w.Weight)
                    .Take(topN).Select(w => ZoneLabel(w.Index) + " "
                        + Math.Round(w.Weight * 100.0, MidpointRounding.ToEven).ToString("F0", culture) + "%"));
                text.Append('\n').AppendFormat(culture,
                    "  channel {0,-3} ({1}, {2}, {3}){4} front={5:F2}{6} -> {7}",
                    channel.ChannelId, Signed(channel.X), Signed(channel.Y), Signed(channel.Z),
                    moved, channel.Frontness, string.IsNullOrEmpty(channel.Name) ? "" : "  " + channel.Name, share);
            }
            return text.ToString();
        }

        private static string Signed(double value)
        {
            return (value < 0.0 ? "" : "+") + value.ToString("F2", CultureInfo.InvariantCulture);
        }
    }
}

using System;

namespace TizenHueSync.Core
{
    public static class ColourModes
    {
        public const string Average = "average";
        public const string Dominant = "dominant";
        public static bool IsValid(string mode) { return mode == Average || mode == Dominant; }
    }

    /// <summary>The existing 7.0.5 response profile, shared by both colour modes.</summary>
    public static class ColourResponse
    {
        public const int SlowMs = 160, UrgentMs = 65, FastMs = 55, SceneCutHoldMs = 180;
        public const double SceneCutThreshold = .20;
        public const int SceneCutPercent = 30;
    }

    /// <summary>
    /// Pool pixel distributions using the unchanged Python-oracle spatial weights,
    /// then choose a local hue group instead of averaging competing hues together.
    /// Hysteresis only protects near ties; a decisive new scene wins immediately.
    /// The selector is experimental TV behaviour, not a port of Python's averaging.
    /// </summary>
    public sealed class DominantColourMap
    {
        private readonly ZoneMap _map;
        private readonly int[] _winner;
        private readonly double[] _smooth, _previous;
        private double _lastAt = double.NaN, _fastUntil;
        private long _sequence = -1;

        public DominantColourMap(ZoneMap map)
        {
            _map = map ?? throw new ArgumentNullException(nameof(map));
            _winner = new int[map.Channels.Count];
            for (int i = 0; i < _winner.Length; i++) _winner[i] = -1;
            _smooth = new double[_winner.Length * 3];
            _previous = new double[_smooth.Length];
        }

        public double[][] Apply(EdgeFrame frame, double gain = 1, bool smooth = true, double lift = 1)
        {
            if (frame.Palettes == null) return _map.Apply(frame.Zones, gain, lift);
            if (frame.Palettes.Length != _map.ZoneCount) throw new ArgumentException("Palette geometry differs from the map.");
            if (frame.Sequence != _sequence)
            {
                bool reset = double.IsNaN(_lastAt) || frame.CapturedAt <= _lastAt || frame.CapturedAt - _lastAt > .5;
                var targets = new double[_smooth.Length];
                var bins = new double[ColourPalette.BinCount * 4];
                var group = new double[4];
                for (int c = 0; c < _winner.Length; c++)
                {
                    Array.Clear(bins, 0, bins.Length);
                    foreach (ZoneWeight zone in _map.Weights[c])
                    {
                        ColourPalette palette = frame.Palettes[zone.Index];
                        if (palette.TotalWeight <= 0) continue;
                        double scale = zone.Weight / palette.TotalWeight;
                        for (int b = 0; b < bins.Length; b++) bins[b] += palette.Bins[b] * scale;
                    }
                    int best = 0;
                    double bestScore = -1;
                    for (int b = 0; b < ColourPalette.BinCount; b++)
                    {
                        double score = Group(bins, b, 0);
                        if (score > bestScore + 1e-12 || (Math.Abs(score - bestScore) <= 1e-12 && bins[b * 4] > bins[best * 4]))
                        { best = b; bestScore = score; }
                    }
                    int previous = reset ? -1 : _winner[c];
                    if (previous >= 0 && Group(bins, previous, 0) * 1.15 >= bestScore) best = previous;
                    _winner[c] = best;
                    for (int k = 0; k < 4; k++) group[k] = Group(bins, best, k);
                    var colour = group[0] > 0
                        ? new LinearRgb(group[1] / group[0], group[2] / group[0], group[3] / group[0])
                        : new LinearRgb(0, 0, 0);

                    // A small bright accent may choose the hue, but may not turn a
                    // dark picture into a full-brightness lamp. Cap its luminance
                    // at the region's weighted mean; never brighten a dark group.
                    double meanY = 0;
                    for (int b = 0; b < ColourPalette.BinCount; b++)
                        meanY += Luminance(bins[b * 4 + 1], bins[b * 4 + 2], bins[b * 4 + 3]);
                    double selectedY = Luminance(colour.R, colour.G, colour.B);
                    double dim = selectedY > meanY && selectedY > 0 ? meanY / selectedY : 1;
                    colour = HueGamut.Map(new LinearRgb(colour.R * dim, colour.G * dim, colour.B * dim));
                    targets[c * 3] = colour.R; targets[c * 3 + 1] = colour.G; targets[c * 3 + 2] = colour.B;
                }
                if (smooth) Smooth(targets, frame.CapturedAt, reset);
                else
                {
                    Array.Copy(targets, _smooth, targets.Length);
                    _lastAt = frame.CapturedAt;
                }
                _sequence = frame.Sequence;
            }
            var result = new double[_winner.Length][];
            for (int c = 0; c < result.Length; c++)
            {
                // The selection state stays unlifted; only the returned colour changes.
                double r = _smooth[c * 3], g = _smooth[c * 3 + 1], b = _smooth[c * 3 + 2];
                BrightnessLevels.Apply(ref r, ref g, ref b, gain, lift);
                result[c] = new[] { Colour.LinearToSrgb(r), Colour.LinearToSrgb(g), Colour.LinearToSrgb(b) };
            }
            return result;
        }

        /// <summary>
        /// The colours last returned, in linear light before gain and lift;
        /// null before the first frame with palettes. The sender keeps them when
        /// the menu holds the lights, to show that scene at another level.
        /// </summary>
        public double[][] Linear()
        {
            if (_sequence < 0) return null;
            var result = new double[_winner.Length][];
            for (int c = 0; c < result.Length; c++)
                result[c] = new[] { _smooth[c * 3], _smooth[c * 3 + 1], _smooth[c * 3 + 2] };
            return result;
        }

        // Three adjacent 15-degree bins form a group, including across 0/360.
        // Neutrals never enter a hue group. This avoids arbitrary bin boundaries
        // splitting a broad patch of nearly identical colours into competitors.
        private static double Group(double[] bins, int bin, int component)
        {
            double value = bins[bin * 4 + component];
            if (bin != ColourPalette.Neutral)
                value += bins[((bin + ColourPalette.HueBins - 1) % ColourPalette.HueBins) * 4 + component]
                       + bins[((bin + 1) % ColourPalette.HueBins) * 4 + component];
            return value;
        }

        private static double Luminance(double r, double g, double b) { return .283881 * r + .668433 * g + .047685 * b; }

        private void Smooth(double[] targets, double now, bool reset)
        {
            if (reset) { Array.Copy(targets, _smooth, targets.Length); _fastUntil = 0; }
            else
            {
                int changed = 0;
                double total = 0;
                for (int i = 0; i < targets.Length; i += 3)
                {
                    double delta = Delta(targets, _previous, i);
                    total += delta;
                    if (delta >= ColourResponse.SceneCutThreshold) changed++;
                }
                if (total / _winner.Length >= ColourResponse.SceneCutThreshold
                    && changed >= Math.Max(1, _winner.Length * ColourResponse.SceneCutPercent / 100))
                    _fastUntil = now + ColourResponse.SceneCutHoldMs / 1000.0;
                double dt = Math.Max(.010, Math.Min(.250, now - _lastAt));
                for (int i = 0; i < targets.Length; i += 3)
                {
                    double urgency = Math.Min(1, Delta(targets, _smooth, i) / .50);
                    double ms = now <= _fastUntil ? ColourResponse.FastMs
                        : ColourResponse.SlowMs - (ColourResponse.SlowMs - ColourResponse.UrgentMs) * urgency * urgency;
                    double alpha = 1 - Math.Exp(-dt / (ms / 1000.0));
                    for (int k = 0; k < 3; k++) _smooth[i + k] += (targets[i + k] - _smooth[i + k]) * alpha;
                }
            }
            Array.Copy(targets, _previous, targets.Length);
            _lastAt = now;
        }

        private static double Delta(double[] a, double[] b, int i)
        {
            double delta = 0;
            for (int k = 0; k < 3; k++) delta = Math.Max(delta, Math.Abs(Colour.LinearToSrgb(a[i + k]) - Colour.LinearToSrgb(b[i + k])));
            return delta;
        }
    }
}

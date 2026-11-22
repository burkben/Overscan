using System;

namespace TizenHueSync.Core
{
    public static class ResponseModes
    {
        public const string Current = "current", Direct = "direct", OutputClocked = "output-clocked", Fast = "fast";
        /// <summary>For TVs without a saved choice. A saved choice is kept.</summary>
        public const string Default = OutputClocked;
        public static bool IsClocked(string mode) { return mode == OutputClocked || mode == Fast; }
        public static bool IsValid(string mode) { return mode == Current || mode == Direct || IsClocked(mode); }
        public static string Label(string mode)
        { return mode == Direct ? "Direct" : mode == OutputClocked ? "Output-clocked" : mode == Fast ? "Fast (experimental)" : "Current"; }
    }

    /// <summary>
    /// Experimental single-stage linear-light follower. Targets change only on
    /// fresh captures; the sender advances the response on every output tick.
    /// No lookahead or queue. Uses the existing response constants, now per light.
    /// </summary>
    public sealed class OutputColourResponse
    {
        private double[][] _value, _target;
        private double _lastAt, _fastUntil;
        private readonly bool _fastProfile;

        public OutputColourResponse(bool fastProfile = false) { _fastProfile = fastProfile; }

        public void Reset() { _value = _target = null; }

        public double[][] Apply(double[][] srgbTarget, bool fresh, double now, double gain, double lift = 1)
        {
            bool reset = _value == null || _value.Length != srgbTarget.Length || now - _lastAt > .5 || now < _lastAt;
            if (fresh || reset)
            {
                var next = new double[srgbTarget.Length][];
                int changed = 0;
                double total = 0;
                for (int c = 0; c < next.Length; c++)
                {
                    next[c] = new[] { Colour.SrgbToLinear(srgbTarget[c][0]), Colour.SrgbToLinear(srgbTarget[c][1]), Colour.SrgbToLinear(srgbTarget[c][2]) };
                    double delta = reset ? 0 : Delta(next[c], _target[c]);
                    total += delta;
                    if (delta >= ColourResponse.SceneCutThreshold) changed++;
                }
                if (!reset && total / next.Length >= ColourResponse.SceneCutThreshold
                    && changed >= Math.Max(1, next.Length * ColourResponse.SceneCutPercent / 100))
                    _fastUntil = now + ColourResponse.SceneCutHoldMs / 1000.0;
                _target = next;
            }
            if (reset)
            {
                _value = new double[_target.Length][];
                for (int c = 0; c < _value.Length; c++) _value[c] = (double[])_target[c].Clone();
                _fastUntil = 0;
            }
            else
            {
                // Apply the newest target over this tick, rather than backdating
                // it by a whole capture interval. At 25 Hz this is normally 40 ms.
                double dt = Math.Max(0, Math.Min(.250, now - _lastAt));
                for (int c = 0; c < _value.Length; c++)
                {
                    double urgency = Math.Min(1, Delta(_target[c], _value[c]) / .50);
                    double slowMs = _fastProfile ? 80 : ColourResponse.SlowMs;
                    double urgentMs = _fastProfile ? 55 : ColourResponse.UrgentMs;
                    double ms = now <= _fastUntil ? ColourResponse.FastMs
                        : slowMs - (slowMs - urgentMs) * urgency * urgency;
                    double alpha = 1 - Math.Exp(-dt / (ms / 1000.0));
                    for (int k = 0; k < 3; k++) _value[c][k] += (_target[c][k] - _value[c][k]) * alpha;
                }
            }
            _lastAt = now;
            // Lift and gain act on the returned colour only, never on the
            // follower's state, so changing either cannot disturb the response.
            return BrightnessLevels.Render(_value, gain, lift);
        }

        /// <summary>
        /// A copy of the follower's linear colours, before gain and lift; null
        /// before its first target. The sender keeps it when the menu holds the
        /// lights, to show that scene at another brightness level.
        /// </summary>
        public double[][] Linear()
        {
            if (_value == null) return null;
            var copy = new double[_value.Length][];
            for (int c = 0; c < copy.Length; c++) copy[c] = (double[])_value[c].Clone();
            return copy;
        }

        private static double Delta(double[] a, double[] b)
        {
            double delta = 0;
            for (int k = 0; k < 3; k++) delta = Math.Max(delta, Math.Abs(Colour.LinearToSrgb(a[k]) - Colour.LinearToSrgb(b[k])));
            return delta;
        }
    }
}

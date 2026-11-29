using System;
using System.Globalization;

namespace TizenHueSync.Core
{
    /// <summary>
    /// How bright the lights follow the picture. Standard sends the measured
    /// colour unchanged, exactly as every release before 1.2.5 did, and remains
    /// the default. Dim scales it down in linear light, like output.brightness.
    ///
    /// The brighter levels lift a colour by a fixed factor while it is dark and
    /// ease that lift off as the colour approaches full, so a bright picture is
    /// left almost alone and nothing clips. All three components are scaled
    /// together, which keeps hue and saturation. Black stays black, and the
    /// factor bounds how far dark-scene noise can be amplified.
    ///
    /// This is experimental TV behaviour, not a port of the Python service,
    /// which only scales down. The lift factors are first values chosen on a
    /// laptop; tune them here against real lamps.
    /// </summary>
    public static class BrightnessLevels
    {
        public const string Dim = "dim", Standard = "standard", Bright = "bright", Brighter = "brighter", Brightest = "brightest";
        /// <summary>For TVs without a saved choice. A saved choice is kept.</summary>
        public const string Default = Standard;
        /// <summary>Slider positions, not percentages of measured lamp output.</summary>
        public const int MinIntensity = 0, MaxIntensity = 100;

        /// <summary>Dimmest first, the order the menu offers them in.</summary>
        public static string[] All { get { return new[] { Dim, Standard, Bright, Brighter, Brightest }; } }

        public static bool IsValid(string level)
        { return TryIntensity(level, out _); }

        private static bool TryIntensity(string level, out int intensity)
        {
            intensity = level == Dim ? 20 : level == Standard ? 40 : level == Bright ? 60
                : level == Brighter ? 80 : level == Brightest ? 100 : -1;
            if (intensity >= 0) return true;
            if (level == null || !level.StartsWith("custom:", StringComparison.Ordinal)
                || !int.TryParse(level.Substring(7), NumberStyles.None, CultureInfo.InvariantCulture, out intensity)
                || intensity < MinIntensity || intensity > MaxIntensity || intensity != 0 && intensity % 20 == 0)
                return false;
            return level == "custom:" + intensity.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The slider position of a canonical saved brightness value.</summary>
        public static int Intensity(string level)
        {
            if (!TryIntensity(level, out int intensity)) throw new ArgumentException("Invalid brightness value.", nameof(level));
            return intensity;
        }

        /// <summary>Preserve preset names at their anchors and use one canonical custom value elsewhere.</summary>
        public static string FromIntensity(int intensity)
        {
            if (intensity < MinIntensity || intensity > MaxIntensity) throw new ArgumentOutOfRangeException(nameof(intensity));
            return intensity == 20 ? Dim : intensity == 40 ? Standard : intensity == 60 ? Bright
                : intensity == 80 ? Brighter : intensity == 100 ? Brightest
                : "custom:" + intensity.ToString(CultureInfo.InvariantCulture);
        }

        public static string Label(string level)
        {
            if (TryIntensity(level, out int intensity) && level.StartsWith("custom:", StringComparison.Ordinal))
                return intensity == 0 ? "Lights dark" : "Custom · " + intensity.ToString(CultureInfo.InvariantCulture);
            return level == Dim ? "Dim" : level == Bright ? "Bright" : level == Brighter ? "Brighter"
                : level == Brightest ? "Brightest" : "Standard";
        }

        /// <summary>Linear-light multiplier: position / 40 below Standard, then one.</summary>
        public static double Scale(string level)
        { return TryIntensity(level, out int intensity) ? Math.Min(1.0, intensity / 40.0) : 1.0; }

        /// <summary>
        /// The most a dark colour is multiplied by, in linear light. One means
        /// no lift. Custom positions interpolate logarithmically between the
        /// Standard/Bright/Brighter/Brightest anchors 1/4/10/25. A colour at full strength is never lifted.
        /// </summary>
        public static double Lift(string level)
        {
            if (!TryIntensity(level, out int intensity) || intensity <= 40) return 1.0;
            if (intensity == 60) return 4.0;
            if (intensity == 80) return 10.0;
            if (intensity == 100) return 25.0;
            double lower = intensity < 60 ? 1 : intensity < 80 ? 4 : 10;
            double upper = intensity < 60 ? 4 : intensity < 80 ? 10 : 25;
            int start = intensity < 60 ? 40 : intensity < 80 ? 60 : 80;
            return lower * Math.Pow(upper / lower, (intensity - start) / 20.0);
        }

        /// <summary>
        /// Where a strongest component of <paramref name="peak"/> (0..1, linear
        /// light) lands under <paramref name="lift"/>: peak·lift / (1 + (lift−1)·peak).
        /// It rises from 0 to 1 without a kink, starts with slope lift, and is
        /// never below the peak itself.
        /// </summary>
        public static double Curve(double peak, double lift)
        {
            if (!(lift > 1.0) || !(peak > 0.0)) return peak;
            return peak * lift / (1.0 + (lift - 1.0) * peak);
        }

        /// <summary>
        /// Lifts one linear-light colour in place, then scales it. The scale
        /// carries the Dim level, output.brightness and the idle fade, so a
        /// fade still ends at black whatever the lift. With lift 1 and scale 1
        /// the colour is not touched at all.
        /// </summary>
        public static void Apply(ref double r, ref double g, ref double b, double scale, double lift)
        {
            if (lift > 1.0)
            {
                double peak = Math.Max(r, Math.Max(g, b));
                if (peak > 0.0)
                {
                    double factor = lift / (1.0 + (lift - 1.0) * peak);
                    r *= factor; g *= factor; b *= factor;
                }
            }
            if (scale != 1.0) { r *= scale; g *= scale; b *= scale; }
        }

        /// <summary>
        /// Finishes linear-light colours for sending: each is lifted, then
        /// scaled (see Apply), then encoded as sRGB. Returns new arrays and
        /// leaves <paramref name="linear"/> unchanged.
        /// </summary>
        public static double[][] Render(double[][] linear, double scale, double lift)
        {
            var result = new double[linear.Length][];
            for (int c = 0; c < result.Length; c++)
            {
                double r = linear[c][0], g = linear[c][1], b = linear[c][2];
                Apply(ref r, ref g, ref b, scale, lift);
                result[c] = new[] { Colour.LinearToSrgb(r), Colour.LinearToSrgb(g), Colour.LinearToSrgb(b) };
            }
            return result;
        }
    }
}

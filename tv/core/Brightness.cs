using System;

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

        /// <summary>Dimmest first, the order the menu offers them in.</summary>
        public static string[] All { get { return new[] { Dim, Standard, Bright, Brighter, Brightest }; } }

        public static bool IsValid(string level)
        { return level == Dim || level == Standard || level == Bright || level == Brighter || level == Brightest; }

        public static string Label(string level)
        {
            return level == Dim ? "Dim" : level == Bright ? "Bright" : level == Brighter ? "Brighter"
                : level == Brightest ? "Brightest" : "Standard";
        }

        /// <summary>Linear-light multiplier applied to every colour. Never above one.</summary>
        public static double Scale(string level) { return level == Dim ? 0.5 : 1.0; }

        /// <summary>
        /// The most a dark colour is multiplied by, in linear light. One means
        /// no lift. A colour at full strength is never lifted.
        /// </summary>
        public static double Lift(string level)
        { return level == Bright ? 4.0 : level == Brighter ? 10.0 : level == Brightest ? 25.0 : 1.0; }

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

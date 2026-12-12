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
    /// Before a lift, a colour that is nearly black loses its colour (see
    /// FadeDarkColour), so a lift cannot turn a small accent in a black region
    /// into a coloured lamp. Standard and Dim do not lift and are not changed.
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
        /// Strongest component, as an sRGB byte level, below which a colour
        /// about to be lifted is grey, and from which it keeps all its colour.
        /// These are the levels the Hue Sync desktop app (Mac 1.13.1) was found
        /// to use for the same purpose. They have not been tuned against lamps.
        /// </summary>
        public const double DarkFloorLevel = 3.0, DarkCeilingLevel = 20.0;

        /// <summary>
        /// Fades the colour out of a nearly black linear-light colour, in
        /// place, keeping its luminance. Below the floor it becomes grey, from
        /// the ceiling up it is untouched, and in between it keeps a share of
        /// its colour that rises evenly with the strongest component's level.
        /// </summary>
        public static void FadeDarkColour(ref double r, ref double g, ref double b)
        {
            double peak = Math.Max(r, Math.Max(g, b));
            if (!(peak > 0.0)) return;
            double level = Colour.LinearToSrgb(peak) * 255.0;
            if (level >= DarkCeilingLevel) return;
            double keep = level <= DarkFloorLevel ? 0.0 : (level - DarkFloorLevel) / (DarkCeilingLevel - DarkFloorLevel);
            double grey = Luminance(r, g, b);
            r = grey + (r - grey) * keep; g = grey + (g - grey) * keep; b = grey + (b - grey) * keep;
        }

        // The weights DominantColourMap and the gamut mapping use.
        private static double Luminance(double r, double g, double b) { return .283881 * r + .668433 * g + .047685 * b; }

        /// <summary>
        /// Lifts one linear-light colour in place, then scales it. Before a
        /// lift, a nearly black colour is faded to grey (FadeDarkColour). The
        /// scale carries the Dim level, output.brightness and the idle fade, so
        /// a fade still ends at black whatever the lift. With lift 1 and scale
        /// 1 the colour is not touched at all.
        /// </summary>
        public static void Apply(ref double r, ref double g, ref double b, double scale, double lift)
        {
            if (lift > 1.0)
            {
                FadeDarkColour(ref r, ref g, ref b);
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

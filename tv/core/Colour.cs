using System;

namespace TizenHueSync.Core
{
    /// <summary>sRGB transfer functions from hue/huesync/mapping.py.</summary>
    public static class Colour
    {
        private static readonly double[] SrgbTable = BuildSrgbTable();

        private static double[] BuildSrgbTable()
        {
            var table = new double[256];
            for (int i = 0; i < table.Length; i++)
                table[i] = SrgbToLinear(i / 255.0);
            return table;
        }

        public static double SrgbToLinear(byte value) { return SrgbTable[value]; }

        public static double SrgbToLinear(double value)
        {
            if (value <= 0.0) return 0.0;
            if (value >= 1.0) return 1.0;
            return value <= 0.04045 ? value / 12.92
                : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        public static double LinearToSrgb(double value)
        {
            if (value <= 0.0) return 0.0;
            if (value >= 1.0) return 1.0;
            return value <= 0.0031308 ? value * 12.92
                : 1.055 * Math.Pow(value, 1.0 / 2.4) - 0.055;
        }
    }
}

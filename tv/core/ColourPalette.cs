using System;

namespace TizenHueSync.Core
{
    /// <summary>
    /// Immutable pixel distribution before zone averaging, gamut mapping or smoothing.
    /// Hue bins wrap around red. A separate neutral bin includes near-black pixels,
    /// whose hue is mostly capture noise. No pixel lists cross the thread boundary.
    /// </summary>
    public sealed class ColourPalette
    {
        internal const int HueBins = 24;
        internal const int Neutral = HueBins;
        internal const int BinCount = HueBins + 1;
        internal readonly double[] Bins; // weight, linear R/G/B sums per bin
        internal readonly double TotalWeight;

        internal ColourPalette(double[] bins, double weight)
        { Bins = (double[])bins.Clone(); TotalWeight = weight; }

        public sealed class Builder
        {
            private readonly double[] _bins = new double[BinCount * 4];
            private double _weight;

            public void Add(byte r, byte g, byte b)
            {
                double sr = r / 255.0, sg = g / 255.0, sb = b / 255.0;
                double hi = Math.Max(sr, Math.Max(sg, sb)), lo = Math.Min(sr, Math.Min(sg, sb));
                double saturation = hi > 0 ? (hi - lo) / hi : 0;
                Add(sr, sg, sb, Colour.SrgbToLinear(r), Colour.SrgbToLinear(g), Colour.SrgbToLinear(b),
                    .20 + .80 * hi * hi + 4.00 * saturation * saturation * hi);
            }

            // The capture loop supplies its existing conversion and salience weight,
            // so gathering the alternative does not repeat transfer-function work.
            public void Add(double r, double g, double b, double linearR, double linearG, double linearB, double weight)
            {
                double hi = Math.Max(r, Math.Max(g, b)), lo = Math.Min(r, Math.Min(g, b));
                double delta = hi - lo;
                int bin = Neutral;
                if (hi > .05 && delta / hi >= .15)
                {
                    double hue = hi == r ? (g - b) / delta
                        : hi == g ? 2 + (b - r) / delta : 4 + (r - g) / delta;
                    if (hue < 0) hue += 6;
                    bin = (int)Math.Floor(hue * (HueBins / 6.0) + .5) % HueBins;
                }
                int at = bin * 4;
                _bins[at] += weight;
                _bins[at + 1] += linearR * weight;
                _bins[at + 2] += linearG * weight;
                _bins[at + 3] += linearB * weight;
                _weight += weight;
            }

            public ColourPalette Build() { return new ColourPalette(_bins, _weight); }
        }
    }
}

using System;

namespace TizenHueSync.Core
{
    public struct LinearRgb
    {
        public double R, G, B;
        public LinearRgb(double r, double g, double b) { R = r; G = g; B = b; }
    }

    /// <summary>The unchanged capture-side Gamut C projection from 7.0.5.</summary>
    public static class HueGamut
    {
        struct XyPoint
        {
            public double X, Y;
            public XyPoint(double x, double y) { X = x; Y = y; }
        }

        /// Hue Gamut C primaries in CIE 1931 xy. Conversion uses the wide-RGB D65
        /// matrix from Hue's RGB-to-xy guidance. Points outside the lamp triangle are
        /// projected to the nearest edge, preserving luminance and then chromaticity
        /// if the reconstructed RGB needs scaling back below 1.0.
        public static LinearRgb Map(LinearRgb rgb)
        {
            double xValue = 0.664511 * rgb.R + 0.154324 * rgb.G + 0.162028 * rgb.B;
            double yValue = 0.283881 * rgb.R + 0.668433 * rgb.G + 0.047685 * rgb.B;
            double zValue = 0.000088 * rgb.R + 0.072310 * rgb.G + 0.986039 * rgb.B;
            double sum = xValue + yValue + zValue;
            if (sum <= 0.000000001) return new LinearRgb(0, 0, 0);

            var point = new XyPoint(xValue / sum, yValue / sum);
            var red = new XyPoint(0.6915, 0.3083);
            var green = new XyPoint(0.1700, 0.7000);
            var blue = new XyPoint(0.1532, 0.0475);
            if (IsInsideTriangle(point, red, green, blue)) return rgb;

            XyPoint rg = ClosestPointOnSegment(point, red, green);
            XyPoint gb = ClosestPointOnSegment(point, green, blue);
            XyPoint br = ClosestPointOnSegment(point, blue, red);
            XyPoint clipped = rg;
            double best = DistanceSquared(point, rg);
            double distance = DistanceSquared(point, gb);
            if (distance < best) { best = distance; clipped = gb; }
            distance = DistanceSquared(point, br);
            if (distance < best) clipped = br;

            // Keep the original linear luminance (Y) while changing chromaticity.
            double mappedX = clipped.X * yValue / clipped.Y;
            double mappedZ = (1.0 - clipped.X - clipped.Y) * yValue / clipped.Y;
            // Full-precision inverse of the matrix above keeps boundary projections
            // inside the gamut instead of drifting out through rounded coefficients.
            var mapped = FromXyz(mappedX, yValue, mappedZ);
            double r = mapped.R, g = mapped.G, b = mapped.B;

            double peak = Math.Max(r, Math.Max(g, b));
            if (peak > 1.0) { r /= peak; g /= peak; b /= peak; }
            return new LinearRgb(Clamp(r, 0, 1), Clamp(g, 0, 1), Clamp(b, 0, 1));
        }

        internal static LinearRgb FromXyz(double x, double y, double z)
        {
            return new LinearRgb(
                1.656493646741 * x - 0.354852231613 * y - 0.255037806750 * z,
                -0.707195833688 * x + 1.655398667801 * y + 0.036152567055 * z,
                0.051713531912 * x - 0.121365027826 * y + 1.011530224670 * z);
        }

        static bool IsInsideTriangle(XyPoint p, XyPoint a, XyPoint b, XyPoint c)
        {
            double d1 = Cross(p, a, b);
            double d2 = Cross(p, b, c);
            double d3 = Cross(p, c, a);
            bool hasNegative = d1 < 0 || d2 < 0 || d3 < 0;
            bool hasPositive = d1 > 0 || d2 > 0 || d3 > 0;
            return !(hasNegative && hasPositive);
        }

        static double Cross(XyPoint p, XyPoint a, XyPoint b)
        {
            return (p.X - b.X) * (a.Y - b.Y) - (a.X - b.X) * (p.Y - b.Y);
        }

        static XyPoint ClosestPointOnSegment(XyPoint p, XyPoint a, XyPoint b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double lengthSquared = dx * dx + dy * dy;
            if (lengthSquared <= 0.000000001) return a;
            double t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lengthSquared;
            t = Clamp(t, 0, 1);
            return new XyPoint(a.X + t * dx, a.Y + t * dy);
        }

        static double DistanceSquared(XyPoint a, XyPoint b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            return dx * dx + dy * dy;
        }

        static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
    }
}

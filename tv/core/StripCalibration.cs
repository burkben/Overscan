using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;

namespace TizenHueSync.Core
{
    /// <summary>
    /// Screen-edge sample centers for one gradient strip in one Entertainment area.
    /// Positions travel clockwise from the top left using the saved zone proportions.
    /// </summary>
    public sealed class StripCalibration
    {
        // Profiles written before zone proportions were stored used this perimeter.
        public const int LegacyHorizontalZones = 16, LegacyVerticalZones = 9;
        [JsonProperty("horizontal_zones")] public int HorizontalZones { get; }
        [JsonProperty("vertical_zones")] public int VerticalZones { get; }
        [JsonProperty("area_id")] public string AreaId { get; }
        [JsonProperty("light_id")] public string LightId { get; }
        [JsonProperty("channel_ids")] public int[] ChannelIds { get; }
        [JsonProperty("positions")] public double[] Positions { get; }

        [JsonConstructor]
        public StripCalibration(string areaId, string lightId, int[] channelIds, double[] positions,
            int? horizontalZones = null, int? verticalZones = null)
        {
            AreaId = areaId; LightId = lightId;
            HorizontalZones = horizontalZones ?? LegacyHorizontalZones;
            VerticalZones = verticalZones ?? LegacyVerticalZones;
            ChannelIds = channelIds == null ? null : (int[])channelIds.Clone();
            Positions = positions == null ? null : (double[])positions.Clone();
            Validate();
        }

        public void Validate()
        {
            ValidateDimensions(HorizontalZones, VerticalZones);
            if (!Guid.TryParseExact(AreaId, "D", out _) || !Guid.TryParseExact(LightId, "D", out _)
                || ChannelIds == null || Positions == null || ChannelIds.Length < 2 || ChannelIds.Length > 7
                || Positions.Length != ChannelIds.Length || ChannelIds.Any(id => id < 0 || id > 255)
                || ChannelIds.Distinct().Count() != ChannelIds.Length
                || !ChannelIds.SequenceEqual(ChannelIds.OrderBy(id => id))
                || Positions.Any(p => !SyncConfiguration.Finite(p) || p < 0 || p >= 1))
                throw new ConfigurationException("The strip calibration is invalid. Open Strip calibration again.");
        }

        public StripCalibration Clone() { return new StripCalibration(AreaId, LightId, ChannelIds, Positions, HorizontalZones, VerticalZones); }

        /// <summary>Match the entire strip membership; other lights retain their own placement.</summary>
        public bool Matches(string areaId, IReadOnlyList<Channel> channels)
        {
            return string.Equals(AreaId, areaId, StringComparison.OrdinalIgnoreCase) && channels != null
                && channels.Where(c => string.Equals(c.Light, LightId, StringComparison.OrdinalIgnoreCase)).Select(c => c.ChannelId).OrderBy(id => id).SequenceEqual(ChannelIds);
        }

        /// <summary>Start from the Bridge layout when an area contains one identifiable gradient strip.</summary>
        public static StripCalibration FromChannels(string areaId, IReadOnlyList<Channel> channels,
            string fit = ZoneMap.FitAbsolute, int hCount = LegacyHorizontalZones, int vCount = LegacyVerticalZones)
        {
            if (!Guid.TryParseExact(areaId, "D", out _) || channels == null || hCount <= 0 || vCount <= 0) return null;
            if (fit != ZoneMap.FitAbsolute && fit != ZoneMap.FitStretch) throw new ArgumentException("Unknown fit.", nameof(fit));
            var groups = channels.Where(c => Guid.TryParseExact(c.Light, "D", out _))
                .GroupBy(c => c.Light, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() >= 2).ToArray();
            if (groups.Length != 1 || groups[0].Count() > 7) return null;
            string lightId = groups[0].Key;
            Channel[] strip = (fit == ZoneMap.FitStretch ? ZoneMap.StretchToScreen(channels) : channels.ToArray())
                .Where(c => string.Equals(c.Light, lightId, StringComparison.OrdinalIgnoreCase)).OrderBy(c => c.ChannelId).ToArray();
            return new StripCalibration(areaId, lightId, strip.Select(c => c.ChannelId).ToArray(),
                strip.Select(c => Perimeter(c.X, c.Z, hCount, vCount)).ToArray(), hCount, vCount);
        }

        public static double Wrap(double position) { return position - Math.Floor(position); }

        /// <summary>Return x,z on the screen perimeter, with z increasing upward.</summary>
        public static double[] Position(double fraction, int hCount = LegacyHorizontalZones, int vCount = LegacyVerticalZones)
        {
            ValidateDimensions(hCount, vCount);
            double h = hCount, v = vCount, length = 2 * (h + v);
            double d = Wrap(fraction) * length;
            if (d < h) return new[] { -1 + 2 * d / h, 1.0 };
            if (d < h + v) return new[] { 1.0, 1 - 2 * (d - h) / v };
            if (d < 2 * h + v) return new[] { 1 - 2 * (d - h - v) / h, -1.0 };
            return new[] { -1.0, -1 + 2 * (d - 2 * h - v) / v };
        }

        private static void ValidateDimensions(int hCount, int vCount)
        {
            if (hCount <= 0 || vCount <= 0)
                throw new ConfigurationException("Strip calibration needs positive horizontal and vertical zone counts.");
        }

        private static double Perimeter(double x, double z, int hCount, int vCount)
        {
            double h = hCount, v = vCount, length = 2 * (h + v);
            double top = 1 - z, right = 1 - x, bottom = z + 1, left = x + 1;
            double nearest = Math.Min(Math.Min(top, right), Math.Min(bottom, left));
            if (top == nearest) return Wrap((x + 1) * h / 2 / length);
            if (right == nearest) return (h + (1 - z) * v / 2) / length;
            if (bottom == nearest) return (h + v + (1 - x) * h / 2) / length;
            return Wrap((2 * h + v + (z + 1) * v / 2) / length);
        }

        /// <summary>Apply saved centers after the room's ordinary fit, preserving channel identity and treating authored screen positions as fully front-facing.</summary>
        public static Channel[] Apply(IReadOnlyList<Channel> channels, string areaId, StripCalibration profile)
        {
            if (profile == null || !profile.Matches(areaId, channels)) return channels.ToArray();
            return channels.Select(c =>
            {
                int i = string.Equals(c.Light, profile.LightId, StringComparison.OrdinalIgnoreCase) ? Array.IndexOf(profile.ChannelIds, c.ChannelId) : -1;
                if (i < 0) return c;
                double[] point = Position(profile.Positions[i], profile.HorizontalZones, profile.VerticalZones);
                return new Channel(c.ChannelId, point[0], 1, point[1], c.Name, c.Light);
            }).ToArray();
        }

        public static string ColourHex(int index)
        {
            string[] colours = { "FF3030", "FF9000", "FFE000", "30FF40", "00DEFF", "3048FF", "BA30FF" };
            if (index < 0 || index >= colours.Length) throw new ArgumentOutOfRangeException(nameof(index));
            return colours[index];
        }

        /// <summary>Stable channel-identification colors shared by the screen and Hue sender.</summary>
        public static double[] Palette(int index)
        {
            string hex = ColourHex(index);
            return Enumerable.Range(0, 3).Select(c => int.Parse(hex.Substring(c * 2, 2), NumberStyles.HexNumber,
                CultureInfo.InvariantCulture) / 255.0).ToArray();
        }
    }
}

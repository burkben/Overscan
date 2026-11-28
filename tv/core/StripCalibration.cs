using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;

namespace TizenHueSync.Core
{
    /// <summary>
    /// Screen-edge sample centers for one gradient strip in one Entertainment area.
    /// Positions travel clockwise from the top left around a 16:9 screen.
    /// </summary>
    public sealed class StripCalibration
    {
        [JsonProperty("area_id")] public string AreaId { get; }
        [JsonProperty("light_id")] public string LightId { get; }
        [JsonProperty("channel_ids")] public int[] ChannelIds { get; }
        [JsonProperty("positions")] public double[] Positions { get; }

        [JsonConstructor]
        public StripCalibration(string areaId, string lightId, int[] channelIds, double[] positions)
        {
            AreaId = areaId; LightId = lightId;
            ChannelIds = channelIds == null ? null : (int[])channelIds.Clone();
            Positions = positions == null ? null : (double[])positions.Clone();
            Validate();
        }

        public void Validate()
        {
            if (!Guid.TryParseExact(AreaId, "D", out _) || !Guid.TryParseExact(LightId, "D", out _)
                || ChannelIds == null || Positions == null || ChannelIds.Length < 2 || ChannelIds.Length > 7
                || Positions.Length != ChannelIds.Length || ChannelIds.Any(id => id < 0 || id > 255)
                || ChannelIds.Distinct().Count() != ChannelIds.Length
                || !ChannelIds.SequenceEqual(ChannelIds.OrderBy(id => id))
                || Positions.Any(p => !SyncConfiguration.Finite(p) || p < 0 || p >= 1))
                throw new ConfigurationException("The strip calibration is invalid. Open Strip calibration again.");
        }

        public StripCalibration Clone() { return new StripCalibration(AreaId, LightId, ChannelIds, Positions); }

        /// <summary>Match the entire strip membership; other lights retain their own placement.</summary>
        public bool Matches(string areaId, IReadOnlyList<Channel> channels)
        {
            return AreaId == areaId && channels != null
                && channels.Where(c => c.Light == LightId).Select(c => c.ChannelId).OrderBy(id => id).SequenceEqual(ChannelIds);
        }

        /// <summary>Start from the Bridge layout when an area contains one identifiable gradient strip.</summary>
        public static StripCalibration FromChannels(string areaId, IReadOnlyList<Channel> channels)
        {
            if (!Guid.TryParseExact(areaId, "D", out _) || channels == null) return null;
            var groups = channels.Where(c => Guid.TryParseExact(c.Light, "D", out _))
                .GroupBy(c => c.Light).Where(g => g.Count() >= 2).ToArray();
            if (groups.Length != 1 || groups[0].Count() > 7) return null;
            string lightId = groups[0].Key;
            Channel[] strip = ZoneMap.StretchToScreen(channels).Where(c => c.Light == lightId).OrderBy(c => c.ChannelId).ToArray();
            return new StripCalibration(areaId, lightId, strip.Select(c => c.ChannelId).ToArray(),
                strip.Select(c => Perimeter(c.X, c.Z)).ToArray());
        }

        public static double Wrap(double position) { return position - Math.Floor(position); }

        /// <summary>Return x,z on the screen perimeter, with z increasing upward.</summary>
        public static double[] Position(double fraction)
        {
            double d = Wrap(fraction) * 50;
            if (d < 16) return new[] { -1 + d / 8, 1.0 };
            if (d < 25) return new[] { 1.0, 1 - (d - 16) / 4.5 };
            if (d < 41) return new[] { 1 - (d - 25) / 8, -1.0 };
            return new[] { -1.0, -1 + (d - 41) / 4.5 };
        }

        private static double Perimeter(double x, double z)
        {
            double top = 1 - z, right = 1 - x, bottom = z + 1, left = x + 1;
            double nearest = Math.Min(Math.Min(top, right), Math.Min(bottom, left));
            if (top == nearest) return Wrap((x + 1) * 8 / 50);
            if (right == nearest) return (16 + (1 - z) * 4.5) / 50;
            if (bottom == nearest) return (25 + (1 - x) * 8) / 50;
            return Wrap((41 + (z + 1) * 4.5) / 50);
        }

        /// <summary>Apply saved centers after the room's ordinary fit, preserving channel identity and depth.</summary>
        public static Channel[] Apply(IReadOnlyList<Channel> channels, string areaId, StripCalibration profile)
        {
            if (profile == null || !profile.Matches(areaId, channels)) return channels.ToArray();
            return channels.Select(c =>
            {
                int i = c.Light == profile.LightId ? Array.IndexOf(profile.ChannelIds, c.ChannelId) : -1;
                if (i < 0) return c;
                double[] point = Position(profile.Positions[i]);
                return new Channel(c.ChannelId, point[0], c.Y, point[1], c.Name, c.Light);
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

using System;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class StripCalibrationTests
    {
        const string Area = "00000000-0000-0000-0000-000000000021";
        const string Strip = "00000000-0000-0000-0000-000000000022";
        static Channel[] Channels() => new[]
        {
            new Channel(0, -.4, .8, -.4, light: Strip), new Channel(1, -.4, .8, 0, light: Strip),
            new Channel(2, -.4, .8, .4, light: Strip), new Channel(3, 0, .8, .4, light: Strip),
            new Channel(4, .4, .8, .4, light: Strip), new Channel(5, .4, .8, 0, light: Strip),
            new Channel(6, .4, .8, -.4, light: Strip)
        };

        [Theory]
        [InlineData(0, -1, 1)]
        [InlineData(.16, 0, 1)]
        [InlineData(.32, 1, 1)]
        [InlineData(.41, 1, 0)]
        [InlineData(.5, 1, -1)]
        [InlineData(.66, 0, -1)]
        [InlineData(.82, -1, -1)]
        [InlineData(.91, -1, 0)]
        public void PerimeterFollowsTheScreenClockwise(double fraction, double x, double z)
        {
            double[] point = StripCalibration.Position(fraction);
            Assert.Equal(x, point[0], 9); Assert.Equal(z, point[1], 9);
            Assert.Equal(point, StripCalibration.Position(fraction + 1), new RoundedArrayComparer());
        }

        sealed class RoundedArrayComparer : System.Collections.Generic.IEqualityComparer<double>
        {
            public bool Equals(double a, double b) => Math.Abs(a - b) < 1e-9;
            public int GetHashCode(double value) => 0;
        }

        [Fact]
        public void SavedGeometrySurvivesJsonWhileAreaListsOmitTheServiceSeed()
        {
            var seed = StripCalibration.FromChannels(Area, Channels());
            var saved = JsonConvert.DeserializeObject<StripCalibration>(JsonConvert.SerializeObject(seed));
            Assert.True(saved.Matches(Area, Channels()));
            Assert.Equal(seed.Positions, saved.Positions);
            var raw = new JObject { ["id"] = Area, ["metadata"] = new JObject { ["name"] = "TV" },
                ["channels"] = new JArray(Channels().Select(c => new JObject {
                    ["channel_id"] = c.ChannelId,
                    ["position"] = new JObject { ["x"] = c.X, ["y"] = c.Y, ["z"] = c.Z },
                    ["members"] = new JArray(new JObject { ["service"] = new JObject { ["rid"] = Strip } }) })) };
            var rooms = EntertainmentArea.FromBridge(new JArray(raw), ZoneMap.FitAbsolute, 16, 9);
            Assert.NotNull(rooms[0].Calibration);
            string json = JsonConvert.SerializeObject(rooms);
            Assert.DoesNotContain("calibration", json);
            Assert.Null(EntertainmentArea.ReadList(json)[0].Calibration);
        }

        [Fact]
        public void WrappedBottomCentersSurviveStretchAndMakeBottomSamplingNecessary()
        {
            var seed = StripCalibration.FromChannels(Area, Channels());
            // The actual wrap can put the end sections away from both bottom corners.
            var profile = new StripCalibration(Area, Strip, seed.ChannelIds,
                new[] { .58, .41, .29, .16, .04, .91, .73 });
            var map = new ZoneMap(Channels(), 16, 9, fit: ZoneMap.FitStretch, calibration: profile, areaId: Area);
            Assert.True(ZoneMap.NeedsBottom(Channels(), 16, 9, ZoneMap.FitStretch, profile, Area));
            Assert.Equal(.5, map.Channels[0].X, 9);
            Assert.Equal(-1, map.Channels[0].Z, 9);
            Assert.Equal(1, map.Channels[0].Frontness, 9);
            // A red bottom and blue elsewhere must make the wrapped end red-dominant.
            byte[][] frame = Enumerable.Range(0, 50).Select(i => i >= 25 && i < 41
                ? new byte[] { 255, 0, 0 } : new byte[] { 0, 0, 255 }).ToArray();
            double[] colour = map.Apply(frame)[0];
            Assert.True(colour[0] > colour[2]);
        }

        [Fact]
        public void AnotherAreaOrChangedMembershipKeepsOrdinaryMapping()
        {
            var profile = StripCalibration.FromChannels(Area, Channels());
            var changed = new StripCalibration(Area, Strip, profile.ChannelIds, Enumerable.Repeat(.66, 7).ToArray());
            var baseline = new ZoneMap(Channels(), 16, 9, fit: ZoneMap.FitStretch);
            var other = new ZoneMap(Channels(), 16, 9, fit: ZoneMap.FitStretch, calibration: changed, areaId: Strip);
            Assert.Equal(baseline.Channels.Select(c => c.X), other.Channels.Select(c => c.X));
            Assert.Equal(baseline.Channels.Select(c => c.Z), other.Channels.Select(c => c.Z));
            Assert.False(changed.Matches(Area, Channels().Take(6).ToArray()));
        }

        [Fact]
        public void OtherLightsKeepTheirPlacementAndOldSettingsNeedNoProfile()
        {
            var channels = Channels().Concat(new[] { new Channel(9, -.7, .5, 0, light: Area) }).ToArray();
            var seed = StripCalibration.FromChannels(Area, channels);
            var baseline = new ZoneMap(channels, 16, 9, fit: ZoneMap.FitStretch);
            var mapped = new ZoneMap(channels, 16, 9, fit: ZoneMap.FitStretch, calibration: seed, areaId: Area);
            Assert.Equal(baseline.Channels[7].X, mapped.Channels[7].X);
            Assert.Equal(baseline.Channels[7].Y, mapped.Channels[7].Y);
            Assert.Null(JsonConvert.DeserializeObject<TvSettings>("{}").StripCalibration);
        }

        [Fact]
        public void SeedsRespectAbsoluteAndStretchFitAndTheirZoneProportions()
        {
            var absolute = StripCalibration.FromChannels(Area, Channels(), ZoneMap.FitAbsolute, 12, 7);
            var stretched = StripCalibration.FromChannels(Area, Channels(), ZoneMap.FitStretch, 12, 7);
            Assert.Equal(12, absolute.HorizontalZones); Assert.Equal(7, absolute.VerticalZones);
            // Nearest-edge projection keeps an interior segment's horizontal position.
            double[] interior = StripCalibration.Position(absolute.Positions[0], 12, 7);
            double[] corner = StripCalibration.Position(stretched.Positions[0], 12, 7);
            Assert.Equal(-.4, interior[0], 9); Assert.Equal(-1, interior[1], 9);
            Assert.Equal(-1, corner[0], 9); Assert.Equal(-1, corner[1], 9);
            Assert.Null(StripCalibration.FromChannels(Area, Channels(), hCount: 0));
            Assert.Null(StripCalibration.FromChannels(Area, Channels(), vCount: 0));
        }

        [Fact]
        public void ExplicitLowDepthCentersUseHeightAndRequireBottomCapture()
        {
            var low = Channels().Select(c => new Channel(c.ChannelId, c.X, .1, c.Z, c.Name, c.Light)).ToArray();
            var profile = new StripCalibration(Area, Strip, Enumerable.Range(0, 7).ToArray(),
                new[] { .66, .87, .95, .16, .32, .41, .5 });
            var map = new ZoneMap(low, 16, 9, calibration: profile, areaId: Area);
            Assert.All(map.Channels, c => Assert.Equal(1, c.Frontness));
            Assert.True(ZoneMap.NeedsBottom(low, 16, 9, calibration: profile, areaId: Area));
            Assert.NotEqual(map.Weights[1].Select(w => w.Index), map.Weights[2].Select(w => w.Index));
            byte[][] frame = map.Zones.Select(z => z.Z == -1 ? new byte[] { 255, 0, 0 } : new byte[] { 0, 0, 255 }).ToArray();
            Assert.True(map.Apply(frame)[0][0] > map.Apply(frame)[0][2]);
        }

        [Fact]
        public void LegacyProfilesKeepTheirPhysicalCentersWhenCaptureGridChanges()
        {
            string oldJson = "{\"area_id\":\"" + Area + "\",\"light_id\":\"" + Strip
                + "\",\"channel_ids\":[0,1],\"positions\":[0.16,0.66]}";
            var profile = JsonConvert.DeserializeObject<StripCalibration>(oldJson);
            Assert.Equal(16, profile.HorizontalZones); Assert.Equal(9, profile.VerticalZones);
            var channels = Channels().Take(2).ToArray();
            var first = new ZoneMap(channels, 16, 9, calibration: profile, areaId: Area);
            var changedGrid = new ZoneMap(channels, 10, 10, calibration: profile, areaId: Area);
            Assert.Equal(first.Channels.Select(c => c.X), changedGrid.Channels.Select(c => c.X));
            Assert.Equal(first.Channels.Select(c => c.Z), changedGrid.Channels.Select(c => c.Z));
            var square = new StripCalibration(Area, Strip, new[] { 0, 1 }, new[] { .125, .625 }, 10, 10);
            var restored = JsonConvert.DeserializeObject<StripCalibration>(JsonConvert.SerializeObject(square.Clone()));
            Assert.Equal(10, restored.HorizontalZones); Assert.Equal(10, restored.VerticalZones);
            Assert.Equal(new[] { 0.0, 1.0 }, StripCalibration.Position(restored.Positions[0], restored.HorizontalZones, restored.VerticalZones));
            Assert.Equal(new[] { 0.0, -1.0 }, StripCalibration.Position(restored.Positions[1], restored.HorizontalZones, restored.VerticalZones));
        }

        [Fact]
        public void IdentityCasingDoesNotDisableAuthoredGeometry()
        {
            const string mixedArea = "abcdefab-abcd-abcd-abcd-abcdefabcdef";
            const string mixedStrip = "fedcbafe-abcd-abcd-abcd-abcdefabcdef";
            var channels = new[] { new Channel(0, 0, .1, 0, light: mixedStrip.ToUpperInvariant()),
                new Channel(1, 0, .1, 0, light: mixedStrip.ToUpperInvariant()) };
            var profile = new StripCalibration(mixedArea, mixedStrip, new[] { 0, 1 }, new[] { .16, .66 });
            Assert.True(profile.Matches(mixedArea.ToUpperInvariant(), channels));
            var applied = StripCalibration.Apply(channels, mixedArea.ToUpperInvariant(), profile);
            Assert.Equal(1, applied[0].Z); Assert.Equal(-1, applied[1].Z);
            Assert.Throws<ConfigurationException>(() => new StripCalibration(Area, Strip, new[] { 0, 1 }, new[] { .1, .2 }, 0, 9));
        }

        [Fact]
        public void RejectsInvalidOrAmbiguousSavedCenters()
        {
            var seed = StripCalibration.FromChannels(Area, Channels());
            Assert.Throws<ConfigurationException>(() => new StripCalibration(Area, Strip, seed.ChannelIds, new double[2]));
            Assert.Throws<ConfigurationException>(() => new StripCalibration(Area, Strip, seed.ChannelIds, Enumerable.Repeat(double.NaN, 7).ToArray()));
            Assert.Throws<ConfigurationException>(() => new StripCalibration(Area, Strip, seed.ChannelIds, Enumerable.Repeat(1.0, 7).ToArray()));
            Assert.Throws<ConfigurationException>(() => new StripCalibration(Area, Strip, new[] { 0, 0 }, new[] { .1, .2 }));
        }
    }
}

using System;
using System.Linq;
using Newtonsoft.Json;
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
        public void SavedGeometrySurvivesJsonAndAreaStatusRoundTrips()
        {
            var seed = StripCalibration.FromChannels(Area, Channels());
            var saved = JsonConvert.DeserializeObject<StripCalibration>(JsonConvert.SerializeObject(seed));
            Assert.True(saved.Matches(Area, Channels()));
            Assert.Equal(seed.Positions, saved.Positions);
            var room = new EntertainmentArea(Area, "TV", calibration: saved);
            var roomRead = EntertainmentArea.ReadList(JsonConvert.SerializeObject(new[] { room }))[0];
            Assert.Equal(saved.Positions, roomRead.Calibration.Positions);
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
            Assert.Equal(.8, map.Channels[0].Y, 9);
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

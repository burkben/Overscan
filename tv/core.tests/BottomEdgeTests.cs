using System.Linq;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    /// <summary>
    /// The colour sampler skips the bottom edge when no light sits along it:
    /// deciding that from the room, and mapping frames that have no bottom.
    /// </summary>
    public class BottomEdgeTests
    {
        const int Hc = 16, Vc = 9, BottomFrom = Hc + Vc, BottomTo = 2 * Hc + Vc;

        // A TV gradient strip: three segments along the top, two down each side.
        // Hue does not publish exact segment positions; these are representative.
        private static Channel[] TvStrip(double lowSide = -0.2) => new[]
        {
            new Channel(0, -0.9, 0.9, lowSide), new Channel(1, -0.9, 0.9, 0.7),
            new Channel(2, -0.5, 0.9, 0.95), new Channel(3, 0, 0.9, 0.95), new Channel(4, 0.5, 0.9, 0.95),
            new Channel(5, 0.9, 0.9, 0.7), new Channel(6, 0.9, 0.9, lowSide),
        };

        [Theory]
        [InlineData(ZoneMap.FitStretch)]
        [InlineData(ZoneMap.FitAbsolute)]
        public void ATvStripsLowSideSegmentsCountAsCornersNotTheBottomRow(string fit)
        {
            foreach (double low in new[] { 0.5, 0.2, -0.2, -1.0 })
                Assert.False(ZoneMap.NeedsBottom(TvStrip(low), Hc, Vc, fit));
        }

        [Fact]
        public void ALightAlongTheBottomEdgeNeedsIt()
        {
            var lamps = TvStrip().Append(new Channel(9, 0.1, 0.9, -0.95)).ToArray();
            Assert.True(ZoneMap.NeedsBottom(lamps, Hc, Vc, ZoneMap.FitStretch));
            Assert.True(ZoneMap.NeedsBottom(lamps, Hc, Vc, ZoneMap.FitAbsolute));
        }

        [Fact]
        public void CornerLightsAndBackLightsDoNotNeedIt()
        {
            var corners = new[] { new Channel(0, -0.95, 0.9, -1), new Channel(1, 0.95, 0.9, -1), new Channel(2, 0, 0.9, 1) };
            Assert.False(ZoneMap.NeedsBottom(corners, Hc, Vc, ZoneMap.FitAbsolute));
            // Behind the viewer, height is ignored: the top zone wins the tie.
            var back = new[] { new Channel(0, -0.3, -0.8, -1), new Channel(1, 0.3, -0.8, -1) };
            Assert.False(ZoneMap.NeedsBottom(back, Hc, Vc, ZoneMap.FitStretch));
        }

        [Fact]
        public void AnUnknownRoomMeasuresEverything()
        {
            Assert.True(ZoneMap.NeedsBottom(new Channel[0], Hc, Vc));
            Assert.True(ZoneMap.NeedsBottom(null, Hc, Vc));
        }

        [Fact]
        public void WithoutTheBottomNoLightReadsItAndCornersFollowTheLowestSideZone()
        {
            var map = new ZoneMap(TvStrip(), Hc, Vc, ZoneMap.DefaultSigma, true, ZoneMap.FitStretch, hasBottom: false);
            Assert.False(map.HasBottom);
            Assert.All(map.Weights, weights => Assert.DoesNotContain(weights, w => w.Index >= BottomFrom && w.Index < BottomTo));
            Assert.All(map.Weights, weights => Assert.Equal(1.0, weights.Sum(w => w.Weight), 9));
            // Stretch puts the strip's lowest left segment in the bottom-left corner;
            // the left edge runs bottom to top, so its first zone is the lowest.
            Assert.Equal(BottomTo, map.Weights[0].OrderByDescending(w => w.Weight).First().Index);

            byte[][] Frame(byte bottom) => Enumerable.Range(0, (Hc + Vc) * 2)
                .Select(i => i >= BottomFrom && i < BottomTo ? new[] { bottom, bottom, bottom } : new byte[] { 40, 90, 160 }).ToArray();
            Assert.Equal(map.Apply(Frame(0)), map.Apply(Frame(255)));

            // With the bottom, the same corner light does read it.
            var full = new ZoneMap(TvStrip(), Hc, Vc, ZoneMap.DefaultSigma, true, ZoneMap.FitStretch);
            Assert.Contains(full.Weights[0], w => w.Index >= BottomFrom && w.Index < BottomTo);
        }

        [Fact]
        public void TheFrameSaysWhetherItsBottomWasMeasured()
        {
            using (var frames = new FrameMailbox())
            {
                var rgb = new byte[(Hc + Vc) * 6];
                frames.Publish(Hc, Vc, rgb, 0, false);
                Assert.True(frames.Latest.HasBottom);
                frames.Publish(Hc, Vc, rgb, 1, false, hasBottom: false);
                Assert.False(frames.Latest.HasBottom);
            }
        }
    }
}

using System.Linq;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    /// <summary>
    /// The bottom edge is left out when no light sits along it: deciding that
    /// from the room, and mapping frames that have no bottom. The colour sampler
    /// then does not read that edge; screen capture reads it but, from 1.2.5,
    /// publishes its frames the same way.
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

        // A TV gradient strip with the positions a bridge reported for one (the
        // strip in StretchFrameTests): seven channels of one light, running up
        // the left side, across the top and down the right. A room with only
        // such a strip, on a TV that uses screen capture, is where subtitles
        // were reported lighting the lower ends white (public issue 8).
        private static Channel[] ReportedStrip() => new[]
        {
            new[] { -0.4, -0.4 }, new[] { -0.4, 0.0 }, new[] { -0.4, 0.4 }, new[] { 0.0, 0.4 },
            new[] { 0.4, 0.4 }, new[] { 0.4, 0.0 }, new[] { 0.4, -0.4 },
        }.Select((at, i) => new Channel(i + 1, at[0], 0.8, at[1], light: "strip")).ToArray();

        [Fact]
        public void ASubtitleOnTheBottomEdgeReachesAStripsLowerEndsOnlyWhileThatEdgeIsUsed()
        {
            // A near-black scene. With subtitles, the middle half of the bottom edge
            // reads as light gray: white text over dark, favored by the sampler's weights.
            byte[][] Scene(bool subtitles) => Enumerable.Range(0, (Hc + Vc) * 2).Select(i =>
                subtitles && i >= BottomFrom + Hc / 4 && i < BottomTo - Hc / 4 ? new byte[] { 150, 150, 150 } : new byte[] { 10, 10, 10 }).ToArray();
            Assert.False(ZoneMap.NeedsBottom(ReportedStrip(), Hc, Vc, ZoneMap.FitStretch)); // no segment runs along the bottom
            var used = new ZoneMap(ReportedStrip(), Hc, Vc, ZoneMap.DefaultSigma, true, ZoneMap.FitStretch);
            var leftOut = new ZoneMap(ReportedStrip(), Hc, Vc, ZoneMap.DefaultSigma, true, ZoneMap.FitStretch, hasBottom: false);
            const int LowerLeft = 0, Left = 1, TopCentre = 3, Right = 5, LowerRight = 6;
            foreach (int lowerEnd in new[] { LowerLeft, LowerRight })
            {
                // 1.2.4 with screen capture: the strip's lower ends turn visibly gray,
                // from sRGB 10 to about 64 here.
                double dark = used.Apply(Scene(false))[lowerEnd][0], lit = used.Apply(Scene(true))[lowerEnd][0];
                Assert.Equal(10 / 255.0, dark, 9);
                Assert.InRange(lit * 255, 55, 75);
                // With the bottom edge left out they do not change at all.
                Assert.Equal(leftOut.Apply(Scene(false))[lowerEnd], leftOut.Apply(Scene(true))[lowerEnd]);
                Assert.Equal(10 / 255.0, leftOut.Apply(Scene(true))[lowerEnd][0], 9);
            }
            foreach (int side in new[] { Left, Right })
            {
                // The segments halfway up each side caught a little of it as well.
                Assert.InRange(used.Apply(Scene(true))[side][0] * 255, 20, 35);
                Assert.Equal(10 / 255.0, leftOut.Apply(Scene(true))[side][0], 9);
            }
            // Lights along the top never drew on the bottom edge enough to matter.
            Assert.Equal(used.Apply(Scene(false))[TopCentre][0], used.Apply(Scene(true))[TopCentre][0], 3);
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

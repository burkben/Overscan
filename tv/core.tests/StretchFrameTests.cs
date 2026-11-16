using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    /// <summary>
    /// The stretch fit frames the screen on a multi-segment light (a gradient
    /// strip around the TV) when the area has one, so other lights cannot pull
    /// the strip's segments away from their edges.
    /// </summary>
    public class StretchFrameTests
    {
        const int Hc = 16, Vc = 9;

        /// A reported room: a TV gradient strip (one light, 7 channels) and a
        /// Hue Go left of the TV, level with the strip's bottom. Light ids are
        /// placeholders; positions are as the bridge reported them.
        static JObject Area(double goX = -0.78249, double goZ = -0.40849)
        {
            var channels = new JArray(new JObject
            {
                ["channel_id"] = 0,
                ["position"] = new JObject { ["x"] = goX, ["y"] = 1.0, ["z"] = goZ },
                ["members"] = new JArray(Member("go", 0)),
            });
            double[][] strip =
            {
                new[] { -0.4, -0.4 }, new[] { -0.4, 0.0 }, new[] { -0.4, 0.4 }, new[] { 0.0, 0.4 },
                new[] { 0.4, 0.4 }, new[] { 0.4, 0.0 }, new[] { 0.4, -0.4 },
            };
            for (int i = 0; i < strip.Length; i++)
                channels.Add(new JObject
                {
                    ["channel_id"] = i + 1,
                    ["position"] = new JObject { ["x"] = strip[i][0], ["y"] = 0.8, ["z"] = strip[i][1] },
                    ["members"] = new JArray(Member("strip", i)),
                });
            return new JObject { ["id"] = "area", ["channels"] = channels };
        }

        static JObject Member(string rid, int index)
        { return new JObject { ["service"] = new JObject { ["rtype"] = "entertainment", ["rid"] = rid }, ["index"] = index }; }

        static void At(Channel c, double x, double z)
        {
            Assert.Equal(x, c.X, 9);
            Assert.Equal(z, c.Z, 9);
        }

        [Fact]
        public void ChannelsRememberWhichLightTheyBelongTo()
        {
            Channel[] channels = BridgeClient.ParseChannels(Area());
            Assert.Equal("go", channels[0].Light);
            Assert.All(channels.Skip(1), c => Assert.Equal("strip", c.Light));
            Assert.Equal("strip", ZoneMap.StretchToScreen(channels)[3].Light);
        }

        [Fact]
        public void TheStripFillsTheScreenAndTheGoSitsInTheBottomLeftCorner()
        {
            Channel[] placed = ZoneMap.StretchToScreen(BridgeClient.ParseChannels(Area()));
            At(placed[0], -1, -1);                       // the Go, held at the corner
            At(placed[1], -1, -1); At(placed[2], -1, 0); // left side
            At(placed[3], -1, 1); At(placed[4], 0, 1); At(placed[5], 1, 1);   // top
            At(placed[6], 1, 0); At(placed[7], 1, -1);   // right side
            // Depth is untouched.
            Assert.Equal(new[] { 1.0, 0.8, 0.8, 0.8, 0.8, 0.8, 0.8, 0.8 }, placed.Select(c => c.Y));
        }

        [Fact]
        public void EachStripSegmentFollowsItsOwnEdge()
        {
            var map = new ZoneMap(BridgeClient.ParseChannels(Area()), Hc, Vc, ZoneMap.DefaultSigma, true, ZoneMap.FitStretch);
            Func<int, int> strongest = c => map.Weights[c].OrderByDescending(w => w.Weight).First().Index;
            bool Top(int z) => z < Hc;
            bool Right(int z) => z >= Hc && z < Hc + Vc;
            bool Left(int z) => z >= 2 * Hc + Vc;
            Assert.True(Top(strongest(4)) && Top(strongest(5)), "top segments follow the top edge");
            Assert.True(Right(strongest(6)), "right segment follows the right edge");
            Assert.True(Left(strongest(2)), "left segment follows the left edge");
        }

        [Fact]
        public void TheGoBesideTheTvLeavesTheBottomOutAndFollowsTheLowestLeftZone()
        {
            Channel[] channels = BridgeClient.ParseChannels(Area());
            Assert.False(ZoneMap.NeedsBottom(channels, Hc, Vc, ZoneMap.FitStretch));
            var map = new ZoneMap(channels, Hc, Vc, ZoneMap.DefaultSigma, true, ZoneMap.FitStretch, hasBottom: false);
            Assert.Equal(2 * Hc + Vc, map.Weights[0].OrderByDescending(w => w.Weight).First().Index);
        }

        [Fact]
        public void FramedOnAllLightsTheSameRoomPullsTheStripOntoTheBottomEdge()
        {
            // Without light ids every light is the frame, as in the Python
            // reference: the Go widens the box, so the strip's lower-left
            // segment moves inward and its nearest zone is on the bottom edge.
            Channel[] anonymous = BridgeClient.ParseChannels(Area())
                .Select(c => new Channel(c.ChannelId, c.X, c.Y, c.Z)).ToArray();
            Channel lowLeft = ZoneMap.StretchToScreen(anonymous)[1];
            Assert.InRange(lowLeft.X, -0.36, -0.35);
            Assert.True(ZoneMap.NeedsBottom(anonymous, Hc, Vc, ZoneMap.FitStretch));
        }

        [Fact]
        public void AGoOnTheFloorUnderTheTvNeedsTheBottom()
        {
            Channel[] channels = BridgeClient.ParseChannels(Area(goX: 0.0, goZ: -1.0));
            At(ZoneMap.StretchToScreen(channels)[0], 0, -1);
            Assert.True(ZoneMap.NeedsBottom(channels, Hc, Vc, ZoneMap.FitStretch));
        }

        [Fact]
        public void WithoutAMultiSegmentLightAllLightsAreTheFrameAsBefore()
        {
            // Single-channel lights, as the mapping fixtures and the Python reference use.
            var lamps = new[]
            {
                new Channel(0, -0.8, 0.9, 0.6, light: "a"), new Channel(1, 0.4, 0.9, 0.6, light: "b"),
                new Channel(2, -0.8, 0.9, -0.2, light: "c"), new Channel(3, 0.4, 0.9, -0.2),
            };
            Channel[] placed = ZoneMap.StretchToScreen(lamps);
            At(placed[0], -1, 1); At(placed[1], 1, 1); At(placed[2], -1, -1); At(placed[3], 1, -1);
            Assert.Same(lamps, ZoneMap.StretchFrame(lamps));
        }

        [Fact]
        public void ARowOrColumnOfSegmentsIsNotTreatedAsTheScreen()
        {
            // A gradient floor lamp in a corner: one tall column of segments.
            var lampColumn = new[]
            {
                new Channel(0, -0.9, 0.5, -0.6, light: "lamp"), new Channel(1, -0.9, 0.5, 0.0, light: "lamp"),
                new Channel(2, -0.9, 0.5, 0.6, light: "lamp"),
                new Channel(3, 0.2, 0.9, 0.4, light: "bar"), new Channel(4, 0.6, 0.9, 0.4, light: "other"),
            };
            Assert.Same(lampColumn, ZoneMap.StretchFrame(lampColumn));
            // A light tube under the TV: one flat row.
            var tubeRow = new[]
            {
                new Channel(0, -0.5, 0.9, -0.3, light: "tube"), new Channel(1, 0.0, 0.9, -0.3, light: "tube"),
                new Channel(2, 0.5, 0.9, -0.3, light: "tube"), new Channel(3, -0.9, 0.9, 0.6, light: "go"),
            };
            Assert.Same(tubeRow, ZoneMap.StretchFrame(tubeRow));
            // The strip around the TV does trace one.
            Channel[] room = BridgeClient.ParseChannels(Area());
            Assert.Equal(7, ZoneMap.StretchFrame(room).Count);
        }

        [Fact]
        public void GradientFloorLampsEitherSideAreNotTheScreenTogether()
        {
            // Two columns of segments span the width and height between them,
            // but neither traces a screen, so all lights stay the frame.
            var lamps = new[]
            {
                new Channel(0, -0.7, 0.9, -0.6, light: "left"), new Channel(1, -0.7, 0.9, 0.0, light: "left"),
                new Channel(2, -0.7, 0.9, 0.6, light: "left"),
                new Channel(3, 0.7, 0.9, -0.6, light: "right"), new Channel(4, 0.7, 0.9, 0.0, light: "right"),
                new Channel(5, 0.7, 0.9, 0.6, light: "right"),
                new Channel(6, 1.0, 0.9, 1.0, light: "go"),
            };
            Assert.Same(lamps, ZoneMap.StretchFrame(lamps));
            At(ZoneMap.StretchToScreen(lamps)[2], -1, 0.5);   // the left lamp's top, not pulled to the corner
        }

        [Fact]
        public void ALightTubeElsewhereDoesNotJoinTheStripsFrame()
        {
            // A gradient light tube on a low shelf to the left of the TV.
            Channel[] room = BridgeClient.ParseChannels(Area())
                .Concat(new[] { -0.95, -0.75, -0.55 }.Select((x, i) => new Channel(8 + i, x, 0.9, -0.8, light: "tube")))
                .ToArray();
            Assert.All(ZoneMap.StretchFrame(room), c => Assert.Equal("strip", c.Light));
            Channel[] placed = ZoneMap.StretchToScreen(room);
            At(placed[1], -1, -1); At(placed[5], 1, 1);   // the strip still fills the screen
            Assert.All(placed.Skip(8), c => At(c, -1, -1));   // the tube is held at the corner
        }
    }
}

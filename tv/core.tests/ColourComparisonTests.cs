using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Newtonsoft.Json.Linq;
using TizenHueSync.Core;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    [Collection(SamplerState.Name)]
    public class ColourComparisonTests
    {
        internal static ColourPalette Palette(params (byte r, byte g, byte b, int count)[] groups)
        {
            var builder = new ColourPalette.Builder();
            foreach (var p in groups) for (int i = 0; i < p.count; i++) builder.Add(p.r, p.g, p.b);
            return builder.Build();
        }
        static readonly ColourPalette Red = Palette((255, 0, 0, 1));
        static readonly ColourPalette Blue = Palette((0, 0, 255, 1));
        static readonly ColourPalette Black = Palette((0, 0, 0, 1));
        static readonly Channel[] OneLight = { new Channel(0, 0, 1, 1) };
        static JObject CaptureOracle => JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "capture-average.json")));

        static EdgeFrame Frame(FrameMailbox mailbox, ColourPalette palette, double at)
        {
            mailbox.Publish(1, 1, Enumerable.Repeat((byte)90, 12).ToArray(), at,
                palettes: Enumerable.Repeat(palette, 4).ToArray());
            return mailbox.Latest;
        }

        [Fact]
        public void AverageCaptureMatchesActual705SamplerWithAndWithoutPaletteCollection()
        {
            var oracle = CaptureOracle;
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            Type sampler = typeof(HueSyncProbe.Sampler);
            foreach (JToken fixture in oracle["cases"])
                foreach (bool collect in new[] { false, true })
                {
                    int hc = (int)fixture["hc"], vc = (int)fixture["vc"];
                    var rgb = new byte[(hc + vc) * 6];
                    var palettes = collect ? new ColourPalette[(hc + vc) * 2] : null;
                    sampler.GetMethod("ResetTemporalState", flags).Invoke(null, new object[] { (hc + vc) * 2 });
                    var raw = (byte[])sampler.GetMethod("BuildFrame", flags).Invoke(null, new object[] {
                        Convert.FromBase64String((string)fixture["y"]), Convert.FromBase64String((string)fixture["uv"]),
                        (int)fixture["w"], (int)fixture["h"], (int)fixture["top"], (int)fixture["bottom"], hc, vc, rgb, palettes });
                    Assert.Equal((string)fixture["rgb"], Convert.ToHexString(rgb).ToLowerInvariant());
                    Assert.Equal(rgb, raw); // first response is unsmoothed; both derive from the identical capture
                    if (collect) Assert.All(palettes, p => Assert.True(p.TotalWeight > 0));
                }
        }

        [Fact]
        public void SharedGamutProjectionMatchesActual705Sampler()
        {
            foreach (var fixture in CaptureOracle["gamut"])
            {
                var input = fixture["input"].Select(v => (double)v).ToArray();
                var expected = fixture["output"].Select(v => (double)v).ToArray();
                var actual = HueGamut.Map(new LinearRgb(input[0], input[1], input[2]));
                Assert.Equal(expected[0], actual.R, 12);
                Assert.Equal(expected[1], actual.G, 12);
                Assert.Equal(expected[2], actual.B, 12);
            }
        }

        [Fact]
        public void CompetingRedAndBluePixelsSelectARedGroupInsteadOfPurple()
        {
            using var mailbox = new FrameMailbox();
            var map = new DominantColourMap(new ZoneMap(OneLight, 1, 1));
            var colour = map.Apply(Frame(mailbox, Palette((255, 0, 0, 60), (0, 0, 255, 40)), 0))[0];
            Assert.True(colour[0] > .6);
            Assert.True(colour[2] < .15); // hue retained, not the red/blue mean
            Assert.True(colour[0] < 1); // scene brightness caps a selected bright group
        }

        [Fact]
        public void DifferentLightsChooseTheirOwnRegion()
        {
            using var mailbox = new FrameMailbox();
            var channels = new[] { new Channel(0, 0, 1, 1), new Channel(1, 0, 1, -1) };
            mailbox.Publish(1, 1, new byte[12], 0, palettes: new[] { Red, Black, Blue, Black });
            var result = new DominantColourMap(new ZoneMap(channels, 1, 1, sigma: .25)).Apply(mailbox.Latest);
            var expectedRed = CaptureOracle["gamut"][1]["output"].Select(v => Colour.LinearToSrgb((double)v)).ToArray();
            var expectedBlue = CaptureOracle["gamut"][3]["output"].Select(v => Colour.LinearToSrgb((double)v)).ToArray();
            // The unchanged gamut projection gives blue some red. Compare with
            // the actual baseline projection instead of assuming ideal RGB primaries.
            for (int i = 0; i < 3; i++)
            {
                Assert.Equal(expectedRed[i], result[0][i], 10);
                Assert.Equal(expectedBlue[i], result[1][i], 10);
            }
        }

        [Fact]
        public void NearTiesStayStableButANewSceneRespondsOnItsFirstCapture()
        {
            using var mailbox = new FrameMailbox();
            var map = new DominantColourMap(new ZoneMap(OneLight, 1, 1));
            map.Apply(Frame(mailbox, Palette((255, 0, 0, 51), (0, 0, 255, 49)), 0));
            for (int i = 1; i <= 20; i++)
            {
                int red = i % 2 == 0 ? 51 : 49;
                double[] colour = map.Apply(Frame(mailbox, Palette((255, 0, 0, red), (0, 0, 255, 100-red)), i * .07))[0];
                Assert.True(colour[0] > colour[2] * 4);
            }
            var changed = map.Apply(Frame(mailbox, Blue, 1.47))[0];
            Assert.True(changed[2] > changed[0]);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(8)]
        [InlineData(90)]
        [InlineData(255)]
        public void NeutralAndDarkScenesStayNeutral(int level)
        {
            using var mailbox = new FrameMailbox();
            var map = new DominantColourMap(new ZoneMap(OneLight, 1, 1));
            byte value = (byte)level;
            var colour = map.Apply(Frame(mailbox, Palette((value, value, value, 1)), 0))[0];
            Assert.Equal(value / 255.0, colour[0], 10);
            Assert.Equal(colour[0], colour[1], 10);
            Assert.Equal(colour[0], colour[2], 10);
        }

        [Fact]
        public void ASingleBrightPixelCannotTakeOverABlackPicture()
        {
            using var mailbox = new FrameMailbox();
            var colour = new DominantColourMap(new ZoneMap(OneLight, 1, 1))
                .Apply(Frame(mailbox, Palette((0, 0, 0, 999), (255, 0, 0, 1)), 0))[0];
            Assert.All(colour, c => Assert.Equal(0, c));
        }

        [Fact]
        public void SimilarRedsAcrossTheHueSeamBeatACompetingBlueGroup()
        {
            using var mailbox = new FrameMailbox();
            var colour = new DominantColourMap(new ZoneMap(OneLight, 1, 1))
                .Apply(Frame(mailbox, Palette((255, 0, 30, 30), (255, 30, 0, 30), (0, 0, 255, 40)), 0))[0];
            Assert.True(colour[0] > colour[2] * 4);
        }

        [Fact]
        public void KeepalivesDoNotAdvanceColourSelectionAndIdleGainStillFadesToBlack()
        {
            using var mailbox = new FrameMailbox();
            var map = new DominantColourMap(new ZoneMap(OneLight, 1, 1));
            map.Apply(Frame(mailbox, Red, 0));
            var frame = Frame(mailbox, Blue, .07);
            var first = map.Apply(frame)[0];
            Assert.Equal(first, map.Apply(frame)[0]);
            var faded = map.Apply(frame, .5)[0];
            for (int i = 0; i < 3; i++) Assert.Equal(Colour.SrgbToLinear(first[i]) * .5, Colour.SrgbToLinear(faded[i]), 10);
            Assert.All(map.Apply(frame, 0)[0], c => Assert.Equal(0, c));
        }

        [Fact]
        public void ALongCaptureGapResetsThePreviousHue()
        {
            using var mailbox = new FrameMailbox();
            var map = new DominantColourMap(new ZoneMap(OneLight, 1, 1));
            map.Apply(Frame(mailbox, Red, 0));
            var result = map.Apply(Frame(mailbox, Blue, 10))[0];
            var cold = new DominantColourMap(new ZoneMap(OneLight, 1, 1)).Apply(mailbox.Latest)[0];
            Assert.Equal(cold, result);
        }

        [Fact]
        public void PaletteSnapshotsCannotBeMutatedAndRepairUsesTheSameNeighbourAsRgb()
        {
            var builder = new ColourPalette.Builder();
            builder.Add(255, 0, 0);
            var red = builder.Build();
            builder.Add(0, 0, 255);
            using var mailbox = new FrameMailbox();
            var palettes = new[] { red, Blue, Black, Blue };
            mailbox.Publish(1, 1, new byte[] { 255,0,0, 0,135,0, 0,0,0, 0,0,255 }, 0, palettes: palettes);
            palettes[0] = Blue;
            Assert.Same(red, mailbox.Latest.Palettes[0]);
            Assert.Same(red, mailbox.Latest.Palettes[1]);
            Assert.Equal(0, red.Bins[16 * 4]); // builder's later blue did not enter snapshot
            Assert.Equal(1, mailbox.RepairedZones);
        }

        [Fact]
        public void ColourChoicePersistsAcrossRestartAndReprovisioning()
        {
            string saved = null;
            var store = new ConfigurationStore(() => saved, s => saved = s);
            var cfg = NativeOracle.Config();
            Assert.Equal(ColourModes.Average, cfg.Tv.ColourMode);
            string Seed() => new JObject { ["provisioning_id"] = Guid.NewGuid().ToString(),
                ["configuration"] = JObject.Parse(cfg.Serialize()) }.ToString();
            var initial = store.Load(Seed());
            initial.Tv.ColourMode = ColourModes.Dominant;
            store.Save(initial);
            Assert.Equal(ColourModes.Dominant, new ConfigurationStore(() => saved, s => saved = s).Load().Tv.ColourMode);
            Assert.Equal(ColourModes.Dominant, store.Load(Seed()).Tv.ColourMode);
        }

        [Fact]
        public void OldRepliesCannotUndoAQuickColourChoiceBeforeBackOrRetry()
        {
            var choice = new PanelColourChoice();
            var request = new Dictionary<string, string>();
            choice.ReadStatus(ColourModes.Dominant);
            choice.WriteRequest(request.Add);
            Assert.Empty(request); // opening the panel must not change the saved mode
            choice.Select(ColourModes.Average);
            choice.ReadStatus(ColourModes.Dominant); // delayed poll reply
            choice.WriteRequest(request.Add);
            Assert.Equal(ColourModes.Average, request["colour_mode"]);
            Assert.Equal(ColourModes.Average, choice.Selected);
            request.Clear();
            choice.ReadStatus(ColourModes.Average);
            choice.WriteRequest(request.Add);
            Assert.Empty(request);
            Assert.DoesNotContain("applying", choice.Label);
            choice.ReadStatus(ColourModes.Dominant);
            Assert.Equal(ColourModes.Dominant, choice.Selected);
            choice.WriteRequest(request.Add);
            Assert.Empty(request);
        }
    }
}

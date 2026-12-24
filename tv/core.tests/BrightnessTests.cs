using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using TizenHueSync.Core;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    /// <summary>
    /// The brightness levels are TV behaviour with no Python counterpart, so
    /// these tests state the contract directly: Standard changes nothing, Dim
    /// scales linear light, and the brighter levels lift dark colours by a
    /// bounded factor without clipping or changing hue. Expected values are
    /// worked out here from the documented formula, not by calling the code
    /// under test.
    /// </summary>
    public class BrightnessTests
    {
        private static readonly Channel[] OneLight = { new Channel(0, 0, 1, 0) };
        private static readonly string[] Lifted = { BrightnessLevels.Bright, BrightnessLevels.Brighter, BrightnessLevels.Brightest };
        private static byte[] Solid(byte value) { return Enumerable.Repeat(value, 12).ToArray(); }

        // Independent copies of the sRGB transfer functions and the lift.
        private static double ToLinear(double v) { return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        private static double ToSrgb(double v) { return v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055; }
        private static double LiftedPeak(double peak, double lift) { return peak * lift / (1 + (lift - 1) * peak); }
        private static int Wire(double linear) { return (int)(ToSrgb(Math.Min(1, linear)) * 65535.0 + 0.5); }

        private static int[] Rgb16(RecordingDtls transport, int index)
        {
            string message = (string)transport.Sends[index]["message"];
            return Enumerable.Range(0, 3).Select(k => Convert.ToInt32(message.Substring(106 + k * 4, 4), 16)).ToArray();
        }

        [Fact]
        public void FiveLevelsAreOfferedDimmestFirstAndStandardIsTheDefault()
        {
            Assert.Equal(new[] { "dim", "standard", "bright", "brighter", "brightest" }, BrightnessLevels.All);
            Assert.Equal(BrightnessLevels.Standard, BrightnessLevels.Default);
            Assert.All(BrightnessLevels.All, level => Assert.True(BrightnessLevels.IsValid(level)));
            Assert.Equal(BrightnessLevels.All.Length, BrightnessLevels.All.Select(BrightnessLevels.Label).Distinct().Count());
            foreach (string invalid in new[] { null, "", "Standard", "max", "100" }) Assert.False(BrightnessLevels.IsValid(invalid));
            // A caller cannot reorder or replace the levels for everyone else.
            BrightnessLevels.All[0] = "changed";
            Assert.Equal(BrightnessLevels.Dim, BrightnessLevels.All[0]);
        }

        [Fact]
        public void StandardIsExactlyTheMeasuredColour()
        {
            Assert.Equal(1.0, BrightnessLevels.Scale(BrightnessLevels.Standard));
            Assert.Equal(1.0, BrightnessLevels.Lift(BrightnessLevels.Standard));
            var random = new Random(7);
            for (int i = 0; i < 2000; i++)
            {
                double r = random.NextDouble(), g = random.NextDouble(), b = random.NextDouble();
                double r2 = r, g2 = g, b2 = b;
                BrightnessLevels.Apply(ref r2, ref g2, ref b2, 1.0, 1.0);
                // Bit-for-bit: this is what keeps the Python packet fixtures valid.
                Assert.Equal(BitConverter.DoubleToInt64Bits(r), BitConverter.DoubleToInt64Bits(r2));
                Assert.Equal(BitConverter.DoubleToInt64Bits(g), BitConverter.DoubleToInt64Bits(g2));
                Assert.Equal(BitConverter.DoubleToInt64Bits(b), BitConverter.DoubleToInt64Bits(b2));
            }
        }

        [Fact]
        public void EachLevelIsBrighterThanTheOneBeforeForAnyColourBelowFull()
        {
            foreach (double peak in new[] { .001, .01, .05, .2, .5, .9 })
            {
                double previous = -1;
                foreach (string level in BrightnessLevels.All)
                {
                    double r = peak, g = peak * .5, b = peak * .25;
                    BrightnessLevels.Apply(ref r, ref g, ref b, BrightnessLevels.Scale(level), BrightnessLevels.Lift(level));
                    Assert.True(r > previous, level + " at " + peak);
                    previous = r;
                }
            }
            Assert.True(BrightnessLevels.Scale(BrightnessLevels.Dim) < 1);
            Assert.All(Lifted, level => Assert.Equal(1.0, BrightnessLevels.Scale(level)));
            Assert.All(new[] { BrightnessLevels.Dim, BrightnessLevels.Standard }, level => Assert.Equal(1.0, BrightnessLevels.Lift(level)));
        }

        [Fact]
        public void ALiftKeepsHueAndSaturationNeverClipsAndNeverDarkens()
        {
            // Colours nearly black lose their colour first; they have their own tests below.
            double ceiling = ToLinear(BrightnessLevels.DarkCeilingLevel / 255.0);
            var random = new Random(11);
            foreach (string level in Lifted)
            {
                double lift = BrightnessLevels.Lift(level);
                for (int i = 0; i < 2000; i++)
                {
                    // Squaring favours the dark colours the lift acts on most.
                    double r = Math.Pow(random.NextDouble(), 2), g = Math.Pow(random.NextDouble(), 2), b = Math.Pow(random.NextDouble(), 2);
                    double peak = Math.Max(r, Math.Max(g, b));
                    if (peak < ceiling) continue;
                    double r2 = r, g2 = g, b2 = b;
                    BrightnessLevels.Apply(ref r2, ref g2, ref b2, 1.0, lift);
                    double peak2 = Math.Max(r2, Math.Max(g2, b2));
                    Assert.Equal(LiftedPeak(peak, lift), peak2, 12);
                    Assert.InRange(peak2, peak, 1.0);
                    Assert.True(peak2 <= peak * lift * (1 + 1e-12));
                    // One factor for all three components: the ratios survive.
                    Assert.Equal(r / peak, r2 / peak2, 12);
                    Assert.Equal(g / peak, g2 / peak2, 12);
                    Assert.Equal(b / peak, b2 / peak2, 12);
                }
            }
        }

        [Theory]
        [InlineData(BrightnessLevels.Bright)]
        [InlineData(BrightnessLevels.Brighter)]
        [InlineData(BrightnessLevels.Brightest)]
        public void ALiftIsStrongestInTheDarkFadesOutTowardFullAndLeavesBlackBlack(string level)
        {
            double lift = BrightnessLevels.Lift(level);
            Assert.True(lift > 1);
            Assert.Equal(0.0, BrightnessLevels.Curve(0, lift));
            Assert.Equal(1.0, BrightnessLevels.Curve(1, lift), 12);
            // Near black the factor approaches the level's limit without passing it.
            Assert.InRange(BrightnessLevels.Curve(1e-6, lift) / 1e-6, lift * .999, lift);
            double previous = 0, previousFactor = double.MaxValue;
            for (int i = 1; i <= 1000; i++)
            {
                double peak = i / 1000.0, lifted = BrightnessLevels.Curve(peak, lift);
                Assert.True(lifted > previous);                       // never reverses the picture's order
                Assert.True(lifted / peak <= previousFactor + 1e-12); // the lift only eases off
                previous = lifted; previousFactor = lifted / peak;
            }
            double r = 0, g = 0, b = 0;
            BrightnessLevels.Apply(ref r, ref g, ref b, 1.0, lift);
            Assert.Equal(new[] { 0.0, 0.0, 0.0 }, new[] { r, g, b });
        }

        private static double Y(double r, double g, double b) { return .283881 * r + .668433 * g + .047685 * b; }
        private static double Saturation(double r, double g, double b)
        {
            double hi = Math.Max(r, Math.Max(g, b)), lo = Math.Min(r, Math.Min(g, b));
            return hi > 0 ? (hi - lo) / hi : 0;
        }

        [Fact]
        public void ANearlyBlackColourIsGreyBeforeALiftAndKeepsItsLuminance()
        {
            Assert.Equal(3.0, BrightnessLevels.DarkFloorLevel);
            Assert.Equal(20.0, BrightnessLevels.DarkCeilingLevel);
            foreach (double level in new[] { .5, 1.0, 2.0, 3.0 })
            {
                double peak = ToLinear(level / 255.0);
                double r = peak, g = peak * .35, b = peak * .02, y = Y(r, g, b);
                BrightnessLevels.FadeDarkColour(ref r, ref g, ref b);
                Assert.Equal(y, r, 15); Assert.Equal(y, g, 15); Assert.Equal(y, b, 15);
            }
        }

        [Fact]
        public void ColourReturnsEvenlyBetweenTheFloorAndTheCeilingAndIsUntouchedAbove()
        {
            double previous = -1;
            for (double level = 3; level <= 20; level += .5)
            {
                double peak = ToLinear(level / 255.0);
                double r = peak, g = peak * .35, b = peak * .02, y = Y(r, g, b);
                double r2 = r, g2 = g, b2 = b;
                BrightnessLevels.FadeDarkColour(ref r2, ref g2, ref b2);
                double keep = (level - 3) / 17;
                Assert.Equal(y + (r - y) * keep, r2, 12);
                Assert.Equal(y + (g - y) * keep, g2, 12);
                Assert.Equal(y + (b - y) * keep, b2, 12);
                // The luminance weights, shared with the gamut mapping, sum to
                // 0.999999, so a grey's luminance is that share of the original's.
                Assert.InRange(Y(r2, g2, b2) / y, 1 - 1.5e-6, 1 + 1e-12);
                double saturation = Saturation(r2, g2, b2);
                Assert.True(saturation >= previous - 1e-9, "level " + level);   // no step anywhere, including at the ceiling
                previous = saturation;
            }
            Assert.Equal(Saturation(1, .35, .02), previous, 6);
            var random = new Random(13);
            double ceiling = ToLinear(20.0 / 255.0);
            for (int i = 0; i < 2000; i++)
            {
                double r = random.NextDouble(), g = random.NextDouble(), b = random.NextDouble();
                if (Math.Max(r, Math.Max(g, b)) < ceiling * 1.0000001) continue;
                double r2 = r, g2 = g, b2 = b;
                BrightnessLevels.FadeDarkColour(ref r2, ref g2, ref b2);
                Assert.Equal(BitConverter.DoubleToInt64Bits(r), BitConverter.DoubleToInt64Bits(r2));
                Assert.Equal(BitConverter.DoubleToInt64Bits(g), BitConverter.DoubleToInt64Bits(g2));
                Assert.Equal(BitConverter.DoubleToInt64Bits(b), BitConverter.DoubleToInt64Bits(b2));
            }
        }

        [Theory]
        [InlineData(BrightnessLevels.Bright)]
        [InlineData(BrightnessLevels.Brighter)]
        [InlineData(BrightnessLevels.Brightest)]
        public void ALiftedNearlyBlackColourIsNeverDarkerThanMeasuredAndNeverMoreColourful(string level)
        {
            double lift = BrightnessLevels.Lift(level);
            var random = new Random(17);
            double ceiling = ToLinear(20.0 / 255.0);
            for (int i = 0; i < 2000; i++)
            {
                double r = random.NextDouble() * ceiling, g = random.NextDouble() * ceiling, b = random.NextDouble() * ceiling;
                double r2 = r, g2 = g, b2 = b;
                BrightnessLevels.Apply(ref r2, ref g2, ref b2, 1.0, lift);
                Assert.True(Y(r2, g2, b2) >= Y(r, g, b) * (1 - 1e-12));
                Assert.True(Saturation(r2, g2, b2) <= Saturation(r, g, b) + 1e-12);
            }
        }

        [Fact]
        public void DimAndStandardDoNotFadeDarkColours()
        {
            double r = .002, g = .0007, b = .00004;
            BrightnessLevels.Apply(ref r, ref g, ref b, BrightnessLevels.Scale(BrightnessLevels.Dim), BrightnessLevels.Lift(BrightnessLevels.Dim));
            Assert.Equal(new[] { .001, .00035, .00002 }, new[] { r, g, b });
        }

        /// <summary>
        /// The picture in issue 6: a black sidebar with one small orange icon.
        /// Dominant gives such a region the icon's hue at the region's mean
        /// luminance, so the colour's strongest component is about the share of
        /// the region the icon covers. What Bright then sends is worked out
        /// here for several shares. The icon's actual share on that TV is not
        /// known, so this shows what the floor does, not that it settles the report.
        /// </summary>
        [Theory]
        [InlineData(.0005, 1.00)]   // level 2: grey
        [InlineData(.0030, .40)]    // level 10: most of the colour gone
        [InlineData(.0050, .15)]    // level 16
        [InlineData(.0100, 0.0)]    // level 25: above the ceiling, unchanged
        public void ASmallOrangeAccentInABlackRegionLosesColourUnderALiftOnlyWhileItIsNearlyBlack(double share, double leastLost)
        {
            double r = share, g = share * .35, b = share * .02, before = Saturation(r, g, b);
            BrightnessLevels.Apply(ref r, ref g, ref b, 1.0, BrightnessLevels.Lift(BrightnessLevels.Bright));
            double lost = 1 - Saturation(r, g, b) / before;
            if (leastLost == 0) Assert.Equal(0.0, lost, 12);
            else Assert.True(lost >= leastLost, "lost " + lost);
        }

        [Fact]
        public void TheScaleFollowsTheLiftSoAFadeStillEndsAtBlack()
        {
            double r = .02, g = .01, b = .005;
            BrightnessLevels.Apply(ref r, ref g, ref b, 0.0, BrightnessLevels.Lift(BrightnessLevels.Brightest));
            Assert.Equal(new[] { 0.0, 0.0, 0.0 }, new[] { r, g, b });
            r = .02; g = .01; b = .005;
            BrightnessLevels.Apply(ref r, ref g, ref b, 0.5, 4.0);
            Assert.Equal(LiftedPeak(.02, 4) * .5, r, 15);
        }

        [Fact]
        public void EveryMappingPathAppliesTheSameLiftToItsOwnStandardResult()
        {
            byte[][] zones = { new byte[] { 40, 20, 10 }, new byte[] { 10, 60, 30 }, new byte[] { 5, 5, 90 }, new byte[] { 0, 0, 0 } };
            var map = new ZoneMap(new[] { new Channel(0, -.5, 1, .5), new Channel(1, .5, 1, -.5) }, 1, 1);
            using var mailbox = new FrameMailbox();
            mailbox.Publish(1, 1, zones.SelectMany(z => z).ToArray(), 0, repair: false,
                palettes: zones.Select(z => ColourComparisonTests.Palette((z[0], z[1], z[2], 1))).ToArray());
            foreach (string level in BrightnessLevels.All)
            {
                double scale = BrightnessLevels.Scale(level), lift = BrightnessLevels.Lift(level);
                var averageStandard = map.Apply(zones);
                var average = map.Apply(zones, scale, lift);
                var dominantStandard = new DominantColourMap(map).Apply(mailbox.Latest);
                var dominant = new DominantColourMap(map).Apply(mailbox.Latest, scale, true, lift);
                var clockedStandard = new OutputColourResponse().Apply(averageStandard, true, 0, 1);
                var clocked = new OutputColourResponse().Apply(averageStandard, true, 0, scale, lift);
                foreach (var pair in new[] { (averageStandard, average), (dominantStandard, dominant), (clockedStandard, clocked) })
                    for (int c = 0; c < 2; c++)
                    {
                        double[] linear = pair.Item1[c].Select(ToLinear).ToArray();
                        double peak = linear.Max(), factor = peak > 0 ? LiftedPeak(peak, lift) / peak * scale : scale;
                        for (int k = 0; k < 3; k++)
                            Assert.Equal(ToSrgb(linear[k] * factor), pair.Item2[c][k], 9);
                    }
            }
        }

        [Fact]
        public void ALiftChangesOnlyWhatIsReturnedNeverTheSmoothingState()
        {
            // Two followers and two selectors see the same captures. One is read
            // lifted throughout; reading it unlifted at the end must match the other.
            double[][] Target(double v) { return new[] { new[] { v, v * .6, v * .2 } }; }
            var plain = new OutputColourResponse(); var lifted = new OutputColourResponse();
            double[][] a = null, b = null;
            for (int tick = 0; tick < 40; tick++)
            {
                double now = tick * .04; bool fresh = tick % 3 == 0;
                double[][] target = Target(.05 + .9 * ((tick / 9) % 2));
                a = plain.Apply(target, fresh, now, 1);
                b = lifted.Apply(target, fresh, now, 1, tick < 39 ? 25 : 1);
            }
            Assert.Equal(a[0], b[0]);

            using var mailbox = new FrameMailbox();
            var map = new ZoneMap(OneLight, 1, 1);
            var first = new DominantColourMap(map); var second = new DominantColourMap(map);
            double[] x = null, y = null;
            for (int i = 0; i < 12; i++)
            {
                mailbox.Publish(1, 1, Solid(90), i * .07, palettes: Enumerable.Repeat(
                    ColourComparisonTests.Palette(((byte)(20 + i * 15), 10, (byte)(200 - i * 15), 1)), 4).ToArray());
                x = first.Apply(mailbox.Latest)[0];
                y = second.Apply(mailbox.Latest, 1, true, i < 11 ? 10 : 1)[0];
            }
            Assert.Equal(x, y);
        }

        [Theory]
        [InlineData(ResponseModes.Current)]
        [InlineData(ResponseModes.Direct)]
        [InlineData(ResponseModes.OutputClocked)]
        [InlineData(ResponseModes.Fast)]
        public void ALevelChosenDuringAStreamAppliesToLaterPacketsInEveryResponseMode(string mode)
        {
            using var frames = new FrameMailbox();
            var clock = new VirtualClock();
            var control = new StreamControl(true, responseMode: mode);
            Assert.Equal(BrightnessLevels.Standard, control.Brightness);
            // A steady dark-orange picture; fresh captures keep the idle fade away.
            byte[] picture = Enumerable.Range(0, 4).SelectMany(_ => new byte[] { 90, 45, 10 }).ToArray();
            for (int i = 0; i < 12; i++)
            {
                double at = i * .07;
                clock.At(at, () => frames.Publish(1, 1, picture, at, false, rawRgb: picture));
            }
            clock.At(.3, () => { control.SetBrightness(BrightnessLevels.Bright); frames.Wake(); });
            clock.At(.55, () => { control.SetBrightness(BrightnessLevels.Dim); frames.Wake(); });
            clock.Advance(0);
            var transport = new RecordingDtls(clock);
            transport.AfterSend = () => { if (clock.Now >= .75) control.SetEnabled(false); };
            var cfg = NativeOracle.Config();
            new SenderLoop(clock).Run(transport, frames, OneLight, cfg.Area.Id, cfg.Output, control, CancellationToken.None);

            double[] linear = { ToLinear(90 / 255.0), ToLinear(45 / 255.0), ToLinear(10 / 255.0) };
            double bright = LiftedPeak(linear[0], 4) / linear[0];
            int seen = 0;
            for (int i = 0; i < transport.Sends.Count; i++)
            {
                double at = (double)transport.Sends[i]["at"];
                double factor = at < .3 ? 1 : at < .55 ? bright : .5;
                if (at >= .3) seen |= at < .55 ? 1 : 2;
                int[] sent = Rgb16(transport, i);
                for (int k = 0; k < 3; k++) Assert.InRange(sent[k], Wire(linear[k] * factor) - 1, Wire(linear[k] * factor) + 1);
            }
            Assert.Equal(3, seen); // packets were sent at both later levels
            Assert.Equal(new[] { 90 * 257, 45 * 257, 10 * 257 }, Rgb16(transport, 0));
        }

        [Fact]
        public void AControlWithNoChoiceSendsTheSameBytesAsStandard()
        {
            string[] Run(StreamControl control)
            {
                using var frames = new FrameMailbox();
                var clock = new VirtualClock();
                for (int i = 0; i < 8; i++)
                {
                    double at = i * .07; byte value = (byte)(20 + i * 30);
                    clock.At(at, () => frames.Publish(1, 1, Solid(value), at, false, rawRgb: Solid((byte)(value + 5))));
                }
                clock.Advance(0);
                var transport = new RecordingDtls(clock);
                transport.AfterSend = () => { if (clock.Now >= .6) control.SetEnabled(false); };
                var cfg = NativeOracle.Config();
                new SenderLoop(clock).Run(transport, frames, OneLight, cfg.Area.Id, cfg.Output, control, CancellationToken.None);
                return transport.Sends.Select(s => (string)s["message"]).ToArray();
            }
            foreach (string mode in new[] { ResponseModes.Current, ResponseModes.OutputClocked })
            {
                string[] unchosen = Run(new StreamControl(true, responseMode: mode));
                Assert.True(unchosen.Length > 5);
                Assert.Equal(unchosen, Run(new StreamControl(true, responseMode: mode, brightness: BrightnessLevels.Standard)));
                Assert.NotEqual(unchosen, Run(new StreamControl(true, responseMode: mode, brightness: BrightnessLevels.Brightest)));
            }
        }

        [Fact]
        public void TheBrightestLevelStillFadesToBlackWhenThePictureStops()
        {
            using var frames = new FrameMailbox();
            var clock = new VirtualClock();
            var control = new StreamControl(true, brightness: BrightnessLevels.Brightest);
            frames.Publish(1, 1, Solid(40), 0, false);
            var transport = new RecordingDtls(clock);
            transport.AfterSend = () => { if (clock.Now >= 4.3) control.SetEnabled(false); };
            var cfg = NativeOracle.Config();
            Assert.Equal(3, cfg.Output.IdleAfterSeconds); Assert.Equal(1000, cfg.Output.IdleFadeMs);
            new SenderLoop(clock).Run(transport, frames, OneLight, cfg.Area.Id, cfg.Output, control, CancellationToken.None);

            double lifted = LiftedPeak(ToLinear(40 / 255.0), BrightnessLevels.Lift(BrightnessLevels.Brightest));
            Assert.True(lifted > 10 * ToLinear(40 / 255.0)); // a dark picture, strongly lifted
            bool sawHalf = false;
            for (int i = 0; i < transport.Sends.Count; i++)
            {
                double at = (double)transport.Sends[i]["at"], fade = at <= 3 ? 1 : at >= 4 ? 0 : 1 - (at - 3);
                int expected = Wire(lifted * fade);
                Assert.InRange(Rgb16(transport, i)[0], expected - 1, expected + 1);
                sawHalf |= fade > .4 && fade < .6;
            }
            Assert.True(sawHalf);
            Assert.Equal(new[] { 0, 0, 0 }, Rgb16(transport, transport.Sends.Count - 1));
        }

        [Fact]
        public void SavedSettingsFromBeforeTheLevelsExistedLoadAsStandard()
        {
            JObject json = JObject.Parse(NativeOracle.Config().Serialize());
            Assert.Equal("standard", (string)json["tv"]["brightness"]);
            ((JObject)json["tv"]).Remove("brightness");
            var loaded = SyncConfiguration.Parse(json.ToString());
            Assert.Equal(BrightnessLevels.Standard, loaded.Tv.Brightness);
            // The Python master scale is a separate, older setting and keeps its key.
            Assert.Equal(1.0, (double)json["output"]["brightness"]);
        }

        [Theory]
        [InlineData("blinding")]
        [InlineData("")]
        [InlineData("Bright")]
        [InlineData(null)]
        public void ALevelThisVersionDoesNotKnowLoadsAsStandardInsteadOfInvalidatingThePairing(string value)
        {
            // For example a name saved by a later version, then a downgrade. The
            // pairing must stay loadable: a TV that cannot load it cannot reset it.
            JObject json = JObject.Parse(NativeOracle.Config().Serialize());
            json["tv"]["brightness"] = value;
            var loaded = SyncConfiguration.Parse(json.ToString());
            Assert.Equal(BrightnessLevels.Standard, loaded.Tv.Brightness);
            Assert.Equal("standard", (string)JObject.Parse(loaded.Serialize())["tv"]["brightness"]);
            using var frames = new FrameMailbox();
            Assert.Equal(BrightnessLevels.Standard, new NativeSyncService(loaded, frames, _ => { }).Control.Brightness);

            var record = new PairingRecord();
            JObject saved = JObject.FromObject(record);
            saved["Configuration"]["tv"]["brightness"] = value;
            string stored = saved.ToString();
            Assert.Equal(BrightnessLevels.Standard, new PairingStore(() => stored, s => stored = s).Load().Configuration.Tv.Brightness);

            // A request from the menu is still checked: nothing unknown is ever applied.
            Assert.Throws<ConfigurationException>(() => new StreamControl(true, brightness: value));
            var control = new StreamControl(true);
            Assert.Throws<ConfigurationException>(() => control.SetBrightness(value));
            Assert.Equal(BrightnessLevels.Standard, control.Brightness);
        }

        [Fact]
        public void TheChoiceIsLiveSavedAndSurvivesRestartAndReprovisioning()
        {
            string saved = null; bool fail = false; int saves = 0;
            using var frames = new FrameMailbox();
            var service = new NativeSyncService(NativeOracle.Config(), frames, c =>
            {
                if (fail) throw new InvalidOperationException("synthetic storage failure");
                saved = c.Serialize(); saves++;
            });
            service.SetBrightness(BrightnessLevels.Brighter);
            Assert.Equal(BrightnessLevels.Brighter, service.Control.Brightness); // the sender reads this per packet
            Assert.Equal(BrightnessLevels.Brighter, SyncConfiguration.Parse(saved).Tv.Brightness);
            Assert.Equal("", service.SettingsWarning);
            service.SetBrightness(BrightnessLevels.Brighter);
            Assert.Equal(1, saves); // repeating the choice writes nothing
            Assert.Throws<ConfigurationException>(() => service.SetBrightness("invalid"));
            Assert.Equal(BrightnessLevels.Brighter, service.Control.Brightness);
            fail = true;
            service.SetBrightness(BrightnessLevels.Dim);
            Assert.Equal(BrightnessLevels.Dim, service.Control.Brightness); // still applied for this session
            Assert.Contains("brightness", service.SettingsWarning);

            string stored = null;
            var store = new ConfigurationStore(() => stored, s => stored = s);
            var cfg = NativeOracle.Config();
            string Seed() => new JObject { ["provisioning_id"] = Guid.NewGuid().ToString(),
                ["configuration"] = JObject.Parse(cfg.Serialize()) }.ToString();
            var initial = store.Load(Seed());
            initial.Tv.Brightness = BrightnessLevels.Bright;
            store.Save(initial);
            Assert.Equal(BrightnessLevels.Bright, new ConfigurationStore(() => stored, s => stored = s).Load().Tv.Brightness);
            Assert.Equal(BrightnessLevels.Bright, store.Load(Seed()).Tv.Brightness);
        }

        [Fact]
        public void OldRepliesCannotUndoAQuickChoiceAndOpeningTheMenuSendsNothing()
        {
            var choice = new PanelBrightnessChoice();
            var request = new Dictionary<string, string>();
            Assert.Equal(BrightnessLevels.Standard, choice.Selected);
            choice.ReadStatus(BrightnessLevels.Bright);
            choice.WriteRequest(request.Add);
            Assert.Empty(request);
            choice.Select(BrightnessLevels.Brightest);
            Assert.True(choice.Pending);
            choice.ReadStatus(BrightnessLevels.Bright); // delayed poll reply
            choice.ReadStatus("");                        // an older service omits the key
            choice.WriteRequest(request.Add);
            Assert.Equal(BrightnessLevels.Brightest, request["brightness"]);
            Assert.Equal(BrightnessLevels.Brightest, choice.Selected);
            choice.ReadStatus(BrightnessLevels.Brightest);
            Assert.False(choice.Pending);
            Assert.Throws<ArgumentException>(() => choice.Select("max"));
        }

        [Fact]
        public void TheStatusReplyAndTheCloseRequestCarryTheLevel()
        {
            var fields = new Dictionary<string, string>();
            PanelProtocol.WriteStatus(fields.Add, true, true, "streaming", "Room", "", null, null);
            Assert.False(fields.ContainsKey("brightness")); // before setup there is no stream control
            fields.Clear();
            PanelProtocol.WriteStatus(fields.Add, true, true, "streaming", "Room", "", null, null, brightness: BrightnessLevels.Bright);
            Assert.Equal("bright", fields["brightness"]);

            var choice = new PanelBrightnessChoice();
            var request = new Dictionary<string, string>();
            PanelCloseRequest.WriteClose(request.Add, 1, new PanelAreaChoice(), new PanelColourChoice(), new PanelResponseChoice(), choice);
            Assert.DoesNotContain("brightness", request.Keys);
            choice.Select(BrightnessLevels.Dim);
            request.Clear();
            PanelCloseRequest.WriteClose(request.Add, 1, new PanelAreaChoice(), new PanelColourChoice(), new PanelResponseChoice(), choice);
            Assert.Equal("dim", request["brightness"]);
            Assert.Equal("0", request["hold_seconds"]); // still travels with the hold release

            Assert.True(PanelCloseRequest.StartWasAccepted(PanelProtocol.Version, "true", "streaming", "", "area", "area",
                "average", "average", "fast", "fast", "dim", "dim"));
            Assert.False(PanelCloseRequest.StartWasAccepted(PanelProtocol.Version, "true", "streaming", "", "area", "area",
                "average", "average", "fast", "fast", "dim", "standard"));
        }

        private static PanelViewState Ready()
        {
            var state = new PanelViewState { Reached = true, Enabled = true, ServiceState = "streaming" };
            const string area = "00000000-0000-0000-0000-000000000001";
            state.Areas.ReadStatus(area, "Living room", "[{\"id\":\"" + area + "\",\"name\":\"Living room\"}]");
            return state;
        }
        private static PanelNavigation OpenPicker(PanelViewState state)
        {
            var nav = new PanelNavigation();
            for (int i = 0; nav.HomeFocus != PanelNavigation.Brightness && i < 10; i++)
                Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Down, state).Kind);
            Assert.Equal(PanelNavigation.Brightness, nav.HomeFocus);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.Equal(PanelPage.Brightness, nav.Page);
            return nav;
        }

        [Fact]
        public void HomeOffersBrightnessBeforeHelpWithoutRenumberingTheOthers()
        {
            Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, new[] { PanelNavigation.Start, PanelNavigation.Room, PanelNavigation.Colour,
                PanelNavigation.Help, PanelNavigation.Stop, PanelNavigation.Retry });
            var state = Ready(); state.Enabled = false; state.ServiceState = "off";
            Assert.Equal(new[] { PanelNavigation.Start, PanelNavigation.Room, PanelNavigation.Colour, PanelNavigation.Brightness,
                PanelNavigation.Settings, PanelNavigation.Help }, new PanelNavigation().HomeItems(state));
        }

        [Fact]
        public void ThePickerOpensOnTheSavedLevelAndRightOrUpIsBrighter()
        {
            Assert.Equal(BrightnessLevels.All, PanelNavigation.BrightnessChoices);
            var state = Ready();
            var nav = OpenPicker(state);
            Assert.Equal(1, nav.BrightnessFocus); // Standard
            nav.Handle(PanelKey.Right, state); Assert.Equal(2, nav.BrightnessFocus);
            nav.Handle(PanelKey.Up, state); Assert.Equal(3, nav.BrightnessFocus);
            nav.Handle(PanelKey.Left, state); Assert.Equal(2, nav.BrightnessFocus);
            nav.Handle(PanelKey.Down, state); Assert.Equal(1, nav.BrightnessFocus);
            // Each move asks the lights to preview the new level; at either end nothing moves.
            var kinds = Enumerable.Range(0, 9).Select(_ => nav.Handle(PanelKey.Right, state).Kind).ToArray();
            Assert.Equal(4, nav.BrightnessFocus); // stops at Brightest
            Assert.Equal(Enumerable.Repeat(PanelActionKind.Preview, 3).Concat(Enumerable.Repeat(PanelActionKind.None, 6)), kinds);
            kinds = Enumerable.Range(0, 9).Select(_ => nav.Handle(PanelKey.Down, state).Kind).ToArray();
            Assert.Equal(0, nav.BrightnessFocus); // and at Dim
            Assert.Equal(Enumerable.Repeat(PanelActionKind.Preview, 4).Concat(Enumerable.Repeat(PanelActionKind.None, 5)), kinds);
            state.Brightness.ReadStatus(BrightnessLevels.Brightest);
            Assert.Equal(4, OpenPicker(state).BrightnessFocus);
        }

        [Fact]
        public void BrowsingChangesNothingUntilOkAndBackCancels()
        {
            var state = Ready();
            var nav = OpenPicker(state);
            nav.Handle(PanelKey.Right, state); nav.Handle(PanelKey.Right, state);
            Assert.Equal(PanelActionKind.Preview, nav.Handle(PanelKey.Back, state).Kind); // ends the lights' preview
            Assert.Equal(PanelPage.Home, nav.Page);
            Assert.Equal(PanelNavigation.Brightness, nav.HomeFocus);
            Assert.Equal(BrightnessLevels.Standard, state.Brightness.Selected);
            state.Brightness.WriteRequest((_, __) => throw new Exception("Browsing sent a setting."));

            nav.Handle(PanelKey.Accept, state); // reopen: focus is back on the saved level
            Assert.Equal(1, nav.BrightnessFocus);
            nav.Handle(PanelKey.Right, state);
            var action = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelActionKind.Brightness, action.Kind);
            Assert.Equal(BrightnessLevels.Bright, action.Value);
            Assert.Equal(PanelPage.Home, nav.Page);
            state.Brightness.Select(action.Value);
            var home = PanelScene.Create(nav, state);
            Assert.Equal("Bright", home.Elements.Single(e => e.Id == "brightness-value").Text);
            Assert.Equal("BRIGHTNESS · SAVING…", home.Elements.Single(e => e.Id == "brightness-label").Text);
            state.Brightness.ReadStatus(BrightnessLevels.Bright);
            Assert.Equal("BRIGHTNESS", PanelScene.Create(nav, state).Elements.Single(e => e.Id == "brightness-label").Text);
        }

        [Fact]
        public void ALevelCannotBeSavedBeforeSetupIsFinished()
        {
            var state = Ready(); state.ServiceState = "error";
            var nav = OpenPicker(state);
            nav.Handle(PanelKey.Right, state);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.Equal(PanelPage.Brightness, nav.Page);
            var scene = PanelScene.Create(nav, state);
            Assert.Contains(scene.Elements, e => e.Id == "brightness-note-text" && e.Text.Contains("Finish setup"));
            Assert.DoesNotContain(scene.Elements, e => e.Id == "legend-scenes"); // the notice takes the legend's row
        }

        [Fact]
        public void HomeStacksThreeTilesAndTheExperimentChipBetweenHeaderAndFooter()
        {
            foreach (bool enabled in new[] { false, true })
            {
                var state = Ready(); state.Enabled = enabled; state.ServiceState = enabled ? "streaming" : "off";
                var nav = new PanelNavigation();
                for (int focus = 0; focus < 6; focus++)
                {
                    var scene = PanelScene.Create(nav, state);
                    var tiles = new[] { "room", "colour", "brightness" }
                        .Select(id => scene.Elements.Single(e => e.Id == id + "-border")).ToArray();
                    Assert.All(tiles, t => { Assert.Equal(676, t.X); Assert.Equal(532, t.Width); Assert.Equal(136, t.Height); });
                    Assert.True(tiles[0].Y >= 96);                                             // clear of the header
                    for (int i = 1; i < tiles.Length; i++) Assert.Equal(18, tiles[i].Y - (tiles[i - 1].Y + 136));
                    var experiment = scene.Elements.Single(e => e.Id == "experiment-border");
                    Assert.Equal(18, experiment.Y - (tiles[2].Y + 136));
                    Assert.True(experiment.Y + experiment.Height < scene.Elements.Single(e => e.Id == "footer-line").Y);
                    var response = scene.Elements.Single(e => e.Id == "response-badge");
                    Assert.True(response.X >= experiment.X + experiment.Width);
                    Assert.True(response.Y + response.Height < scene.Elements.Single(e => e.Id == "footer-line").Y);
                    // Each tile keeps its text and flourish inside its own surface.
                    foreach (var tile in tiles)
                    {
                        string id = tile.Id.Substring(0, tile.Id.Length - "-border".Length);
                        foreach (var part in scene.Elements.Where(e => e.Id.StartsWith(id + "-", StringComparison.Ordinal) && !e.Id.EndsWith("-halo")))
                            Assert.True(part.Y >= tile.Y && part.Y + part.Height <= tile.Y + tile.Height, part.Id);
                    }
                    foreach (var flourish in new[] { "room-map-mini-border", "color-illustration", "brightness-meter-border" })
                    {
                        var element = scene.Elements.Single(e => e.Id == flourish);
                        Assert.Equal(1023, element.X); Assert.Equal(120, element.Width); Assert.Equal(84, element.Height);
                    }
                    nav.Handle(PanelKey.Down, state);
                }
            }
        }

        [Fact]
        public void TheHomeMeterLightsOneStepPerLevel()
        {
            var state = Ready();
            for (int i = 0; i < BrightnessLevels.All.Length; i++)
            {
                state.Brightness.ReadStatus(BrightnessLevels.All[i]);
                var scene = PanelScene.Create(new PanelNavigation(), state);
                var steps = scene.Elements.Where(e => e.Id.StartsWith("brightness-meter-step-", StringComparison.Ordinal)).ToArray();
                Assert.Equal(5, steps.Length);
                Assert.Equal(i + 1, steps.Count(e => e.Colour == PanelScene.Accent));
                Assert.All(steps.Take(i + 1), e => Assert.Equal(PanelScene.Accent, e.Colour)); // lit from the left
                for (int s = 1; s < steps.Length; s++) Assert.True(steps[s].Height > steps[s - 1].Height);
                Assert.Equal(BrightnessLevels.Label(BrightnessLevels.All[i]), scene.Elements.Single(e => e.Id == "brightness-value").Text);
                Assert.Equal(PanelScene.BrightnessHint(BrightnessLevels.All[i]), scene.Elements.Single(e => e.Id == "brightness-hint").Text);
            }
        }

        [Fact]
        public void ThePickerShowsAllFiveLevelsAtOnceWithTheSavedOneMarked()
        {
            var state = Ready();
            state.Brightness.ReadStatus(BrightnessLevels.Brighter);
            var nav = OpenPicker(state);
            for (int focus = 3; focus >= 0; focus--)
            {
                var scene = PanelScene.Create(nav, state);
                var cards = Enumerable.Range(0, 5).Select(i => scene.Elements.Single(e => e.Id == "row-" + i + "-border")).ToArray();
                Assert.Equal(72, cards[0].X); Assert.Equal(1208, cards[4].X + cards[4].Width);
                for (int i = 1; i < 5; i++) Assert.True(cards[i - 1].X + cards[i - 1].Width < cards[i].X);
                Assert.All(cards, c => Assert.True(c.Y + c.Height < scene.Elements.Single(e => e.Id == "footer-line").Y));
                Assert.Equal(BrightnessLevels.All.Select(BrightnessLevels.Label),
                    Enumerable.Range(0, 5).Select(i => scene.Elements.Single(e => e.Id == "row-" + i + "-title").Text));
                Assert.Equal("Current", scene.Elements.Single(e => e.Id == "row-3-value-text").Text);
                Assert.Single(scene.Elements, e => e.Id.EndsWith("-value-text", StringComparison.Ordinal));
                Assert.Single(scene.Elements, e => e.Id.EndsWith("-halo", StringComparison.Ordinal) && e.Id == "row-" + focus + "-halo");
                Assert.Equal(PanelScene.BrightnessDetail(BrightnessLevels.All[focus]), scene.Elements.Single(e => e.Id == "brightness-detail").Text);
                nav.Handle(PanelKey.Left, state);
            }
            state.Brightness.Select(BrightnessLevels.Dim);
            Assert.Equal("Saving…", PanelScene.Create(nav, state).Elements.Single(e => e.Id == "row-0-value-text").Text);
        }

        [Fact]
        public void ThePickerBarsAreDrawnFromTheLevelsThemselves()
        {
            var state = Ready();
            var scene = PanelScene.Create(OpenPicker(state), state);
            int[,] light = new int[5, 3];
            for (int level = 0; level < 5; level++)
                for (int s = 0; s < 3; s++)
                {
                    var picture = scene.Elements.Single(e => e.Id == "row-" + level + "-picture-" + s);
                    var bar = scene.Elements.Single(e => e.Id == "row-" + level + "-light-" + s);
                    foreach (var element in new[] { picture, bar })
                    {
                        Assert.Equal(364, element.Y + element.Height); // all stand on the baseline
                        Assert.InRange(element.Height, 2, PanelScene.BrightnessBar);
                    }
                    // The picture's bar is the same on every card.
                    Assert.Equal((int)Math.Round(ToSrgb(PanelScene.BrightnessScenes[s]) * PanelScene.BrightnessBar), picture.Height);
                    string name = BrightnessLevels.All[level];
                    double expected = LiftedPeak(PanelScene.BrightnessScenes[s], BrightnessLevels.Lift(name)) * BrightnessLevels.Scale(name);
                    Assert.Equal((int)Math.Round(ToSrgb(expected) * PanelScene.BrightnessBar), bar.Height);
                    light[level, s] = bar.Height;
                    if (name == BrightnessLevels.Standard) Assert.Equal(picture.Height, bar.Height);
                    else if (name == BrightnessLevels.Dim) Assert.True(bar.Height < picture.Height);
                    else Assert.True(bar.Height > picture.Height);
                }
            for (int level = 1; level < 5; level++)
                for (int s = 0; s < 3; s++) Assert.True(light[level, s] > light[level - 1, s]);
            // The focused card's line quotes the level's own factor.
            foreach (string level in Lifted)
                Assert.Contains("up to " + BrightnessLevels.Lift(level).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "×",
                    PanelScene.BrightnessDetail(level));
        }

        [Fact]
        public void TechnicalDetailsReportTheLevelInsideTheConnectionPanel()
        {
            var state = Ready();
            state.Brightness.ReadStatus(BrightnessLevels.Brighter);
            var nav = new PanelNavigation();
            for (int i = 0; nav.HomeFocus != PanelNavigation.Help && i < 10; i++) nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Accept, state); nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Details, nav.Page);
            var scene = PanelScene.Create(nav, state);
            var panel = scene.Elements.Single(e => e.Id == "connection-report-border");
            var keys = scene.Elements.Where(e => e.Id.StartsWith("connection-key-", StringComparison.Ordinal)).ToArray();
            var values = scene.Elements.Where(e => e.Id.StartsWith("connection-value-", StringComparison.Ordinal)).ToArray();
            int row = Array.FindIndex(keys, e => e.Text == "Brightness");
            Assert.True(row >= 0);
            Assert.Equal("brighter", values[row].Text);
            Assert.All(keys.Concat(values), e => Assert.True(e.Y >= panel.Y && e.Y + e.Height <= panel.Y + panel.Height, e.Id));
            for (int i = 1; i < keys.Length; i++) Assert.True(keys[i].Y >= keys[i - 1].Y + keys[i - 1].Height);
        }
    }
}

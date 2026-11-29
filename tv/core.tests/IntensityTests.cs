using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class IntensityTests
    {
        [Theory]
        [InlineData(20, BrightnessLevels.Dim, .5, 1)]
        [InlineData(40, BrightnessLevels.Standard, 1, 1)]
        [InlineData(60, BrightnessLevels.Bright, 1, 4)]
        [InlineData(80, BrightnessLevels.Brighter, 1, 10)]
        [InlineData(100, BrightnessLevels.Brightest, 1, 25)]
        public void PresetAnchorsKeepTheirExactNamesFactorsAndRenderedOutput(int intensity, string preset, double scale, double lift)
        {
            Assert.Equal(preset, BrightnessLevels.FromIntensity(intensity));
            Assert.Equal(intensity, BrightnessLevels.Intensity(preset));
            Assert.Equal(scale, BrightnessLevels.Scale(preset));
            Assert.Equal(lift, BrightnessLevels.Lift(preset));
            double[][] picture = { new[] { .02, .01, .004 }, new[] { 1.0, .4, .2 }, new double[3] };
            Assert.Equal(BrightnessLevels.Render(picture, scale, lift).SelectMany(x => x),
                BrightnessLevels.Render(picture, BrightnessLevels.Scale(BrightnessLevels.FromIntensity(intensity)),
                    BrightnessLevels.Lift(BrightnessLevels.FromIntensity(intensity))).SelectMany(x => x));
        }

        [Fact]
        public void EveryPositionHasOneCanonicalValueAndKeepsBlackAndHueWhileIncreasingOutput()
        {
            double previousScale = -1, previousLift = -1;
            double[] previousPeaks = { -1, -1, -1 };
            double[] peaks = { .005, .2, 1.0 };
            for (int intensity = 0; intensity <= 100; intensity++)
            {
                string value = BrightnessLevels.FromIntensity(intensity);
                Assert.True(BrightnessLevels.IsValid(value));
                Assert.Equal(intensity, BrightnessLevels.Intensity(value));
                double scale = BrightnessLevels.Scale(value), lift = BrightnessLevels.Lift(value);
                Assert.InRange(scale, 0, 1); Assert.InRange(lift, 1, 25);
                Assert.True(scale >= previousScale); Assert.True(lift >= previousLift);
                previousScale = scale; previousLift = lift;
                double blackR = 0, blackG = 0, blackB = 0;
                BrightnessLevels.Apply(ref blackR, ref blackG, ref blackB, scale, lift);
                Assert.Equal(new double[3], new[] { blackR, blackG, blackB });
                for (int i = 0; i < peaks.Length; i++)
                {
                    double r = peaks[i], g = r * .4, b = r * .1;
                    BrightnessLevels.Apply(ref r, ref g, ref b, scale, lift);
                    Assert.InRange(r, 0, 1); Assert.True(r >= previousPeaks[i]); previousPeaks[i] = r;
                    if (intensity == 0) Assert.Equal(new double[3], new[] { r, g, b });
                    else { Assert.Equal(.4, g / r, 12); Assert.Equal(.1, b / r, 12); }
                }
            }
            Assert.Equal(2, BrightnessLevels.Lift("custom:50"), 12);
            Assert.Equal(Math.Sqrt(40), BrightnessLevels.Lift("custom:70"), 12);
            Assert.Equal(Math.Sqrt(250), BrightnessLevels.Lift("custom:90"), 12);
            Assert.Equal("Lights dark", BrightnessLevels.Label("custom:0"));
            Assert.Equal("Custom · 73", BrightnessLevels.Label("custom:73"));
        }

        [Theory]
        [InlineData("custom:020")]
        [InlineData("custom:20")]
        [InlineData("custom:40")]
        [InlineData("custom:60")]
        [InlineData("custom:80")]
        [InlineData("custom:100")]
        [InlineData("custom:00")]
        [InlineData("custom:101")]
        [InlineData("custom:-1")]
        [InlineData("custom:+1")]
        [InlineData("custom:1.0")]
        [InlineData("custom: 1")]
        [InlineData("CUSTOM:1")]
        public void NoncanonicalValuesAreRejectedAndLegacySettingsStillDefault(string value)
        {
            Assert.False(BrightnessLevels.IsValid(value));
            Assert.Throws<ArgumentException>(() => BrightnessLevels.Intensity(value));
            var settings = new TvSettings { Brightness = value };
            Assert.Equal(BrightnessLevels.Default, settings.Brightness);
        }

        [Fact]
        public void NativeCustomChoicePersistsWithPairingAndOtherSettingsIntact()
        {
            var config = NativeOracle.Config();
            config.Output.Enabled = true;
            JObject before = JObject.Parse(config.Serialize());
            string saved = null;
            using var frames = new FrameMailbox();
            var sync = new NativeSyncService(config, frames, value => saved = value.Serialize());
            sync.SetBrightness(BrightnessLevels.FromIntensity(73));
            var restored = SyncConfiguration.Parse(saved);
            Assert.Equal("custom:73", restored.Tv.Brightness);
            Assert.Equal("custom:73", sync.Control.Brightness);
            JObject after = JObject.Parse(saved);
            before["tv"]["brightness"] = "custom:73";
            Assert.True(JToken.DeepEquals(before, after));
            using var restoredFrames = new FrameMailbox();
            var restoredSync = new NativeSyncService(restored, restoredFrames, _ => { });
            Assert.Equal("custom:73", restoredSync.Control.Brightness);
            sync.SetBrightness(BrightnessLevels.FromIntensity(0));
            Assert.True(sync.Control.Enabled); Assert.True(SyncConfiguration.Parse(saved).Output.Enabled);
            Assert.Equal(0, BrightnessLevels.Scale(sync.Control.Brightness));
            Assert.Throws<ArgumentOutOfRangeException>(() => BrightnessLevels.FromIntensity(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => BrightnessLevels.FromIntensity(101));
        }
    }
}

using System;
using Newtonsoft.Json.Linq;
using TizenHueSync.Core;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class ConfigurationTests
    {
        [Fact]
        public void OutputDefaultsMatchThePythonService()
        {
            var cfg = NativeOracle.Config();
            NativeOracle.EqualJson(NativeOracle.Data["defaults"]["output"], JObject.Parse(cfg.Serialize())["output"]);
        }

        [Fact]
        public void AlternativeCaptureDefaultsOffOnUpgradeAndSurvivesReprovisioning()
        {
            var old = JObject.Parse(NativeOracle.Config().Serialize());
            ((JObject)old["tv"]).Remove("alternative_video_capture");
            var config = SyncConfiguration.Parse(old.ToString());
            Assert.False(config.Tv.AlternativeVideoCapture);
            string saved = null;
            var store = new ConfigurationStore(() => saved, text => saved = text);
            config = store.Load(Seed(config, Guid.NewGuid()));
            config.Tv.AlternativeVideoCapture = true;
            store.Save(config);
            Assert.True(store.Load().Tv.AlternativeVideoCapture);
            Assert.True(store.Load(Seed(NativeOracle.Config(), Guid.NewGuid())).Tv.AlternativeVideoCapture);
        }

        [Fact]
        public void ASavedStripAlignmentSurvivesReprovisioningOnTheSameBridge()
        {
            string saved = null;
            var store = new ConfigurationStore(() => saved, text => saved = text);
            var config = store.Load(Seed(NativeOracle.Config(), Guid.NewGuid()));
            config.Tv.StripCalibration = new StripCalibration(config.Area.Id, "00000000-0000-0000-0000-000000000002",
                new[] { 1, 2 }, new[] { .1, .7 });
            store.Save(config);
            var kept = store.Load(Seed(NativeOracle.Config(), Guid.NewGuid())).Tv.StripCalibration;
            Assert.NotNull(kept);
            Assert.Equal(new[] { .1, .7 }, kept.Positions);

            var other = NativeOracle.Config(); other.Bridge.Id = "ffffffffffffffff";
            Assert.Null(store.Load(Seed(other, Guid.NewGuid())).Tv.StripCalibration);
        }

        [Fact]
        public void ImportsOnceAndPreservesPowerAndPinAcrossOrdinaryUpdates()
        {
            string saved = null;
            var store = new ConfigurationStore(() => saved, text => saved = text);
            var config = NativeOracle.Config();
            string seed = Seed(config, Guid.NewGuid());
            config = store.Load(seed);
            config.Output.Enabled = false;
            config.Bridge.CertificateSha256 = new string('b', 64);
            store.Save(config);
            var restarted = new ConfigurationStore(() => saved, text => saved = text);
            var loaded = restarted.Load(seed);
            Assert.False(loaded.Output.Enabled);
            Assert.Equal(new string('b', 64), loaded.Bridge.CertificateSha256);
            Assert.False(restarted.Load().Output.Enabled);
        }

        [Fact]
        public void ANewProvisioningRevisionUpdatesSettingsButKeepsTheOffSetting()
        {
            string saved = null;
            var store = new ConfigurationStore(() => saved, text => saved = text);
            var config = NativeOracle.Config();
            config.Output.Enabled = false;
            store.Load(Seed(config, Guid.NewGuid()));
            config.Output.Enabled = true;
            config.Output.Fit = "stretch";
            config.Bridge.CertificateSha256 = new string('c', 64);
            var updated = store.Load(Seed(config, Guid.NewGuid()));
            Assert.False(updated.Output.Enabled);
            Assert.Equal("stretch", updated.Output.Fit);
            Assert.Equal(new string('c', 64), updated.Bridge.CertificateSha256);
        }

        [Fact]
        public void InvalidImportDoesNotOverwriteSavedPreferences()
        {
            string saved = null;
            var store = new ConfigurationStore(() => saved, text => saved = text);
            store.Load(Seed(NativeOracle.Config(), Guid.NewGuid()));
            string previous = saved;
            Assert.Throws<ConfigurationException>(() => store.Load("{\"provisioning_id\":\"bad\",\"configuration\":{}}"));
            Assert.Equal(previous, saved);
        }

        [Theory]
        [InlineData("bridge.clientkey", "not-a-key")]
        [InlineData("bridge.id", "wrong")]
        [InlineData("bridge.ip", "https://unexpected/path")]
        [InlineData("bridge.username", "bad\nheader")]
        [InlineData("bridge.cert_sha256", "short")]
        [InlineData("area.id", "short")]
        [InlineData("output.fit", "squish")]
        [InlineData("tv.colour_mode", "unknown")]
        public void InvalidConfigurationErrorsNeverEchoSensitiveValues(string path, string value)
        {
            JObject json = JObject.Parse(NativeOracle.Config().Serialize());
            json.SelectToken(path).Replace(value);
            var error = Assert.Throws<ConfigurationException>(() => SyncConfiguration.Parse(json.ToString()));
            Assert.DoesNotContain(value, error.Message);
        }

        [Theory]
        [InlineData("output.rate_hz", 0)]
        [InlineData("output.rate_hz", 26)]
        [InlineData("output.keepalive_hz", 30)]
        [InlineData("output.brightness", -1)]
        [InlineData("output.sigma", 0)]
        [InlineData("bridge.https_port", 0)]
        public void InvalidNumericSettingsCannotStartAStream(string path, double value)
        {
            JObject json = JObject.Parse(NativeOracle.Config().Serialize());
            json.SelectToken(path).Replace(value);
            Assert.Throws<ConfigurationException>(() => SyncConfiguration.Parse(json.ToString()));
        }

        private static string Seed(SyncConfiguration cfg, Guid id)
        { return new JObject { ["provisioning_id"] = id.ToString(), ["configuration"] = JObject.Parse(cfg.Serialize()) }.ToString(); }
    }
}

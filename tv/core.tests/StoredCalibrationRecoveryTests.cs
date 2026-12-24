using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class StoredCalibrationRecoveryTests
    {
        private static string Stored(SyncConfiguration config, JToken profile, bool pairing)
        {
            var envelope = pairing ? JObject.FromObject(new PairingRecord { Configuration = config })
                : new JObject { ["provisioning_id"] = "00000000-0000-0000-0000-000000000001", ["configuration"] = JObject.Parse(config.Serialize()) };
            var configuration = (JObject)envelope[pairing ? "Configuration" : "configuration"];
            configuration["tv"]["strip_calibration"] = profile;
            return envelope.ToString();
        }

        private static SyncConfiguration Load(string saved, bool pairing)
        {
            if (!pairing) return new ConfigurationStore(() => saved, _ => throw new InvalidOperationException("Load must not write.")).Load();
            var store = new PairingStore(() => saved, _ => throw new InvalidOperationException("Load must not write."));
            var record = store.Load();
            Assert.True(record.Ready); Assert.True(record.HasCredentials);
            Assert.Null(store.Load().Configuration.Tv.StripCalibration);
            return record.Configuration;
        }

        [Theory]
        [InlineData("{}")]
        [InlineData("[]")]
        [InlineData("\"broken\"")]
        [InlineData("7")]
        [InlineData("{\"area_id\":\"00000000-0000-0000-0000-000000000001\",\"light_id\":\"00000000-0000-0000-0000-000000000002\",\"channel_ids\":[1,1],\"positions\":[0.1,0.2]}")]
        [InlineData("{\"area_id\":\"00000000-0000-0000-0000-000000000001\",\"light_id\":\"00000000-0000-0000-0000-000000000002\",\"channel_ids\":[1,2],\"positions\":[0.1,2]}")]
        public void BothStoredLoadPathsDropOnlyTheCorruptOptionalProfile(string profile)
        {
            foreach (bool pairing in new[] { false, true })
            {
                var config = NativeOracle.Config();
                config.Tv.Brightness = BrightnessLevels.Brighter;
                config.Tv.ColourMode = ColourModes.Dominant;
                config.Output.Enabled = false;
                var recovered = Load(Stored(config, JToken.Parse(profile), pairing), pairing);
                Assert.Null(recovered.Tv.StripCalibration);
                Assert.True(JToken.DeepEquals(JObject.Parse(config.Serialize()), JObject.Parse(recovered.Serialize())));
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CorruptOptionalProfilesDoNotHideRequiredConfigurationErrors(bool pairing)
        {
            var config = NativeOracle.Config(); config.Bridge.ClientKey = "invalid";
            string saved = Stored(config, new JObject(), pairing);
            Assert.Throws<ConfigurationException>(() => Load(saved, pairing));
        }

        [Fact]
        public void ValidSavedProfilesSurviveBothLoadPaths()
        {
            var config = NativeOracle.Config();
            var profile = new StripCalibration(config.Area.Id, "00000000-0000-0000-0000-000000000002", new[] { 1, 2 }, new[] { .1, .7 });
            foreach (bool pairing in new[] { false, true })
            {
                string saved = Stored(config, JObject.FromObject(profile), pairing);
                var restored = pairing ? new PairingStore(() => saved, _ => {}).Load().Configuration
                    : new ConfigurationStore(() => saved, _ => {}).Load();
                Assert.Equal(profile.Positions, restored.Tv.StripCalibration.Positions);
                Assert.Equal(profile.ChannelIds, restored.Tv.StripCalibration.ChannelIds);
            }
        }

        [Fact]
        public void LiveCalibrationSaveAndStrictConfigurationParsingStillRejectInvalidProfiles()
        {
            var config = NativeOracle.Config();
            using var frames = new FrameMailbox();
            int saves = 0;
            var sync = new NativeSyncService(config, frames, _ => saves++);
            Assert.Throws<ConfigurationException>(() => sync.SaveCalibration("{}"));
            Assert.Equal(0, saves); Assert.Null(config.Tv.StripCalibration);
            var json = JObject.Parse(config.Serialize()); json["tv"]["strip_calibration"] = new JObject();
            Assert.Throws<ConfigurationException>(() => SyncConfiguration.Parse(json.ToString()));
        }
    }
}

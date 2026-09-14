using System;
using System.Collections.Generic;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class PanelProtocolTests
    {
        static Dictionary<string, string> Reply(bool enabled, string state,
            string area = "", string stats = "", string warning = "", string error = "", string startup = "", string shutdown = "")
        {
            var fields = new Dictionary<string, string>();
            PanelProtocol.WriteStatus((key, value) =>
            {
                // The actual Tizen 5 contract, which desktop core tests had
                // missed: ExtraDataCollection.Add rejects null AND empty.
                // https://github.com/Samsung/TizenFX/blob/API5/src/Tizen.Applications.Common/Tizen.Applications/AppControl.cs
                if (string.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
                if (string.IsNullOrEmpty(value)) throw new ArgumentNullException(nameof(value));
                fields.Add(key, value);
            }, enabled, false, state, area, stats, warning, error, startup, shutdown);
            return fields;
        }

        [Theory]
        [InlineData("waiting")]
        [InlineData("connecting")]
        [InlineData("streaming")]
        [InlineData("off")]
        public void StartupAndHealthyRepliesWorkBeforeAnyStatsOrErrorsExist(string state)
        {
            var fields = Reply(state != "off", state, "Living room");
            Assert.Equal(state, fields["state"]);
            Assert.Equal(state == "off" ? "false" : "true", fields["enabled"]);
            Assert.Equal("false", fields["sending"]);
            Assert.Equal("Living room", fields["area"]);
            Assert.Equal(PanelProtocol.Version, fields["version"]);
            Assert.False(fields.ContainsKey("stats"));
            Assert.False(fields.ContainsKey("error"));
            Assert.False(fields.ContainsKey("warning"));
            Assert.False(fields.ContainsKey("startup"));
            Assert.False(fields.ContainsKey("shutdown"));
        }

        [Fact]
        public void ConfigurationFailureCanReplyWithoutAnAreaOrController()
        {
            var fields = Reply(false, "error", null, error: "Pairing settings are missing.");
            Assert.Equal("error", fields["state"]);
            Assert.Equal("Pairing settings are missing.", fields["error"]);
            Assert.False(fields.ContainsKey("area"));
        }

        [Fact]
        public void PopulatedStatsAndWarningsSurviveTheReply()
        {
            var fields = Reply(true, "streaming", "Living room", "sent=225 rate=25.0",
                "The power setting could not be saved.");
            Assert.Equal("sent=225 rate=25.0", fields["stats"]);
            Assert.Equal("The power setting could not be saved.", fields["warning"]);
        }

        [Fact]
        public void StartupTimingsCanBeReadAfterReopeningThePanel()
        {
            const string startup = "Service load 1.2s; capture wait 0.1s\nLast start: bridge 0.7s, panel 3.0s, DTLS 0.4s";
            Assert.Equal(startup, Reply(true, "streaming", startup: startup)["startup"]);
        }

        [Fact]
        public void ShutdownTimingSurvivesAReplyWithNoStartupOrStats()
        {
            const string shutdown = "Last stop: DTLS close 0.0s, area stop 1.1s, restore 0.2s";
            var fields = Reply(false, "off", shutdown: shutdown);
            Assert.Equal(shutdown, fields["shutdown"]);
            Assert.False(fields.ContainsKey("startup"));
        }

        [Fact]
        public void ColourChoiceSurvivesStatusWithoutOptionalDiagnostics()
        {
            var fields = new Dictionary<string, string>();
            PanelProtocol.WriteStatus(fields.Add, true, true, "streaming", null, null, null, null,
                colourMode: "dominant");
            Assert.Equal("dominant", fields["colour_mode"]);
            Assert.All(fields.Values, v => Assert.False(string.IsNullOrEmpty(v)));
        }

        [Fact]
        public void AreaPickerCanLoadWhileSyncIsOff()
        {
            var fields = new Dictionary<string, string>();
            PanelProtocol.WriteStatus(fields.Add, false, false, "off", "Upstairs", null, null, null,
                areaId: "00000000-0000-0000-0000-000000000001", areas: "[]", areasLoading: true);
            Assert.Equal("[]", fields["areas"]);
            Assert.Equal("true", fields["areas_loading"]);
            Assert.False(fields.ContainsKey("areas_error"));
            Assert.Equal("false", fields["enabled"]);
        }

        [Fact]
        public void NullOptionalFieldsDoNotPreventAReply()
        {
            var fields = Reply(false, null, null, null, null, null);
            Assert.Equal("error", fields["state"]);
            Assert.Equal(4, fields.Count);
        }
    }
}

using System.Collections.Generic;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class PanelCloseRequestTests
    {
        private const string Area = "00000000-0000-0000-0000-000000000001";

        [Theory]
        [InlineData(-1, null)]
        [InlineData(0, "false")]
        [InlineData(1, "true")]
        public void ExitCarriesTheLatestPowerIntentEvenAfterItsPollingRequestWasSent(int power, string expected)
        {
            var request = new Dictionary<string, string>();
            PanelCloseRequest.WriteClose(request.Add, power, new PanelAreaChoice(), new PanelColourChoice());
            Assert.Equal("0", request["hold_seconds"]);
            if (expected == null) Assert.False(request.ContainsKey("enabled"));
            else Assert.Equal(expected, request["enabled"]);
            Assert.DoesNotContain("area_id", request.Keys);
            Assert.DoesNotContain("colour_mode", request.Keys);
        }

        [Theory]
        [InlineData(0, 0, -1, "false", true)]
        [InlineData(1, 1, -1, "true", true)]
        [InlineData(0, 0, -1, "true", false)]
        [InlineData(1, 1, -1, "", false)]
        [InlineData(0, 1, 1, "false", false)]
        [InlineData(0, 0, 0, "false", false)]
        [InlineData(-1, 0, -1, "false", false)]
        [InlineData(1, 0, -1, "true", false)]
        public void OnlyUnconfirmedPowerChangesTravelOnExit(int sent, int latest, int pending,
            string reported, bool confirmed)
        {
            bool clear = PanelCloseRequest.PowerConfirmed(sent, latest, pending, reported);
            Assert.Equal(confirmed, clear);
            var close = new Dictionary<string, string>();
            PanelCloseRequest.WriteClose(close.Add, clear ? -1 : latest, new PanelAreaChoice(), new PanelColourChoice());
            Assert.Equal(!confirmed, close.ContainsKey("enabled"));
            Assert.Equal("0", close["hold_seconds"]);
        }

        [Fact]
        public void OnceAcknowledgedNoSettingOverridesANewerPairedClientChoice()
        {
            var state = new PanelViewState();
            string second = "00000000-0000-0000-0000-000000000002";
            string rooms = "[{\"id\":\"" + Area + "\",\"name\":\"One\"},{\"id\":\"" + second + "\",\"name\":\"Two\"}]";
            state.Areas.ReadStatus(second, "Two", rooms);
            state.Areas.Select(Area);
            state.Colours.Select(ColourModes.Dominant);
            state.Brightness.Select(BrightnessLevels.Bright);
            state.Response.Select(ResponseModes.Fast);
            var sent = new Dictionary<string, string>();
            void Close() => PanelCloseRequest.WriteClose(sent.Add, -1, state.Areas, state.Colours, state.Response, state.Brightness);
            Close();
            state.Areas.ReadStatus(Area, "One", rooms, sent["area_id"]);
            state.Colours.ReadStatus(ColourModes.Dominant, sent["colour_mode"]);
            state.Brightness.ReadStatus(BrightnessLevels.Bright, sent["brightness"]);
            state.Response.ReadStatus(ResponseModes.Fast, sent["response_mode"]);
            state.Areas.ReadStatus(second, "Two", rooms);
            state.Colours.ReadStatus(ColourModes.Average);
            state.Brightness.ReadStatus(BrightnessLevels.Standard);
            state.Response.ReadStatus(ResponseModes.Direct);
            Assert.Equal(second, state.Areas.Selected);
            Assert.Equal(ColourModes.Average, state.Colours.Selected);
            Assert.Equal(BrightnessLevels.Standard, state.Brightness.Selected);
            Assert.Equal(ResponseModes.Direct, state.Response.Selected);
            sent.Clear();
            Close();
            Assert.Single(sent);
            Assert.Equal("0", sent["hold_seconds"]);
        }

        [Fact]
        public void AnOlderReplyDoesNotConsumeAChangeMadeWhileItWasInFlight()
        {
            var choice = new PanelBrightnessChoice();
            choice.Select("bright");
            choice.Select("brighter");
            choice.ReadStatus("bright", "bright");
            choice.ReadStatus("brighter"); // poll without a command
            var sent = new Dictionary<string, string>();
            choice.WriteRequest(sent.Add);
            Assert.Equal("brighter", sent["brightness"]);
        }

        [Fact]
        public void StartIncludesUnacknowledgedRoomAndColourChoicesWithTheHoldRelease()
        {
            var area = new PanelAreaChoice();
            area.ReadStatus("old", "Previous room", "[{\"id\":\"" + Area + "\",\"name\":\"TV room\"}]");
            Assert.True(area.Select(Area));
            var colour = new PanelColourChoice();
            colour.Select(ColourModes.Dominant);
            var request = new Dictionary<string, string>();
            PanelCloseRequest.WriteClose(request.Add, 1, area, colour);
            Assert.Equal(4, request.Count);
            Assert.Equal("0", request["hold_seconds"]);
            Assert.Equal("true", request["enabled"]);
            Assert.Equal(Area, request["area_id"]);
            Assert.Equal(ColourModes.Dominant, request["colour_mode"]);
        }

        [Theory]
        [InlineData("waiting")]
        [InlineData("connecting")]
        [InlineData("streaming")]
        [InlineData("retrying")]
        public void ConfirmedStartCanReturnToTheProgrammeBeforeBridgeSetupFinishes(string state)
        {
            Assert.True(PanelCloseRequest.StartWasAccepted(PanelProtocol.Version, "true", state, "",
                Area, Area, ColourModes.Average, ColourModes.Average));
        }

        [Theory]
        [InlineData("old", "true", "streaming", "", false, false)]
        [InlineData(null, "true", "streaming", "", false, false)]
        [InlineData("current", "false", "off", "", false, false)]
        [InlineData("current", "true", "error", "", false, false)]
        [InlineData("current", "true", "", "", false, false)]
        [InlineData("current", "true", "streaming", "Could not save", false, false)]
        [InlineData("current", "true", "streaming", "", true, false)]
        [InlineData("current", "true", "streaming", "", false, true)]
        public void FailedOrIncompleteStartMustNotDismissTheError(string version, string enabled,
            string state, string warning, bool wrongArea, bool wrongColour)
        {
            Assert.False(PanelCloseRequest.StartWasAccepted(version == "current" ? PanelProtocol.Version : version,
                enabled, state, warning, Area, wrongArea ? "other" : Area,
                ColourModes.Dominant, wrongColour ? ColourModes.Average : ColourModes.Dominant));
        }
    }
}

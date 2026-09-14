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

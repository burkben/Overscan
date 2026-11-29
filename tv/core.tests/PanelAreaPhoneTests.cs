using System.Collections.Generic;
using Newtonsoft.Json;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class PanelAreaPhoneTests
    {
        private const string Tv = "00000000-0000-0000-0000-000000000001";
        private const string Living = "00000000-0000-0000-0000-000000000002";
        private static string Areas(bool includeLiving = true)
        {
            return JsonConvert.SerializeObject(includeLiving
                ? new[] { new EntertainmentArea(Tv, "TV"), new EntertainmentArea(Living, "TV and room light") }
                : new[] { new EntertainmentArea(Tv, "TV") });
        }

        [Fact]
        public void AcknowledgedTvAreaFollowsLaterPhoneSelectionWithoutResendingOnBack()
        {
            var choice = new PanelAreaChoice();
            choice.ReadStatus(Tv, "TV", Areas());
            Assert.True(choice.Select(Living));
            choice.ReadStatus(Living, "TV and room light", Areas());
            Assert.False(choice.Pending);
            var request = new Dictionary<string, string>();
            choice.WriteRequest(request.Add);
            Assert.Empty(request);

            choice.ReadStatus(Tv, "TV", Areas());
            Assert.Equal(Tv, choice.Selected);
            Assert.Equal("TV", choice.SelectedName);
            PanelCloseRequest.WriteClose(request.Add, -1, choice, new PanelColourChoice());
            Assert.DoesNotContain("area_id", request.Keys);
            Assert.Equal("0", request["hold_seconds"]);
        }

        [Fact]
        public void StartDoesNotCompareAnAreaItDidNotRequest()
        {
            var choice = new PanelAreaChoice();
            choice.ReadStatus(Tv, "TV", Areas());
            var request = new Dictionary<string, string>();
            PanelCloseRequest.WriteClose(request.Add, 1, choice, new PanelColourChoice());
            request.TryGetValue("area_id", out string requestedArea);
            Assert.Null(requestedArea);
            Assert.True(PanelCloseRequest.StartWasAccepted(PanelProtocol.Version, "true", "connecting", "",
                requestedArea, Living, null, ColourModes.Average));
        }

        [Fact]
        public void UnacknowledgedAreaSurvivesPollingAndMustMatchTheStartReply()
        {
            var choice = new PanelAreaChoice();
            choice.ReadStatus(Tv, "TV", Areas());
            Assert.True(choice.Select(Living));
            choice.ReadStatus(Tv, "TV", Areas());
            Assert.True(choice.Pending);
            var request = new Dictionary<string, string>();
            PanelCloseRequest.WriteClose(request.Add, 1, choice, new PanelColourChoice());
            Assert.Equal(Living, request["area_id"]);
            Assert.False(PanelCloseRequest.StartWasAccepted(PanelProtocol.Version, "true", "connecting", "",
                request["area_id"], Tv, null, ColourModes.Average));
            Assert.True(PanelCloseRequest.StartWasAccepted(PanelProtocol.Version, "true", "connecting", "",
                request["area_id"], Living, null, ColourModes.Average));
        }

        [Fact]
        public void EmptyLoadingListPreservesIntentButAConfirmedRemovalDropsIt()
        {
            var choice = new PanelAreaChoice();
            choice.ReadStatus(Tv, "TV", Areas());
            Assert.True(choice.Select(Living));
            choice.ReadStatus(Tv, "TV", "[]");
            var request = new Dictionary<string, string>();
            choice.WriteRequest(request.Add);
            Assert.Equal(Living, request["area_id"]);
            choice.ReadStatus(Tv, "TV", Areas(includeLiving: false));
            request.Clear(); choice.WriteRequest(request.Add);
            Assert.Empty(request);
            Assert.Equal(Tv, choice.Selected);
            Assert.False(choice.Pending);
        }
    }
}

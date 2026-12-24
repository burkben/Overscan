using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class PanelCalibrationTests
    {
        private const string Area = "00000000-0000-0000-0000-000000000001";
        private const string Light = "00000000-0000-0000-0000-000000000010";
        private static StripCalibration Profile()
        {
            return new StripCalibration(Area, Light, Enumerable.Range(0, 7).ToArray(),
                new[] { .998, .12, .27, .42, .57, .72, .87 });
        }
        private static PanelViewState Ready()
        {
            var state = new PanelViewState { Reached = true, Enabled = false, ServiceState = "off" };
            state.Areas.ReadStatus(Area, "TV area", JsonConvert.SerializeObject(new[] { new EntertainmentArea(Area, "TV area") }));
            state.Calibration.ReadStatus(JsonConvert.SerializeObject(Profile()), false, Area);
            return state;
        }
        private static PanelNavigation Open(PanelViewState state)
        {
            var nav = new PanelNavigation();
            for (int i = 0; nav.HomeFocus != PanelNavigation.Help && i < 10; i++) nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Accept, state);
            for (int i = 0; i < 3; i++) nav.Handle(PanelKey.Down, state);
            Assert.Equal(PanelActionKind.Preview, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.Equal(PanelPage.Calibration, nav.Page);
            return nav;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CalibrationExitReturnsToItsHelpAction(bool saved)
        {
            var state = Ready(); var nav = Open(state);
            if (saved)
            {
                state.Calibration.Save();
                var request = new Dictionary<string, string>();
                string sent = state.Calibration.WriteRequest(request.Add, true);
                Assert.True(state.Calibration.ReadStatus(sent, true, Area, sent));
                nav.CalibrationSaved();
            }
            else nav.CalibrationUnavailable();
            Assert.Equal(PanelPage.Help, nav.Page);
            Assert.Equal(PanelNavigation.HelpCalibration, nav.HelpFocus);
            Assert.Equal(PanelNavigation.Help, nav.HomeFocus);
            Assert.Contains(PanelScene.Create(nav, state).Elements, e => e.Id == "calibration-halo");
            nav.Handle(PanelKey.Back, state);
            Assert.Equal(PanelPage.Home, nav.Page);
            Assert.Equal(PanelNavigation.Help, nav.HomeFocus);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void HelpCalibrationRequiresReadyServiceAndSupportedStrip(bool serviceReady)
        {
            var state = Ready();
            if (serviceReady) state.Calibration = new PanelCalibration();
            else state.Reached = false;
            var nav = new PanelNavigation();
            for (int i = 0; nav.HomeFocus != PanelNavigation.Help && i < 10; i++) nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Accept, state);
            for (int i = 0; i < 3; i++) nav.Handle(PanelKey.Down, state);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.Equal(PanelPage.Help, nav.Page);
            Assert.Null(state.Calibration.Draft);
            Assert.Contains(PanelScene.Create(nav, state).Elements, e => e.Id == "calibration-border"
                && e.Asset == "surface-18-disabled.png");
        }

        [Fact]
        public void PollingPreservesTheUnsavedAlignmentAndSendsOnlyThePreview()
        {
            var state = Ready(); var nav = Open(state);
            nav.Handle(PanelKey.Down, state); nav.Handle(PanelKey.Right, state);
            var draft = state.Calibration.Draft.Positions.ToArray();
            Assert.False(state.Calibration.ReadStatus(JsonConvert.SerializeObject(Profile()), true, Area));
            Assert.Equal(draft, state.Calibration.Draft.Positions);
            var request = new Dictionary<string, string>();
            state.Calibration.WriteRequest(request.Add, nav.Page == PanelPage.Calibration);
            Assert.Single(request); Assert.Equal("true", request["calibration_preview"]);
            Assert.False(state.Enabled);
        }

        [Fact]
        public void MatchingPollCannotAcknowledgeASaveThatWasNotSentInThatRequest()
        {
            var state = Ready(); Open(state); state.Calibration.Save();
            var request = new Dictionary<string, string>();
            string sent = state.Calibration.WriteRequest(request.Add, true);
            Assert.False(state.Calibration.ReadStatus(sent, true, Area));
            Assert.False(state.Calibration.ReadStatus(sent, true, Area, "different request"));
            Assert.True(state.Calibration.Saving); Assert.False(state.Calibration.Saved);
            Assert.True(state.Calibration.ReadStatus(sent, true, Area, sent));
            Assert.True(state.Calibration.Saved); Assert.False(state.Calibration.Saving);
            Assert.Null(state.Calibration.Draft);
        }

        [Fact]
        public void SaveWaitsForMatchingPositionsAndAnErrorFreeReply()
        {
            var state = Ready(); Open(state); state.Calibration.Move(-1, .005); state.Calibration.Save();
            var request = new Dictionary<string, string>();
            string sent = state.Calibration.WriteRequest(request.Add, true);
            Assert.False(state.Calibration.ReadStatus(JsonConvert.SerializeObject(Profile()), true, Area, sent));
            Assert.False(state.Calibration.ReadStatus(sent, true, Area, sent, success: false));
            Assert.True(state.Calibration.Saving); Assert.False(state.Calibration.Saved);
            Assert.True(state.Calibration.ReadStatus(sent, true, Area, sent, success: true));
        }

        [Fact]
        public void ARefusedSaveStopsBeingSentAndGivesTheRemoteBack()
        {
            var state = Ready(); var nav = Open(state); state.Calibration.Move(-1, .005);
            for (int i = 0; i < 3; i++) nav.Handle(PanelKey.Down, state);
            Assert.Equal(PanelActionKind.CalibrationSave, nav.Handle(PanelKey.Accept, state).Kind);
            var request = new Dictionary<string, string>();
            string sent = state.Calibration.WriteRequest(request.Add, true);
            // The service answers with an error and still reports the old alignment.
            Assert.False(state.Calibration.ReadStatus(JsonConvert.SerializeObject(Profile()), true, Area, sent, success: false));
            Assert.False(state.Calibration.Saving); Assert.False(state.Calibration.Saved);
            Assert.NotNull(state.Calibration.Draft);
            request.Clear();
            state.Calibration.WriteRequest(request.Add, true);
            Assert.False(request.ContainsKey("calibration_save"));
            // The edited draft is kept, and Save can be pressed again.
            Assert.Equal(PanelActionKind.CalibrationSave, nav.Handle(PanelKey.Accept, state).Kind);
        }

        [Fact]
        public void BackDropsTheDraftAndPendingSaveAndStopsRequestingPreview()
        {
            var state = Ready(); var nav = Open(state);
            for (int i = 0; i < 3; i++) nav.Handle(PanelKey.Down, state);
            Assert.Equal(PanelActionKind.CalibrationSave, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.True(state.Calibration.Saving);
            Assert.Equal(PanelActionKind.Preview, nav.Handle(PanelKey.Back, state).Kind);
            Assert.Equal(PanelPage.Help, nav.Page);
            Assert.Equal(PanelNavigation.HelpCalibration, nav.HelpFocus);
            Assert.Null(state.Calibration.Draft); Assert.False(state.Calibration.Saving);
            var request = new Dictionary<string, string>();
            state.Calibration.WriteRequest(request.Add, nav.Page == PanelPage.Calibration);
            Assert.Empty(request);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ChangedAreaOrMembershipDropsTheOldDraft(bool changeArea)
        {
            var state = Ready(); Open(state); state.Calibration.Move(-1, .005); state.Calibration.Save();
            string area = changeArea ? "00000000-0000-0000-0000-000000000002" : Area;
            var replacement = new StripCalibration(area, Light,
                changeArea ? Profile().ChannelIds : new[] { 0, 1, 2, 3, 4, 5 },
                changeArea ? Profile().Positions : Profile().Positions.Take(6).ToArray());
            Assert.False(state.Calibration.ReadStatus(JsonConvert.SerializeObject(replacement), false, area));
            Assert.Null(state.Calibration.Draft); Assert.False(state.Calibration.Saving);
            Assert.True(state.Calibration.Available);
        }

        [Fact]
        public void WholeStripRotationWrapsAndAnIndividualAdjustmentLeavesOtherSectionsAlone()
        {
            var state = Ready(); var nav = Open(state);
            nav.Handle(PanelKey.Down, state); nav.Handle(PanelKey.Right, state);
            Assert.Equal(.003, state.Calibration.Draft.Positions[0], 10);
            Assert.Equal(.125, state.Calibration.Draft.Positions[1], 10);
            nav.Handle(PanelKey.Left, state);
            for (int i = 0; i < 7; i++) Assert.Equal(Profile().Positions[i], state.Calibration.Draft.Positions[i], 10);
            nav.Handle(PanelKey.Up, state); nav.Handle(PanelKey.Right, state);
            Assert.Equal(0, nav.CalibrationSection);
            var beforeIndividual = state.Calibration.Draft.Positions.ToArray();
            nav.Handle(PanelKey.Down, state); nav.Handle(PanelKey.Right, state);
            Assert.Equal(.003, state.Calibration.Draft.Positions[0], 10);
            Assert.Equal(beforeIndividual.Skip(1), state.Calibration.Draft.Positions.Skip(1));
        }

        [Fact]
        public void ReversingTwiceRestoresThePatternWhileKeepingSectionOneAnchored()
        {
            var state = Ready(); var nav = Open(state);
            nav.Handle(PanelKey.Down, state); nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(Profile().Positions[0], state.Calibration.Draft.Positions[0], 10);
            Assert.NotEqual(Profile().Positions[1], state.Calibration.Draft.Positions[1]);
            nav.Handle(PanelKey.Accept, state);
            for (int i = 0; i < 7; i++) Assert.Equal(Profile().Positions[i], state.Calibration.Draft.Positions[i], 10);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class PanelNavigationTests
    {
        private const string Upstairs = "00000000-0000-0000-0000-000000000001";
        private const string Downstairs = "00000000-0000-0000-0000-000000000002";
        private static PanelViewState Ready()
        {
            var state = new PanelViewState { Reached = true, Enabled = true, ServiceState = "streaming" };
            SetAreas(state, Upstairs, Downstairs);
            return state;
        }
        private static void SetAreas(PanelViewState state, params string[] ids)
        {
            state.Areas.ReadStatus(Upstairs, "Upstairs", JsonConvert.SerializeObject(ids.Select(id =>
                new EntertainmentArea(id, id == Upstairs ? "Upstairs" : "Downstairs"))));
        }
        private static void Focus(PanelNavigation nav, PanelViewState state, int row)
        {
            for (int i = 0; nav.HomeFocus != row && i < 10; i++) nav.Handle(PanelKey.Down, state);
            Assert.Equal(row, nav.HomeFocus);
        }
        private static PanelNavigation Open(PanelViewState state, int row)
        {
            var nav = new PanelNavigation();
            for (int i = 0; nav.HomeFocus != row && i < 10; i++) Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Down, state).Kind);
            Assert.Equal(row, nav.HomeFocus);
            nav.Handle(PanelKey.Accept, state);
            return nav;
        }

        [Theory]
        [InlineData("", "Connecting to TV service…")]
        [InlineData(PanelConnection.Timeout, "TV service unavailable")]
        [InlineData(PanelConnection.LaunchFailed, "TV service unavailable")]
        [InlineData(PanelConnection.Mismatch, "TV restart needed")]
        public void ConnectionFailuresReplaceTheSpinnerAndStaleServiceState(string error, string label)
        {
            var state = Ready();
            state.Reached = false;
            state.ConnectionError = error;
            state.Warning = "previous save issue";
            state.ServiceState = "restoring";
            state.LightColours = new[] { "abc123" };
            var scene = PanelScene.Create(new PanelNavigation(), state);
            Assert.Equal(label, scene.Elements.Single(e => e.Id == "connection").Text);
            Assert.Equal(error == "" ? PanelMotion.Blink : PanelMotion.None, scene.Elements.Single(e => e.Id == "connection-dot").Motion);
            Assert.DoesNotContain(scene.Elements, e => e.Id == "held" || e.Id == "save-warning" || e.Id == "state-spinner");
            if (error != "") Assert.Equal(error, scene.Elements.Single(e => e.Id == "status-body").Text);
        }

        [Fact]
        public void OnlyAValidDifferentVersionRequiresARestart()
        {
            Assert.Empty(PanelConnection.VersionError(PanelProtocol.Version));
            Assert.Equal(PanelConnection.Mismatch, PanelConnection.VersionError("1.2.8"));
            Assert.Equal(PanelConnection.Mismatch, PanelConnection.VersionError("2.0.0"));
            Assert.Equal(PanelConnection.InvalidReply, PanelConnection.VersionError(""));
            Assert.Equal(PanelConnection.InvalidReply, PanelConnection.VersionError("untrusted\ntext"));
        }

        [Fact]
        public void AfterSyncNeedsConfirmationAndKeepsAPendingEditAcrossAnOldPollAndQuickExit()
        {
            var state = Ready();
            var nav = Open(state, PanelNavigation.Settings);
            for (int i = 0; i < PanelNavigation.SettingsAfterSync; i++) nav.Handle(PanelKey.Down, state);
            string Row() => PanelScene.Create(nav, state).Elements.Single(e => e.Id == "after-sync-value").Text;
            Assert.Equal("Automatic", Row());
            state.Reached = false;
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Settings, nav.Page);
            state.Reached = true;
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.AfterSync, nav.Page);
            nav.Handle(PanelKey.Down, state);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Back, state).Kind);
            Assert.Equal("Automatic", Row());
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(0, nav.AfterSyncFocus);
            nav.Handle(PanelKey.Down, state);
            state.ServiceState = "error";
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            state.ServiceState = "streaming";
            var action = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelActionKind.AfterSync, action.Kind);
            Assert.Equal(RestoreMode.Hue, action.Value);
            Assert.Equal(PanelPage.Settings, nav.Page);
            state.AfterSync.Select(action.Value);
            state.AfterSync.ReadStatus(RestoreMode.Automatic);
            Assert.Equal("Saving…", Row());

            var request = new Dictionary<string, string>();
            PanelCloseRequest.WriteClose(request.Add, -1, state.Areas, state.Colours, afterSync: state.AfterSync);
            Assert.Equal(2, request.Count);
            Assert.Equal("0", request["hold_seconds"]);
            Assert.Equal("hue", request["after_sync"]);
            var reply = new Dictionary<string, string>();
            PanelProtocol.WriteStatus(reply.Add, true, true, "streaming", "Room", "", null, null, afterSync: "hue");
            state.AfterSync.ReadStatus(reply["after_sync"], request["after_sync"]);
            Assert.Equal("Hue app", Row());
            request.Clear();
            state.AfterSync.WriteRequest(request.Add);
            Assert.Empty(request);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(1, nav.AfterSyncFocus);
            nav.Handle(PanelKey.Down, state);
            Assert.Equal(RestoreMode.Overscan, nav.Handle(PanelKey.Accept, state).Value);
        }

        [Fact]
        public void AlternativeCaptureIsOfferedOnlyWhereTheServiceReportsItAndChangesOnAnExplicitToggle()
        {
            Func<PanelNavigation, PanelViewState, bool> shown = (n, s) =>
                PanelScene.Create(n, s).Elements.Any(e => e.Id == "alternative-capture-title");
            var state = Ready();
            var nav = Open(state, PanelNavigation.Settings);
            Assert.Equal(PanelPage.Settings, nav.Page);
            for (int i = 0; i < 6; i++) nav.Handle(PanelKey.Down, state);
            // Standard screen capture loaded: no switch, and focus stops on the last row shown.
            Assert.Equal(PanelNavigation.SettingsAfterSync, nav.SettingsFocus);
            Assert.False(shown(nav, state));
            state.CaptureChoiceAvailable = true;
            Assert.True(shown(nav, state));
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Down, state).Kind);
            Assert.Equal(PanelNavigation.SettingsCapture, nav.SettingsFocus);
            var enable = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelActionKind.AlternativeCapture, enable.Kind);
            Assert.Equal("true", enable.Value);
            state.AlternativeCapture = true;
            Assert.Equal("false", nav.Handle(PanelKey.Accept, state).Value);
            Assert.Equal(PanelPage.Settings, nav.Page);

            // All six choices fit above the footer without overlap.
            var scene = PanelScene.Create(nav, state);
            Func<string, PanelElement> element = id => scene.Elements.Single(e => e.Id == id);
            var art = element("art-border"); var after = element("after-sync-border"); var capture = element("alternative-capture-border");
            Assert.True(art.Y + art.Height < after.Y);
            Assert.True(after.Y + after.Height < capture.Y);
            Assert.True(capture.Y + capture.Height < element("footer-line").Y);
            Assert.Equal("On", element("alternative-capture-value-text").Text);

            // No longer offered: OK cannot toggle it, and focus returns to a row that is shown.
            state.CaptureChoiceAvailable = false;
            Assert.NotEqual(PanelActionKind.AlternativeCapture, nav.Handle(PanelKey.Down, state).Kind);
            Assert.Equal(PanelNavigation.SettingsAfterSync, nav.SettingsFocus);
            Assert.False(shown(nav, state));
        }

        [Fact]
        public void BrowsingEveryHomeRowNeverChangesLights()
        {
            var state = Ready();
            var nav = new PanelNavigation();
            for (int i = 0; i < 6; i++) Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Down, state).Kind);
            Assert.Equal(3, nav.HomeFocus);
            for (int i = 0; i < 6; i++) Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Up, state).Kind);
            Assert.Equal(0, nav.HomeFocus);
            var request = new Dictionary<string, string>();
            state.Areas.WriteRequest(request.Add);
            state.Colours.WriteRequest(request.Add);
            Assert.Empty(request);
        }

        [Fact]
        public void BrowsingAreaThenBackDoesNotChangeOrTransmitAnArea()
        {
            var state = Ready();
            var nav = Open(state, 1);
            Assert.Equal(Upstairs, nav.AreaFocus);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Down, state).Kind);
            Assert.Equal(Downstairs, nav.AreaFocus);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Back, state).Kind);
            Assert.Equal(PanelPage.Home, nav.Page);
            Assert.Equal(1, nav.HomeFocus);
            Assert.Equal(Upstairs, state.Areas.Selected);
            state.Areas.WriteRequest((_, __) => throw new Exception("Browsing sent a setting."));
        }

        [Fact]
        public void ConfirmedAreaSurvivesAnOldReplyAndImmediateClose()
        {
            var state = Ready();
            var nav = Open(state, 1);
            nav.Handle(PanelKey.Down, state);
            var action = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelActionKind.Area, action.Kind);
            Assert.True(state.Areas.Select(action.Value));
            SetAreas(state, Upstairs, Downstairs); // delayed status still says Upstairs
            Assert.True(state.Areas.Pending);
            Assert.Equal(PanelPage.Home, nav.Page);
            Assert.Equal(PanelActionKind.Close, nav.Handle(PanelKey.Back, state).Kind);
            var release = new Dictionary<string, string>();
            state.Areas.WriteRequest(release.Add);
            Assert.Equal(Downstairs, release["area_id"]);
        }

        [Fact]
        public void RefreshedListCannotChangeTheHighlightedRoomByReordering()
        {
            var state = Ready();
            var nav = Open(state, 1);
            nav.Handle(PanelKey.Down, state);
            SetAreas(state, Downstairs, Upstairs);
            Assert.Equal(Downstairs, nav.Handle(PanelKey.Accept, state).Value);
        }

        [Fact]
        public void DeletedHighlightedAreaCannotConfirmADifferentRoom()
        {
            var state = Ready();
            var nav = Open(state, 1);
            nav.Handle(PanelKey.Down, state);
            SetAreas(state, Upstairs);
            Assert.Equal(PanelActionKind.RefreshAreas, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.Equal(PanelPage.Areas, nav.Page);
            Assert.False(state.Areas.Select(Downstairs));
        }

        [Fact]
        public void EmptyAreaListOffersRefreshAndIsNotATrap()
        {
            var state = Ready();
            SetAreas(state);
            var nav = Open(state, 1);
            nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Up, state);
            Assert.Equal(PanelActionKind.RefreshAreas, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Back, state).Kind);
            Assert.Equal(PanelActionKind.Close, nav.Handle(PanelKey.Back, state).Kind);
        }

        [Fact]
        public void LongAreaListScrollsToRefreshWithoutWritingSettings()
        {
            var state = Ready();
            SetAreas(state, Enumerable.Range(1, 12).Select(i => "00000000-0000-0000-0000-" + i.ToString("D12")).ToArray());
            var nav = Open(state, 1);
            for (int i = 0; i < 12; i++) Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Down, state).Kind);
            Assert.Equal(PanelActionKind.RefreshAreas, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.Contains(PanelScene.Create(nav, state).Elements, e => e.Text == "13 / 13");
        }

        [Fact]
        public void ColourPickerRequiresConfirmationAndDoesNotApplyOnBack()
        {
            var state = Ready();
            var nav = Open(state, 2);
            nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Back, state);
            Assert.Equal(ColourModes.Average, state.Colours.Selected);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(0, nav.ColourFocus);
            nav.Handle(PanelKey.Down, state);
            var action = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelActionKind.Colour, action.Kind);
            state.Colours.Select(action.Value);
            Assert.Equal(ColourModes.Dominant, state.Colours.Selected);
        }

        [Fact]
        public void EveryArrowOnlyMovesFocusAndNeverChangesASetting()
        {
            var state = Ready();
            foreach (var page in new[] { PanelNavigation.Room, PanelNavigation.Colour })
            {
                var nav = new PanelNavigation();
                for (int i = 0; i < 10; i++) Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Right, state).Kind);
                for (int i = 0; i < 10; i++) Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Left, state).Kind);
                nav = Open(state, page);
                foreach (var key in new[] { PanelKey.Down, PanelKey.Up, PanelKey.Right, PanelKey.Left })
                    Assert.Equal(PanelActionKind.None, nav.Handle(key, state).Kind);
            }
            Assert.Equal(ColourModes.Average, state.Colours.Selected);
            Assert.Equal(Upstairs, state.Areas.Selected);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void StartAndResumeAreOneActionThatEnablesAndCloses(bool enabled)
        {
            var state = Ready();
            state.Enabled = enabled;
            var action = new PanelNavigation().Handle(PanelKey.Accept, state);
            Assert.Equal(PanelActionKind.StartAndClose, action.Kind);
            Assert.Equal("true", action.Value);
        }

        [Fact]
        public void StopHasASeparateStableFocusWhileRepliesArrive()
        {
            var state = Ready();
            var nav = new PanelNavigation();
            nav.Handle(PanelKey.Down, state);
            Assert.Equal(PanelNavigation.Stop, nav.HomeFocus);
            state.Enabled = false;
            state.PowerPending = true;
            Assert.Equal(PanelNavigation.Stop, nav.FocusedHomeItem(state));
            Assert.False(state.CanStart);
            state.PowerPending = false;
            state.ServiceState = "off";
            Assert.Equal(PanelNavigation.Stop, nav.FocusedHomeItem(state));
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            nav.Handle(PanelKey.Up, state);
            Assert.Equal(PanelActionKind.StartAndClose, nav.Handle(PanelKey.Accept, state).Kind);
        }

        [Fact]
        public void RepeatedOkOnRetryCannotStartSyncWhenTheConnectionRecovers()
        {
            var state = new PanelViewState();
            var nav = new PanelNavigation();
            Focus(nav, state, PanelNavigation.Retry);
            Assert.Equal(PanelActionKind.Retry, nav.Handle(PanelKey.Accept, state).Kind);
            state.Reached = true;
            SetAreas(state, Upstairs);
            Assert.Equal(PanelNavigation.Retry, nav.FocusedHomeItem(state));
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
        }

        [Fact]
        public void BackWhileOffNeverEnablesSync()
        {
            var state = Ready(); state.Enabled = false;
            var action = new PanelNavigation().Handle(PanelKey.Back, state);
            Assert.Equal(PanelActionKind.Close, action.Kind);
            Assert.Null(action.Value);
        }

        [Theory]
        [InlineData("streaming")]
        [InlineData("retrying")]
        [InlineData("error")]
        public void UserCanAlwaysRequestOffWhenTheServiceReportsEnabled(string session)
        {
            var state = Ready();
            state.ServiceState = session;
            var nav = new PanelNavigation();
            nav.Handle(PanelKey.Down, state);
            var action = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelActionKind.Power, action.Kind);
            Assert.Equal("false", action.Value);
        }

        [Fact]
        public void MissingSetupCannotEnableSyncButHelpRemainsAvailable()
        {
            var state = Ready();
            state.ServiceState = "error";
            state.Enabled = false;
            var nav = new PanelNavigation();
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.Equal(PanelPage.Home, nav.Page);
            nav = Open(state, PanelNavigation.Help);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Details, nav.Page);
            nav.Handle(PanelKey.Back, state);
            Assert.Equal(PanelPage.Help, nav.Page);
        }

        [Fact]
        public void DisconnectedServiceStillAllowsRetryHelpAndExit()
        {
            var state = new PanelViewState();
            var nav = new PanelNavigation();
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            Focus(nav, state, PanelNavigation.Retry);
            Assert.Equal(PanelActionKind.Retry, nav.Handle(PanelKey.Accept, state).Kind);
            Focus(nav, state, PanelNavigation.Help);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Help, nav.Page);
            nav.Handle(PanelKey.Back, state);
            Assert.Equal(PanelActionKind.Close, nav.Handle(PanelKey.Back, state).Kind);
        }

        [Fact]
        public void DiagnosticsStayOutOfHomeAndDoNotReplaceRemoteInstructions()
        {
            var state = Ready();
            state.Startup = "Last start: DTLS 0.4s";
            state.Stats = "sent=225 rate=25.0";
            state.Error = "Example detailed error";
            var nav = new PanelNavigation();
            var home = PanelScene.Create(nav, state);
            Assert.DoesNotContain(home.Elements, e => e.Text != null && (e.Text.Contains(state.Stats) || e.Text.Contains(state.Startup)));
            Assert.Contains(home.Elements, e => e.Id == "footer-key" && e.Text == "BACK");
            nav = Open(state, 3);
            nav.Handle(PanelKey.Accept, state);
            Assert.Contains(PanelScene.Create(nav, state).Elements, e => e.Text != null && e.Text.Contains(state.Error));
            nav.Handle(PanelKey.Left, state);
            nav.Handle(PanelKey.Left, state);
            Assert.Contains(PanelScene.Create(nav, state).Elements, e => e.Text != null && e.Text.Contains(state.Stats));
            nav.Handle(PanelKey.Right, state);
            Assert.Contains(PanelScene.Create(nav, state).Elements, e => e.Text != null && e.Text.Contains(state.Startup));
            nav.Handle(PanelKey.Right, state);
            Assert.Contains(PanelScene.Create(nav, state).Elements, e => e.Text != null && e.Text.Contains(state.Error));
        }

        [Theory]
        [InlineData("restoring", false, "Returning your\nlights.")]
        [InlineData("restoring", true, "Returning your\nlights.")]
        [InlineData("off", false, "Ready when\nyou are.")]
        [InlineData("streaming", true, "Back to your\nprogram.")]
        [InlineData("connecting", true, "Back to your\nprogram.")]
        public void HomeDistinguishesRequestedPowerFromSessionProgress(string session, bool on, string title)
        {
            var state = Ready();
            state.ServiceState = session;
            state.Enabled = on;
            Assert.Equal(title, string.Join("\n", PanelScene.Create(new PanelNavigation(), state).Elements
                .Where(e => e.Id.StartsWith("status-title-", StringComparison.Ordinal)).Select(e => e.Text)));
        }

        [Fact]
        public void PendingOffDoesNotClaimTheSessionHasAlreadyStopped()
        {
            var state = Ready();
            state.Enabled = false;
            state.PowerPending = true;
            Assert.Equal("Returning your\nlights.", string.Join("\n", PanelScene.Create(new PanelNavigation(), state).Elements
                .Where(e => e.Id.StartsWith("status-title-", StringComparison.Ordinal)).Select(e => e.Text)));
        }
    }
}

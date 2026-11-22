using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class PanelSetupTests
    {
        const string Context = "00000000-0000-0000-0000-000000000099";
        const string Bridge1 = "001788fffe000001", Bridge2 = "001788fffe000002";
        const string Room = "00000000-0000-0000-0000-000000000001";
        static Dictionary<string, string> Fields(string stage, bool busy = false, string context = Context, string request = "",
            params string[] bridgeIds)
        {
            return new Dictionary<string, string>
            {
                ["setup_context"] = context, ["setup_stage"] = stage, ["setup_busy"] = busy ? "true" : "false",
                ["setup_bridges"] = JsonConvert.SerializeObject(bridgeIds.Select(id => new PairingBridge(id, "192.0.2.2", "Bridge"))),
                ["setup_areas"] = "[{\"id\":\"" + Room + "\",\"name\":\"Room\"}]", ["setup_request"] = request,
            };
        }
        static bool Read(PanelSetup setup, Dictionary<string, string> fields)
        { return setup.ReadStatus(key => fields.TryGetValue(key, out var value) ? value : ""); }
        static PanelViewState State(string stage, params string[] bridges)
        {
            var state = new PanelViewState { Reached = true, ServiceState = "setup" };
            Read(state.Setup, Fields(stage, bridgeIds: bridges));
            return state;
        }
        static PanelNavigation OnPage(PanelViewState state)
        { var nav = new PanelNavigation(); nav.UpdateSetup(state); return nav; }

        [Fact]
        public void FirstRunOpensSetupAndNeverEnablesStart()
        {
            var state = State("welcome"); var nav = OnPage(state);
            Assert.Equal(PanelPage.Setup, nav.Page); Assert.False(state.CanStart);
            Assert.Equal("discover", nav.Handle(PanelKey.Accept, state).Value);
            Assert.Equal(PanelActionKind.Close, nav.Handle(PanelKey.Back, state).Kind);
        }

        [Fact]
        public void BridgeDiscoveryWaitsForExplicitSelectionAndArrowsOnlyMoveFocus()
        {
            var state = State("bridges", Bridge1, Bridge2); var nav = OnPage(state);
            Assert.Equal("b:" + Bridge1, nav.SetupFocus);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Down, state).Kind);
            var action = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelActionKind.Setup, action.Kind); Assert.Equal("choose", action.Value);
            Assert.Equal(Bridge2, action.Parameter);
        }

        [Fact]
        public void BridgeFocusSurvivesReorderAndDeletedBridgeCannotBeConfirmed()
        {
            var state = State("bridges", Bridge1, Bridge2); var nav = OnPage(state);
            nav.Handle(PanelKey.Down, state);
            Read(state.Setup, Fields("bridges", bridgeIds: new[] { Bridge2, Bridge1 })); nav.UpdateSetup(state);
            Assert.Equal(Bridge2, nav.Handle(PanelKey.Accept, state).Parameter);
            Read(state.Setup, Fields("bridges", bridgeIds: new[] { Bridge1 })); nav.UpdateSetup(state);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
        }

        [Fact]
        public void PairingRequiresAnotherOkAndBackReturnsToBridges()
        {
            var state = State("button"); var nav = OnPage(state);
            Assert.Equal("pair", nav.Handle(PanelKey.Accept, state).Value);
            Assert.Equal("discover", nav.Handle(PanelKey.Back, state).Value);
        }

        [Theory]
        [InlineData("button")]
        [InlineData("bridges")]
        [InlineData("areas")]
        public void BusySetupIgnoresExtraOkAndBackCancels(string stage)
        {
            var state = State(stage); Read(state.Setup, Fields(stage, true)); var nav = OnPage(state);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.Equal(PanelActionKind.CancelSetup, nav.Handle(PanelKey.Back, state).Kind);
            state.Reached = false;
            Assert.Equal(PanelActionKind.Close, nav.Handle(PanelKey.Back, state).Kind);
        }

        [Fact]
        public void RoomConfirmationFinishesSetupWithoutStartingLights()
        {
            var state = State("areas"); var nav = OnPage(state);
            var action = nav.Handle(PanelKey.Accept, state);
            Assert.Equal("area", action.Value); Assert.Equal(Room, action.Parameter);
            Assert.Equal(PanelPage.Setup, nav.Page);
            Read(state.Setup, Fields("ready")); nav.UpdateSetup(state);
            Assert.Equal(PanelPage.Home, nav.Page); Assert.Equal(PanelNavigation.Start, nav.HomeFocus);
            Assert.False(state.Enabled);
        }

        [Fact]
        public void ManualAddressCanBeEnteredWithNumbersOrArrowsAndBackCancels()
        {
            var state = State("welcome"); var nav = OnPage(state);
            nav.Handle(PanelKey.Down, state); nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.ManualIp, nav.Page);
            foreach (int octet in new[] { 10, 0, 0, 25 })
            {
                foreach (char digit in octet.ToString()) nav.EnterIpDigit(digit - '0', state);
                nav.Handle(PanelKey.Accept, state);
            }
            var action = nav.Handle(PanelKey.Accept, state);
            Assert.Equal("manual", action.Value); Assert.Equal("10.0.0.25", action.Parameter);
            nav.Handle(PanelKey.Left, state); nav.Handle(PanelKey.Up, state);
            Assert.Equal(26, nav.IpOctets[3]);
            nav.Handle(PanelKey.Back, state); Assert.Equal(PanelPage.Setup, nav.Page);
        }

        [Fact]
        public void ResetIsAvailableFromHelpWithKeepPairingFocusedByDefault()
        {
            var state = State("ready"); var nav = new PanelNavigation();
            // Reach Help by identity: the number of rows above it may grow.
            for (int i = 0; nav.HomeFocus != PanelNavigation.Help && i < 10; i++) nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Accept, state); Assert.Equal(PanelPage.Help, nav.Page);
            nav.Handle(PanelKey.Down, state); nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Reset, nav.Page); Assert.Equal(0, nav.ResetFocus);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.Equal(PanelPage.Help, nav.Page);
            nav.Handle(PanelKey.Accept, state); nav.Handle(PanelKey.Right, state);
            var action = nav.Handle(PanelKey.Accept, state);
            Assert.Equal("reset", action.Value); Assert.Equal(PanelActionKind.Setup, action.Kind);
        }

        [Fact]
        public void ResetAlsoWorksBeforeAnAreaExistsAndSurvivesRepaints()
        {
            var state = State("areas"); var nav = OnPage(state);
            nav.Handle(PanelKey.Down, state); nav.Handle(PanelKey.Down, state); nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Reset, nav.Page);
            PanelScene.Create(nav, state); Assert.Equal(PanelPage.Reset, nav.Page);
            nav.Handle(PanelKey.Back, state); Assert.Equal(PanelPage.Setup, nav.Page);
        }

        [Fact]
        public void ResetInProgressLetsBackCloseButNeverStartsAnotherReset()
        {
            var state = State("resetting"); Read(state.Setup, Fields("resetting", true)); var nav = OnPage(state);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.Equal(PanelActionKind.Close, nav.Handle(PanelKey.Back, state).Kind);
        }

        [Fact]
        public void RequestKeepsAnIdAcrossLostRepliesAndClearsOnlyWhenAcknowledged()
        {
            var setup = State("button").Setup;
            setup.Request("pair", null);
            var first = new Dictionary<string, string>(); setup.WriteRequest(first.Add);
            Read(setup, Fields("button")); Assert.True(setup.Busy);
            var retry = new Dictionary<string, string>(); setup.WriteRequest(retry.Add);
            Assert.Equal(first["setup_request"], retry["setup_request"]);
            Read(setup, Fields("button", request: first["setup_request"])); Assert.False(setup.Busy);
            var done = new Dictionary<string, string>(); setup.WriteRequest(done.Add);
            Assert.False(done.ContainsKey("setup_action"));
        }

        [Fact]
        public void ChangedPairingContextDropsPendingResetAndSignalsOldRoomAndPowerMustBeDiscarded()
        {
            var setup = State("ready").Setup; setup.Request("reset", null);
            string next = Guid.NewGuid().ToString();
            Assert.True(Read(setup, Fields("welcome", context: next)));
            Assert.False(setup.Busy);
            var request = new Dictionary<string, string>(); setup.WriteRequest(request.Add);
            Assert.Equal(next, request["setup_context"]); Assert.False(request.ContainsKey("setup_action"));
        }

        [Fact]
        public void MissingSetupFieldsDoNotHideServiceStartupErrors()
        {
            var setup = new PanelSetup();
            Assert.False(setup.ReadStatus(key => key == "state" ? "error" : ""));
        }
    }
}

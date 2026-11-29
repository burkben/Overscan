using System.Linq;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    /// <summary>TV remote navigation and status for local device pairing.</summary>
    public class PanelApiPageTests
    {
        private static PanelViewState Ready()
        { return new PanelViewState { Reached = true, Enabled = false, ServiceState = "off" }; }

        private static PanelNavigation OpenHelp(PanelViewState state)
        {
            var nav = new PanelNavigation();
            for (int i = 0; nav.HomeFocus != PanelNavigation.Help && i < 10; i++) nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Help, nav.Page);
            return nav;
        }

        [Fact]
        public void TheFourthHelpButtonOpensThePageAndBackClosesTheCode()
        {
            var state = Ready();
            var nav = OpenHelp(state);
            for (int i = 0; i < 5; i++) nav.Handle(PanelKey.Right, state);
            Assert.Equal(3, nav.HelpFocus);
            var open = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Api, nav.Page);
            Assert.Equal(PanelActionKind.ApiPairing, open.Kind);
            Assert.Equal("open", open.Value);
            var close = nav.Handle(PanelKey.Back, state);
            Assert.Equal(PanelPage.Help, nav.Page);
            Assert.Equal(PanelActionKind.ApiPairing, close.Kind);
            Assert.Equal("close", close.Value);
        }

        private static PanelNavigation OpenPhone(PanelViewState state)
        {
            var nav = new PanelNavigation();
            for (int i = 0; nav.HomeFocus != PanelNavigation.Phone && i < 10; i++)
                Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Down, state).Kind);
            Assert.Equal(PanelNavigation.Phone, nav.HomeFocus);
            var open = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelActionKind.ApiPairing, open.Kind);
            Assert.Equal("open", open.Value);
            Assert.Equal(PanelPage.Api, nav.Page);
            return nav;
        }

        [Fact]
        public void CancellingPhonePairingReturnsToTheHomeShortcut()
        {
            var state = Ready();
            var nav = OpenPhone(state);
            var back = nav.Handle(PanelKey.Back, state);
            Assert.Equal(PanelActionKind.ApiPairing, back.Kind);
            Assert.Equal("close", back.Value);
            Assert.Equal(PanelPage.Home, nav.Page);
            Assert.Equal(PanelNavigation.Phone, nav.HomeFocus);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void ANewPairingFinishesInOnePressFromEitherEntry(bool viaHelp, bool useBack)
        {
            var state = Ready();
            var nav = viaHelp ? OpenApi(state) : OpenPhone(state);
            state.ApiRegistered = "My phone";
            state.ApiClients = 1;
            state.ApiCode = "K7Q2MX";
            var scene = PanelScene.Create(nav, state);
            Assert.Contains(scene.Elements, e => e.Text == "Back to TV");
            Assert.Contains(scene.Elements, e => e.Text != null && e.Text.Contains("My phone"));
            Assert.Contains(scene.Elements, e => e.Text == "K 7 Q 2 M X");
            Assert.Equal(PanelActionKind.Close, nav.Handle(useBack ? PanelKey.Back : PanelKey.Accept, state).Kind);
        }

        private static PanelNavigation OpenApi(PanelViewState state)
        {
            var nav = OpenHelp(state);
            for (int i = 0; i < 3; i++) nav.Handle(PanelKey.Right, state);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Api, nav.Page);
            return nav;
        }

        [Fact]
        public void ForgettingDevicesNeedsAConfirmationThatDefaultsToKeeping()
        {
            var state = Ready();
            state.ApiClients = 2;
            var nav = OpenApi(state);
            nav.Handle(PanelKey.Right, state);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.True(nav.ApiForgetConfirm);
            Assert.Equal(0, nav.ApiForgetFocus);
            // OK on the default keeps the devices.
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.False(nav.ApiForgetConfirm);
            nav.Handle(PanelKey.Accept, state);
            nav.Handle(PanelKey.Right, state);
            Assert.Equal(1, nav.ApiForgetFocus);
            Assert.Equal(PanelActionKind.ApiForget, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.False(nav.ApiForgetConfirm);
            Assert.Equal(PanelPage.Api, nav.Page);
        }

        [Fact]
        public void BackCancelsTheConfirmationWithoutClosingTheCode()
        {
            var state = Ready();
            state.ApiClients = 1;
            var nav = OpenApi(state);
            nav.Handle(PanelKey.Right, state);
            nav.Handle(PanelKey.Accept, state);
            nav.Handle(PanelKey.Right, state);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Back, state).Kind);
            Assert.Equal(PanelPage.Api, nav.Page);
            Assert.False(nav.ApiForgetConfirm);
            var close = nav.Handle(PanelKey.Back, state);
            Assert.Equal(PanelActionKind.ApiPairing, close.Kind);
            Assert.Equal(PanelPage.Help, nav.Page);
        }

        [Fact]
        public void NothingToForgetMeansNoConfirmation()
        {
            var state = Ready();
            var nav = OpenApi(state);
            nav.Handle(PanelKey.Right, state);
            var scene = PanelScene.Create(nav, state);
            Assert.Contains(scene.Elements, e => e.Id == "api-forget-border" && e.Asset.Contains("disabled"));
            nav.Handle(PanelKey.Accept, state);
            Assert.False(nav.ApiForgetConfirm);
        }

        [Fact]
        public void TheConfirmationNamesHowManyDevicesGo()
        {
            var state = Ready();
            state.ApiClients = 2;
            var nav = OpenApi(state);
            Assert.DoesNotContain(PanelScene.Create(nav, state).Elements, e => e.Id == "api-forget-halo");
            nav.Handle(PanelKey.Right, state);
            Assert.Contains(PanelScene.Create(nav, state).Elements, e => e.Id == "api-forget-halo");
            nav.Handle(PanelKey.Accept, state);
            var scene = PanelScene.Create(nav, state);
            Assert.Equal("Forget all 2 devices? Each must register again.", scene.Elements.Single(e => e.Id == "api-forget-question").Text);
            Assert.Contains(scene.Elements, e => e.Id == "api-forget-cancel-halo");
            Assert.Contains(scene.Elements, e => e.Id == "api-forget-confirm-border" && e.Asset.Contains("danger"));
            Assert.DoesNotContain(scene.Elements, e => e.Id == "api-forget-border");
            state.ApiClients = 1;
            Assert.Equal("Forget the registered device? Each must register again.",
                PanelScene.Create(nav, state).Elements.Single(e => e.Id == "api-forget-question").Text);
        }

        [Fact]
        public void ForgettingThenPairingAgainShowsTheNewResult()
        {
            var state = Ready();
            var nav = OpenPhone(state);
            state.ApiClients = 1;
            state.ApiRegistered = "My phone";
            PanelScene.Create(nav, state);
            nav.Handle(PanelKey.Right, state);
            nav.Handle(PanelKey.Accept, state);
            nav.Handle(PanelKey.Right, state);
            Assert.Equal(PanelActionKind.ApiForget, nav.Handle(PanelKey.Accept, state).Kind);
            state.ApiRegistered = "";
            state.ApiClients = 0;
            var empty = PanelScene.Create(nav, state);
            Assert.DoesNotContain(empty.Elements, e => e.Text == "Back to TV");
            Assert.Contains(empty.Elements, e => e.Id == "api-back-tv-halo");
            state.ApiRegistered = "My phone";
            state.ApiClients = 1;
            Assert.Equal(PanelActionKind.Close, nav.Handle(PanelKey.Accept, state).Kind);
        }

        [Fact]
        public void APreviousRegistrationIsNotReportedAsANewPairingOnEntry()
        {
            var state = Ready();
            state.ApiClients = 1;
            state.ApiRegistered = "Other device";
            var nav = OpenPhone(state);
            Assert.DoesNotContain(PanelScene.Create(nav, state).Elements, e => e.Text == "Back to TV");
            nav.Handle(PanelKey.Right, state);
            state.ApiRegistered = "My phone";
            var paired = PanelScene.Create(nav, state);
            Assert.Contains(paired.Elements, e => e.Id == "api-back-tv-halo");
            Assert.Equal(PanelActionKind.Close, nav.Handle(PanelKey.Accept, state).Kind);
        }

        [Fact]
        public void TheExistingHelpButtonsKeepTheirPlaces()
        {
            var state = Ready();
            var nav = OpenHelp(state);
            nav.Handle(PanelKey.Right, state); nav.Handle(PanelKey.Right, state);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Response, nav.Page);
            var help = PanelScene.Create(OpenHelp(state), state);
            var buttons = new[] { "technical", "change-bridge", "response", "home-automation" }
                .Select(id => help.Elements.Single(e => e.Id == id + "-border")).ToArray();
            for (int i = 1; i < buttons.Length; i++) Assert.True(buttons[i].X >= buttons[i - 1].X + buttons[i - 1].Width);
            Assert.True(buttons[3].X + buttons[3].Width <= 1208);
        }

        [Fact]
        public void TheCodeIsShownOnlyWhileTheServiceHoldsOneOpen()
        {
            var state = Ready();
            var nav = OpenHelp(state);
            for (int i = 0; i < 3; i++) nav.Handle(PanelKey.Right, state);
            nav.Handle(PanelKey.Accept, state);
            var waiting = PanelScene.Create(nav, state);
            Assert.Equal("Getting a code…", waiting.Elements.Single(e => e.Id == "api-code").Text);

            state.ApiCode = "K7Q2MX"; state.ApiAddress = "192.0.2.40";
            var shown = PanelScene.Create(nav, state);
            Assert.Equal("K 7 Q 2 M X", shown.Elements.Single(e => e.Id == "api-code").Text);
            Assert.Equal("http://192.0.2.40:8765", shown.Elements.Single(e => e.Id == "api-register").Text);
            Assert.Equal("Waiting for a device…", shown.Elements.Single(e => e.Id == "api-status").Text);

            state.ApiRegistered = "Home Assistant"; state.ApiClients = 1;
            var registered = PanelScene.Create(nav, state);
            Assert.Contains(registered.Elements, e => e.Text != null && e.Text.Contains("Home Assistant"));
            Assert.Equal("1 device can control sync.", registered.Elements.Single(e => e.Id == "api-clients").Text);
            Assert.All(registered.Elements, e => Assert.True(e.X >= 0 && e.Y >= 0 && e.X + e.Width <= 1280 + 40 && e.Y + e.Height <= 720 + 40, e.Id));
        }

        [Fact]
        public void TheCodeNeverAppearsElsewhere()
        {
            var state = Ready();
            state.ApiCode = "K7Q2MX";
            var nav = OpenHelp(state);
            Assert.DoesNotContain(PanelScene.Create(nav, state).Elements, e => e.Text != null && e.Text.Replace(" ", "").Contains("K7Q2MX"));
            Assert.DoesNotContain(PanelScene.Create(new PanelNavigation(), state).Elements, e => e.Text != null && e.Text.Replace(" ", "").Contains("K7Q2MX"));
        }

        [Fact]
        public void TheProtocolCarriesTheCodeOnlyWhenOpen()
        {
            var fields = new System.Collections.Generic.Dictionary<string, string>();
            PanelProtocol.WriteApi((k, v) => fields[k] = v, null, "192.0.2.40", 8765, "", 2);
            Assert.False(fields.ContainsKey("api_code"));
            Assert.False(fields.ContainsKey("api_registered"));
            Assert.Equal("2", fields["api_clients"]);
            Assert.Equal("8765", fields["api_port"]);
            PanelProtocol.WriteApi((k, v) => fields[k] = v, "K7Q2MX", null, 8765, "Phone", 3);
            Assert.Equal("K7Q2MX", fields["api_code"]);
            Assert.Equal("Phone", fields["api_registered"]);
        }
    }
}

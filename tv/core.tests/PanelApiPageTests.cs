using System.Linq;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    /// <summary>Settings → External access.</summary>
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

        private static PanelNavigation OpenSettings(PanelViewState state)
        {
            var nav = new PanelNavigation();
            for (int i = 0; nav.HomeFocus != PanelNavigation.Settings && i < 10; i++) nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Settings, nav.Page);
            return nav;
        }

        [Fact]
        public void TheSecondSettingOpensThePageAndBackClosesTheCode()
        {
            var state = Ready();
            var nav = OpenSettings(state);
            nav.Handle(PanelKey.Down, state);
            Assert.Equal(PanelNavigation.SettingsApi, nav.SettingsFocus);
            var open = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Api, nav.Page);
            Assert.Equal(PanelActionKind.ApiPairing, open.Kind);
            Assert.Equal("open", open.Value);
            // Arrows and OK do nothing on the page.
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Down, state).Kind);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            var close = nav.Handle(PanelKey.Back, state);
            Assert.Equal(PanelPage.Settings, nav.Page);
            Assert.Equal(PanelNavigation.SettingsApi, nav.SettingsFocus);
            Assert.Equal(PanelActionKind.ApiPairing, close.Kind);
            Assert.Equal("close", close.Value);
        }

        private static PanelNavigation OpenApi(PanelViewState state)
        {
            var nav = OpenSettings(state);
            nav.Handle(PanelKey.Down, state);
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
        public void SelectADeviceByNameAndConfirmItWithoutAStaleIndexRemovingAnotherClient()
        {
            var state = Ready();
            state.ApiClients = 2;
            state.ApiNames = new[] { "Home Assistant", "HA settings" };
            var nav = OpenApi(state);
            nav.Handle(PanelKey.Left, state);
            Assert.Equal("HA settings", nav.ApiForgetTarget);
            nav.Handle(PanelKey.Accept, state);
            Assert.Contains(PanelScene.Create(nav, state).Elements,
                e => e.Id == "api-forget-question" && e.Text.Contains("HA settings"));
            state.ApiNames = new[] { "HA settings", "Home Assistant" };
            nav.Handle(PanelKey.Right, state);
            var remove = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelActionKind.ApiForget, remove.Kind);
            Assert.Equal("HA settings", remove.Value);
            Assert.Null(nav.ApiForgetTarget);
            nav.Handle(PanelKey.Right, state);
            nav.Handle(PanelKey.Accept, state);
            state.ApiNames = new[] { "Home Assistant" };
            nav.Handle(PanelKey.Right, state);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
        }

        [Fact]
        public void BackCancelsTheConfirmationWithoutClosingTheCode()
        {
            var state = Ready();
            state.ApiClients = 1;
            var nav = OpenApi(state);
            nav.Handle(PanelKey.Accept, state);
            nav.Handle(PanelKey.Right, state);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Back, state).Kind);
            Assert.Equal(PanelPage.Api, nav.Page);
            Assert.False(nav.ApiForgetConfirm);
            var close = nav.Handle(PanelKey.Back, state);
            Assert.Equal(PanelActionKind.ApiPairing, close.Kind);
            Assert.Equal(PanelPage.Settings, nav.Page);
        }

        [Fact]
        public void NothingToForgetMeansNoConfirmation()
        {
            var state = Ready();
            var nav = OpenApi(state);
            nav.Handle(PanelKey.Accept, state);
            Assert.False(nav.ApiForgetConfirm);
            var scene = PanelScene.Create(nav, state);
            Assert.Contains(scene.Elements, e => e.Id == "api-forget-border" && e.Asset.Contains("disabled"));
            state.ApiClients = 3; state.Reached = false;
            nav.Handle(PanelKey.Accept, state);
            Assert.False(nav.ApiForgetConfirm);
        }

        [Fact]
        public void TheConfirmationNamesHowManyDevicesGo()
        {
            var state = Ready();
            state.ApiClients = 2;
            var nav = OpenApi(state);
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
        public void HelpHasTwoButtonsInOneRowAboveTheFooter()
        {
            var state = Ready();
            var help = PanelScene.Create(OpenHelp(state), state);
            Assert.Equal("Help", help.Elements.Single(e => e.Id == "page-title").Text);
            var buttons = new[] { "technical", "change-bridge" }
                .Select(id => help.Elements.Single(e => e.Id == id + "-border")).ToArray();
            int footer = help.Elements.Single(e => e.Id == "footer-line").Y;
            for (int i = 1; i < buttons.Length; i++)
            {
                Assert.Equal(buttons[0].Y, buttons[i].Y);
                Assert.True(buttons[i].X >= buttons[i - 1].X + buttons[i - 1].Width);
            }
            Assert.True(buttons[1].X + buttons[1].Width <= 1208);
            Assert.True(buttons[0].Y + buttons[0].Height < footer);
            Assert.True(buttons[0].Y >= help.Elements.Single(e => e.Id == "help-card-3-border").Y + 124);
            Assert.DoesNotContain(help.Elements, e => e.Id == "settings-border" || e.Id == "response-border"
                || e.Id == "external-access-border" || e.Id == "wake-border");
        }

        [Fact]
        public void SettingsListsResponseExternalAccessAndResumeOnWake()
        {
            var state = Ready();
            state.Response.ReadStatus(ResponseModes.Direct);
            var nav = OpenSettings(state);
            var scene = PanelScene.Create(nav, state);
            Assert.Equal("Settings", scene.Elements.Single(e => e.Id == "page-title").Text);
            Assert.Equal("Direct", scene.Elements.Single(e => e.Id == "response-value").Text);
            Assert.Equal("No devices", scene.Elements.Single(e => e.Id == "external-access-value").Text);
            state.ApiClients = 2;
            Assert.Equal("2 devices", PanelScene.Create(nav, state).Elements.Single(e => e.Id == "external-access-value").Text);
            // Top to bottom, each row clear of the next and of the footer.
            var rows = new[] { "response", "external-access", "wake" }
                .Select(id => scene.Elements.Single(e => e.Id == id + "-border")).ToArray();
            for (int i = 1; i < rows.Length; i++) Assert.True(rows[i].Y >= rows[i - 1].Y + rows[i - 1].Height);
            Assert.True(rows[2].Y + rows[2].Height < scene.Elements.Single(e => e.Id == "footer-line").Y);
            // OK on the first row opens the response picker; BACK returns here, then to the main menu.
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Response, nav.Page);
            nav.Handle(PanelKey.Back, state);
            Assert.Equal(PanelPage.Settings, nav.Page);
            nav.Handle(PanelKey.Back, state);
            Assert.Equal(PanelPage.Home, nav.Page);
            Assert.Equal(PanelNavigation.Settings, nav.HomeFocus);
        }

        [Fact]
        public void HomeHasSettingsAndHelpButtonsSideBySideInTheFooter()
        {
            var state = Ready();
            var nav = new PanelNavigation();
            for (int i = 0; nav.HomeFocus != PanelNavigation.Settings && i < 10; i++) nav.Handle(PanelKey.Down, state);
            var home = PanelScene.Create(nav, state);
            var settings = home.Elements.Single(e => e.Id == "settings-border");
            var help = home.Elements.Single(e => e.Id == "help-border");
            Assert.Equal("Settings", home.Elements.Single(e => e.Id == "settings-text").Text);
            Assert.Equal("Help", home.Elements.Single(e => e.Id == "help-text").Text);
            Assert.Contains(home.Elements, e => e.Id == "settings-halo");
            // Both icons are bundled images of one size, so neither changes colour on focus.
            var settingsIcon = home.Elements.Single(e => e.Id == "settings-icon");
            var helpIcon = home.Elements.Single(e => e.Id == "help-icon");
            Assert.Equal("design-home-syncoff-10.png", settingsIcon.Asset);
            Assert.Equal(PanelElementKind.Image, settingsIcon.Kind);
            Assert.Equal(helpIcon.Width, settingsIcon.Width);
            Assert.Equal(helpIcon.Height, settingsIcon.Height);
            Assert.Equal(helpIcon.Y, settingsIcon.Y);
            Assert.Null(settingsIcon.Tint);
            Assert.Equal(settings.Y, help.Y);
            Assert.True(settings.X + settings.Width < help.X);
            Assert.True(help.X + help.Width <= 1208);
            // DOWN goes from Settings to Help, and OK there opens Help.
            nav.Handle(PanelKey.Down, state);
            Assert.Equal(PanelNavigation.Help, nav.HomeFocus);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Help, nav.Page);
        }

        [Fact]
        public void TheCodeIsShownOnlyWhileTheServiceHoldsOneOpen()
        {
            var state = Ready();
            var nav = OpenApi(state);
            var waiting = PanelScene.Create(nav, state);
            Assert.Equal("Getting a code…", waiting.Elements.Single(e => e.Id == "api-code").Text);

            state.ApiCode = "K7Q2MX"; state.ApiAddress = "192.0.2.40";
            var shown = PanelScene.Create(nav, state);
            Assert.Equal("K 7 Q 2 M X", shown.Elements.Single(e => e.Id == "api-code").Text);
            Assert.Equal("POST http://192.0.2.40:8765/v1/register", shown.Elements.Single(e => e.Id == "api-register").Text);
            Assert.Equal("Waiting for a device…", shown.Elements.Single(e => e.Id == "api-status").Text);

            state.ApiRegistered = "Home Assistant"; state.ApiClients = 1;
            var registered = PanelScene.Create(nav, state);
            Assert.Equal("Registered Home Assistant", registered.Elements.Single(e => e.Id == "api-status").Text);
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
            string[] names = { "Home Assistant", "HA settings" };
            PanelProtocol.WriteApi((k, v) => fields[k] = v, null, "192.0.2.40", 8765, names[0], 2, names);
            Assert.False(fields.ContainsKey("api_code"));
            Assert.False(fields.ContainsKey("api_address"));
            Assert.False(fields.ContainsKey("api_names"));
            Assert.False(fields.ContainsKey("api_registered"));
            Assert.Equal("2", fields["api_clients"]);
            Assert.Equal("8765", fields["api_port"]);
            PanelProtocol.WriteApi((k, v) => fields[k] = v, "K7Q2MX", "192.0.2.40", 8765, names[0], 2, names);
            Assert.Equal("K7Q2MX", fields["api_code"]);
            Assert.Equal("192.0.2.40", fields["api_address"]);
            Assert.Equal("Home Assistant", fields["api_registered"]);
            Assert.Equal("Home Assistant\nHA settings", fields["api_names"]);
        }
    }
}

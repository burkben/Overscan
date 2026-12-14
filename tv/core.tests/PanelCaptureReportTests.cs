using System;
using System.Collections.Generic;
using System.Linq;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    // The capture report exists only when a diagnostic service sends one.
    // Without it the panel and its replies must be exactly as before.
    public class PanelCaptureReportTests
    {
        private static PanelViewState Ready(string capture = "")
        { return new PanelViewState { Reached = true, Enabled = true, ServiceState = "streaming", Capture = capture }; }

        private static PanelNavigation OpenDetails(PanelViewState state)
        {
            var nav = new PanelNavigation();
            for (int i = 0; nav.HomeFocus != PanelNavigation.Help && i < 10; i++) nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Accept, state);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Details, nav.Page);
            return nav;
        }

        private static List<PanelElement> Tabs(PanelNavigation nav, PanelViewState state)
        { return PanelScene.Create(nav, state).Elements.Where(e => e.Id.StartsWith("tab-", StringComparison.Ordinal)).ToList(); }

        private static Dictionary<string, string> Reply(string capture)
        {
            var fields = new Dictionary<string, string>();
            PanelProtocol.WriteStatus((key, value) =>
            {
                if (string.IsNullOrEmpty(value)) throw new ArgumentNullException(nameof(value)); // Tizen 5 contract
                fields.Add(key, value);
            }, true, true, "streaming", "Living room", "sent=25.0Hz", null, null, capture: capture);
            return fields;
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void NormalServiceReplyHasNoCaptureField(string capture)
        { Assert.False(Reply(capture).ContainsKey("capture")); }

        [Fact]
        public void DiagnosticReportSurvivesTheReplyUnchanged()
        {
            const string report = "TEST BUILD capture-measurement · marker decode on\nWindow 1 open: active 61.24s";
            var fields = Reply(report);
            Assert.Equal(report, fields["capture"]);
            Assert.Equal("sent=25.0Hz", fields["stats"]);
        }

        [Fact]
        public void WithoutAReportTheThreeTabsKeepTheirLabelsAndRange()
        {
            var state = Ready();
            var nav = OpenDetails(state);
            Assert.Equal(3, state.DetailTabs);
            for (int i = 0; i < 6; i++) nav.Handle(PanelKey.Right, state);
            Assert.Equal(2, nav.DetailFocus);
            var tabs = Tabs(nav, state);
            Assert.Equal(3, tabs.Count(e => e.Text == null));
            Assert.All(tabs.Where(e => e.Text == null), e => { Assert.True(e.X >= 72); Assert.True(e.X + e.Width <= 1208); });
            Assert.Equal(new[] { "Connection", "Timings", "Messages" }, tabs.Where(e => e.Text != null).Select(e => e.Text));
        }

        [Fact]
        public void PowerAndCaptureReportsHaveSeparateTabsWithoutDisplacingMessages()
        {
            var state = Ready("TEST BUILD measurement");
            state.PowerReport = "Service uptime: 20s\nArt Mode: on\nAPI: port 8765";
            var nav = OpenDetails(state);
            Assert.Equal(5, state.DetailTabs);
            for (int i = 0; i < 3; i++) nav.Handle(PanelKey.Right, state);
            var scene = PanelScene.Create(nav, state);
            Assert.Contains(scene.Elements, e => e.Id == "tab-3" && e.Text == "Power & API");
            Assert.Contains(scene.Elements, e => e.Id == "details-body" && e.Text.Contains("API: port"));
            nav.Handle(PanelKey.Right, state);
            Assert.Contains(PanelScene.Create(nav, state).Elements, e => e.Id == "details-body" && e.Text.Contains("measurement"));
        }

        [Fact]
        public void AReportAddsAFourthTabInsideTheCardWithoutOverlap()
        {
            var state = Ready("TEST BUILD capture-measurement\nWindow 1 open");
            var nav = OpenDetails(state);
            Assert.Equal(4, state.DetailTabs);
            for (int i = 0; i < 6; i++) nav.Handle(PanelKey.Right, state);
            Assert.Equal(3, nav.DetailFocus);
            var scene = PanelScene.Create(nav, state);
            PanelElement card = scene.Elements.Single(e => e.Id == "details-bg");
            var backgrounds = scene.Elements.Where(e => e.Id.StartsWith("tab-bg-", StringComparison.Ordinal)).ToList();
            var labels = scene.Elements.Where(e => e.Id.StartsWith("tab-", StringComparison.Ordinal) && e.Text != null).ToList();
            Assert.Equal(4, backgrounds.Count);
            Assert.Equal(new[] { "Connection", "Timings", "Messages", "Capture test" }, labels.Select(e => e.Text));
            Assert.True(backgrounds[0].X >= card.X);
            Assert.True(backgrounds[3].X + backgrounds[3].Width <= card.X + card.Width);
            for (int i = 0; i < 4; i++)
            {
                if (i > 0) Assert.True(backgrounds[i - 1].X + backgrounds[i - 1].Width < backgrounds[i].X);
                Assert.InRange(labels[i].X, backgrounds[i].X, backgrounds[i].X + backgrounds[i].Width);
                Assert.InRange(labels[i].X + labels[i].Width, labels[i].X + 90, backgrounds[i].X + backgrounds[i].Width);
            }
            Assert.Equal(state.Capture, scene.Elements.Single(e => e.Id == "details-body").Text);
            nav.Handle(PanelKey.Left, state);
            Assert.Equal(2, nav.DetailFocus);
        }

        [Fact]
        public void AFullSizeReportIsShownWithoutRewrappingOrTruncation()
        {
            // The diagnostic service bounds its report to 12 lines of 92 columns.
            string report = string.Join("\n", Enumerable.Range(0, 12).Select(i => new string((char)('a' + i), 92)));
            var state = Ready(report);
            var nav = OpenDetails(state);
            for (int i = 0; i < 3; i++) nav.Handle(PanelKey.Right, state);
            Assert.Equal(report, PanelScene.Create(nav, state).Elements.Single(e => e.Id == "details-body").Text);
        }

        [Fact]
        public void LosingTheReportFallsBackToTheLastNormalTab()
        {
            var state = Ready("TEST BUILD capture-measurement");
            var nav = OpenDetails(state);
            for (int i = 0; i < 3; i++) nav.Handle(PanelKey.Right, state);
            state.Capture = ""; // the diagnostic runtime was replaced or stopped
            var scene = PanelScene.Create(nav, state);
            Assert.Equal(6, scene.Elements.Count(e => e.Id.StartsWith("tab-", StringComparison.Ordinal)));
            Assert.Equal("No problems reported.", scene.Elements.Single(e => e.Id == "details-body").Text);
            nav.Handle(PanelKey.Right, state);
            Assert.Equal(2, nav.DetailFocus);
        }
    }
}

using System.Collections.Generic;
using System.Linq;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class PanelIntensityTests
    {
        private static PanelViewState Ready(int intensity)
        {
            var state = new PanelViewState { Reached = true, Enabled = true, ServiceState = "streaming" };
            state.Brightness.ReadStatus(BrightnessLevels.FromIntensity(intensity));
            return state;
        }
        private static PanelNavigation Open(PanelViewState state)
        {
            var nav = new PanelNavigation();
            for (int i = 0; nav.HomeFocus != PanelNavigation.Brightness && i < 12; i++) nav.Handle(PanelKey.Down, state);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.Equal(PanelPage.Brightness, nav.Page);
            return nav;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OpeningAndLeavingCustomIntensityNeverSelectsOrPreviewsAPreset(bool accept)
        {
            var state = Ready(37); var nav = Open(state);
            Assert.Equal(-1, nav.BrightnessFocus);
            Assert.Null(nav.BrightnessPreview);
            Assert.Equal(PanelActionKind.Preview, nav.Handle(accept ? PanelKey.Accept : PanelKey.Back, state).Kind);
            Assert.Equal(PanelPage.Home, nav.Page);
            Assert.Equal(BrightnessLevels.FromIntensity(37), state.Brightness.Selected);
            var request = new Dictionary<string, string>();
            state.Brightness.WriteRequest(request.Add);
            Assert.Empty(request);
        }

        [Fact]
        public void CustomPickerFollowsPollingWithoutSendingAnOverride()
        {
            var state = Ready(37); var nav = Open(state);
            state.Brightness.ReadStatus(BrightnessLevels.FromIntensity(73));
            Assert.Null(nav.BrightnessPreview);
            Assert.Contains(PanelScene.Create(nav, state).Elements, element =>
                element.Id == "brightness-detail" && element.Text.Contains("73 / 100"));
            Assert.Equal(PanelActionKind.Preview, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.Equal(BrightnessLevels.FromIntensity(73), state.Brightness.Selected);
            var request = new Dictionary<string, string>();
            state.Brightness.WriteRequest(request.Add);
            Assert.Empty(request);
        }

        [Theory]
        [InlineData(53, true, "bright")]
        [InlineData(53, false, "standard")]
        [InlineData(83, true, "brightest")]
        [InlineData(83, false, "brighter")]
        [InlineData(0, true, "dim")]
        public void FirstArrowPreviewsTheNextPresetInThatDirection(int intensity, bool brighter, string expected)
        {
            var state = Ready(intensity); var nav = Open(state);
            Assert.Equal(PanelActionKind.Preview, nav.Handle(brighter ? PanelKey.Right : PanelKey.Left, state).Kind);
            Assert.Equal(expected, nav.BrightnessPreview);
            Assert.Equal(expected, PanelNavigation.BrightnessChoices[nav.BrightnessFocus]);
            Assert.Equal(BrightnessLevels.FromIntensity(intensity), state.Brightness.Selected);
            nav.Handle(PanelKey.Back, state);
            Assert.Null(nav.BrightnessPreview);
            Assert.False(state.Brightness.Pending);
        }

        [Fact]
        public void DimmerArrowAtZeroKeepsTheCustomDarkSetting()
        {
            var state = Ready(0); var nav = Open(state);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Left, state).Kind);
            Assert.Equal(-1, nav.BrightnessFocus);
            Assert.Null(nav.BrightnessPreview);
            Assert.Equal(BrightnessLevels.FromIntensity(0), state.Brightness.Selected);
        }

        [Fact]
        public void ExplicitPresetSelectionAcknowledgesThenFollowsLaterPhoneIntensity()
        {
            var state = Ready(53); var nav = Open(state);
            nav.Handle(PanelKey.Right, state);
            PanelAction action = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelActionKind.Brightness, action.Kind);
            Assert.Equal(BrightnessLevels.Bright, action.Value);
            state.Brightness.Select(action.Value);
            var request = new Dictionary<string, string>();
            state.Brightness.WriteRequest(request.Add);
            Assert.Equal(BrightnessLevels.Bright, request["brightness"]);
            state.Brightness.ReadStatus(action.Value);
            state.Brightness.ReadStatus(BrightnessLevels.FromIntensity(68));
            request.Clear(); state.Brightness.WriteRequest(request.Add);
            Assert.Empty(request);
            Assert.Equal(BrightnessLevels.FromIntensity(68), state.Brightness.Selected);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(37)]
        [InlineData(99)]
        public void HomeAndPickerRenderCustomPositionWithoutMarkingDimCurrent(int intensity)
        {
            var state = Ready(intensity);
            var home = PanelScene.Create(new PanelNavigation(), state);
            Assert.Equal(BrightnessLevels.Label(BrightnessLevels.FromIntensity(intensity)),
                home.Elements.Single(element => element.Id == "brightness-value").Text);
            Assert.Contains(home.Elements, element => element.Id == "brightness-meter-custom"
                && element.Text == intensity + " / 100");
            var picker = PanelScene.Create(Open(state), state);
            Assert.Contains(picker.Elements, element => element.Id == "brightness-detail"
                && element.Text.Contains(intensity + " / 100"));
            Assert.DoesNotContain(picker.Elements, element => element.Id == "row-0-value-text");
            Assert.DoesNotContain(picker.Elements, element => element.Id.StartsWith("row-") && element.Id.EndsWith("-halo"));
        }
    }
}

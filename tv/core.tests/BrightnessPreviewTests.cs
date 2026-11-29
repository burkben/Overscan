using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TizenHueSync.Core;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    /// <summary>
    /// While the menu is open the lights hold the last scene. The brightness
    /// picker shows that held scene at the highlighted level, so the levels can
    /// be compared on the lights before one is saved.
    /// </summary>
    public class BrightnessPreviewTests
    {
        private static readonly Channel[] Lights = { new Channel(0, -0.5, 1, 0.5), new Channel(1, 0.5, 1, -0.5) };
        // A dark orange picture until the menu opens, then the menu itself,
        // which the capture keeps reading while the lights hold.
        private static readonly byte[] Picture = { 90, 45, 10 }, Menu = { 120, 60, 220 };
        private const double MenuOpens = .5;

        private sealed class Send { public double At; public string Message; }

        /// <summary>The menu opens at 0.5 and stays open; each event runs at its time.</summary>
        private static List<Send> Stream(string responseMode, string colourMode, string level,
            params (double at, Action<StreamControl> act)[] events)
        {
            var clock = new VirtualClock();
            var control = new StreamControl(true, colourMode, responseMode, level);
            using var frames = new FrameMailbox();
            for (int i = 0; i < 20; i++)
            {
                double at = i * .07;
                byte[] colour = at < MenuOpens ? Picture : Menu;
                byte[] rgb = Enumerable.Range(0, 4).SelectMany(_ => colour).ToArray();
                var palette = ColourComparisonTests.Palette((colour[0], colour[1], colour[2], 1));
                clock.At(at, () => frames.Publish(1, 1, rgb, at, false, Enumerable.Repeat(palette, 4).ToArray(), rgb));
            }
            clock.At(MenuOpens, () => control.Hold(clock.Now, 2));
            foreach (var e in events) clock.At(e.at, () => e.act(control));
            clock.Advance(0);
            var transport = new RecordingDtls(clock);
            transport.AfterSend = () => { if (clock.Now >= 1.4) control.SetEnabled(false); };
            var cfg = NativeOracle.Config();
            new SenderLoop(clock).Run(transport, frames, Lights, cfg.Area.Id, cfg.Output, control, CancellationToken.None);
            return transport.Sends.Select(s => new Send { At = (double)s["at"], Message = (string)s["message"] }).ToList();
        }

        // Every packet carries a sequence byte (offset 11) that the bridge ignores.
        private static string Colours(string message) { return message.Substring(0, 22) + message.Substring(24); }

        /// <summary>What a stream started at this level holds once the menu opens.</summary>
        private static string Held(string responseMode, string colourMode, string level)
        { return Colours(Stream(responseMode, colourMode, level).First(s => s.At >= MenuOpens).Message); }

        [Theory]
        [InlineData(ResponseModes.Current, ColourModes.Average)]
        [InlineData(ResponseModes.Direct, ColourModes.Average)]
        [InlineData(ResponseModes.OutputClocked, ColourModes.Average)]
        [InlineData(ResponseModes.Fast, ColourModes.Average)]
        [InlineData(ResponseModes.Current, ColourModes.Dominant)]
        [InlineData(ResponseModes.OutputClocked, ColourModes.Dominant)]
        public void TheHeldSceneShowsTheHighlightedLevelAndReturnsToTheSavedOne(string responseMode, string colourMode)
        {
            var main = Stream(responseMode, colourMode, BrightnessLevels.Standard,
                (.7, c => c.SetPreviewBrightness(BrightnessLevels.Brightest)),
                (.9, c => c.SetPreviewBrightness(BrightnessLevels.Dim)),
                (1.1, c => c.SetPreviewBrightness(null)),             // BACK
                (1.25, c => c.SetBrightness(BrightnessLevels.Bright))); // saved from the menu
            string last = main.Last(s => s.At < MenuOpens).Message;
            string brightest = Held(responseMode, colourMode, BrightnessLevels.Brightest);
            string dim = Held(responseMode, colourMode, BrightnessLevels.Dim);
            string bright = Held(responseMode, colourMode, BrightnessLevels.Bright);
            Assert.NotEqual(Colours(last), brightest);
            Assert.NotEqual(Colours(last), dim);
            var seen = new HashSet<int>();
            foreach (Send s in main.Where(s => s.At >= MenuOpens))
            {
                int phase = s.At < .7 ? 0 : s.At < .9 ? 1 : s.At < 1.1 ? 2 : s.At < 1.25 ? 3 : 4;
                seen.Add(phase);
                // Until the level changes, the hold repeats the last packet itself.
                if (phase == 0) Assert.Equal(last, s.Message);
                else Assert.Equal(phase == 1 ? brightest : phase == 2 ? dim : phase == 3 ? Colours(last) : bright, Colours(s.Message));
            }
            Assert.Equal(new[] { 0, 1, 2, 3, 4 }, seen.OrderBy(p => p));
        }

        [Theory]
        [InlineData(ResponseModes.Current)]
        [InlineData(ResponseModes.OutputClocked)]
        public void APreviewNeverReachesThePictureWhileTheLightsFollowIt(string responseMode)
        {
            var without = Stream(responseMode, ColourModes.Average, BrightnessLevels.Standard);
            var with = Stream(responseMode, ColourModes.Average, BrightnessLevels.Standard,
                (.1, c => c.SetPreviewBrightness(BrightnessLevels.Brightest)));
            Assert.Equal(without.Where(s => s.At < MenuOpens).Select(s => s.Message),
                with.Where(s => s.At < MenuOpens).Select(s => s.Message));
        }

        [Theory]
        [InlineData(ResponseModes.Current, ColourModes.Average)]
        [InlineData(ResponseModes.Direct, ColourModes.Average)]
        [InlineData(ResponseModes.OutputClocked, ColourModes.Average)]
        [InlineData(ResponseModes.Fast, ColourModes.Average)]
        [InlineData(ResponseModes.Current, ColourModes.Dominant)]
        [InlineData(ResponseModes.OutputClocked, ColourModes.Dominant)]
        public void CustomHeldPreviewAndSaveUseTheSameIntensityAsNormalPlayback(string responseMode, string colourMode)
        {
            var sent = Stream(responseMode, colourMode, "custom:33",
                (.7, control => control.SetPreviewBrightness("custom:73")),
                (.9, control => control.SetPreviewBrightness("custom:0")),
                (1.1, control => control.SetPreviewBrightness(null)),
                (1.25, control => control.SetBrightness("custom:91")));
            string original = Held(responseMode, colourMode, "custom:33");
            string preview = Held(responseMode, colourMode, "custom:73");
            string dark = Held(responseMode, colourMode, "custom:0");
            string saved = Held(responseMode, colourMode, "custom:91");
            Assert.NotEqual(original, preview); Assert.NotEqual(preview, saved);
            foreach (Send message in sent.Where(item => item.At >= .7))
                Assert.Equal(message.At < .9 ? preview : message.At < 1.1 ? dark : message.At < 1.25 ? original : saved,
                    Colours(message.Message));
        }

        [Fact]
        public void ABlackHeldSceneStaysBlackAtEveryLevel()
        {
            var clock = new VirtualClock();
            var control = new StreamControl(true);
            using var frames = new FrameMailbox();
            clock.At(.1, () => control.Hold(clock.Now, 2));
            clock.At(.3, () => control.SetPreviewBrightness(BrightnessLevels.Brightest));
            var transport = new RecordingDtls(clock);
            transport.AfterSend = () => { if (clock.Now >= .6) control.SetEnabled(false); };
            var cfg = NativeOracle.Config();
            new SenderLoop(clock).Run(transport, frames, Lights, cfg.Area.Id, cfg.Output, control, CancellationToken.None);
            Assert.Contains(transport.Sends, s => (double)s["at"] > .3);
            // After the 52-byte header each channel is an id and three zero colour words.
            Assert.All(transport.Sends, s => Assert.Equal("00000000000000" + "01000000000000", ((string)s["message"]).Substring(104)));
        }

        [Fact]
        public void APreviewIsNeverSavedAndAnUnknownLevelIsRefused()
        {
            int saves = 0;
            using var frames = new FrameMailbox();
            var service = new NativeSyncService(NativeOracle.Config(), frames, _ => saves++);
            service.PreviewBrightness(BrightnessLevels.Brightest);
            Assert.Equal(BrightnessLevels.Brightest, service.Control.PreviewBrightness);
            Assert.Equal(BrightnessLevels.Standard, service.Control.Brightness);
            Assert.True(frames.Changed.WaitOne(0)); // the sender wakes to show it
            Assert.Throws<ConfigurationException>(() => service.PreviewBrightness("max"));
            Assert.Equal(BrightnessLevels.Brightest, service.Control.PreviewBrightness);
            service.PreviewBrightness(null);
            Assert.Null(service.Control.PreviewBrightness);
            Assert.Equal(0, saves);
        }

        private static PanelViewState Ready()
        {
            var state = new PanelViewState { Reached = true, Enabled = true, ServiceState = "streaming" };
            const string area = "00000000-0000-0000-0000-000000000001";
            state.Areas.ReadStatus(area, "Living room", "[{\"id\":\"" + area + "\",\"name\":\"Living room\"}]");
            return state;
        }
        private static void Focus(PanelNavigation nav, PanelViewState state, int item)
        {
            for (int i = 0; i < 10; i++) nav.Handle(PanelKey.Up, state); // from the top of Home
            for (int i = 0; nav.HomeFocus != item && i < 10; i++) nav.Handle(PanelKey.Down, state);
            Assert.Equal(item, nav.HomeFocus);
        }

        [Fact]
        public void OnlyTheOpenPickerAsksForAPreviewAndLeavingItEndsThePreview()
        {
            var state = Ready();
            var nav = new PanelNavigation();
            Assert.Null(nav.BrightnessPreview);
            Focus(nav, state, PanelNavigation.Brightness);
            Assert.Null(nav.BrightnessPreview);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.Equal(BrightnessLevels.Standard, nav.BrightnessPreview); // the saved level: nothing changes yet
            Assert.Equal(PanelActionKind.Preview, nav.Handle(PanelKey.Right, state).Kind);
            Assert.Equal(BrightnessLevels.Bright, nav.BrightnessPreview);
            state.Brightness.WriteRequest((_, __) => throw new Exception("Browsing saved a level."));
            Assert.Equal(PanelActionKind.Preview, nav.Handle(PanelKey.Back, state).Kind); // send at once
            Assert.Equal(PanelPage.Home, nav.Page);
            Assert.Null(nav.BrightnessPreview);

            nav.Handle(PanelKey.Accept, state);
            nav.Handle(PanelKey.Right, state); nav.Handle(PanelKey.Right, state);
            PanelAction save = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelActionKind.Brightness, save.Kind);
            Assert.Equal(BrightnessLevels.Brighter, save.Value);
            Assert.Null(nav.BrightnessPreview); // the saved level takes over

            // Leaving any other page is not a preview.
            Focus(nav, state, PanelNavigation.Colour);
            nav.Handle(PanelKey.Accept, state);
            Assert.Null(nav.BrightnessPreview);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Back, state).Kind);
        }

        [Fact]
        public void ThePickerSaysWhetherTheLightsShowTheHighlightedLevel()
        {
            var state = Ready();
            var nav = new PanelNavigation();
            Focus(nav, state, PanelNavigation.Brightness);
            nav.Handle(PanelKey.Accept, state);
            string Note() => PanelScene.Create(nav, state).Elements.Single(e => e.Id == "footer-note").Text;
            Assert.Equal("Your lights show the highlighted level · OK saves it", Note());
            state.Enabled = false; state.ServiceState = "off";
            Assert.Equal("Start sync to see each level on your lights", Note());
        }
    }
}

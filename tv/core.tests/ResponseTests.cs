using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class ResponseTests
    {
        private static readonly Channel[] Channels = { new Channel(0, 0, 1, 0) };
        private static byte[] Solid(byte value) { return Enumerable.Repeat(value, 12).ToArray(); }
        private static double[][] Grey(double value) { return new[] { new[] { value, value, value } }; }
        private static int Red(RecordingDtls transport, int index)
        { return Convert.ToInt32(((string)transport.Sends[index]["message"]).Substring(106, 4), 16); }

        [Theory]
        [InlineData(ResponseModes.Current)]
        [InlineData(ResponseModes.Direct)]
        [InlineData(ResponseModes.OutputClocked)]
        [InlineData(ResponseModes.Fast)]
        public void SenderUsesTheSelectedResponseAndClock(string mode)
        {
            using var frames = new FrameMailbox();
            var clock = new VirtualClock();
            var control = new StreamControl(true, responseMode: mode);
            frames.Publish(1, 1, Solid(0), 0, false, rawRgb: Solid(0));
            // Model one capture's smoothed and raw results. No further capture
            // arrives: clocked rendering must nevertheless keep progressing.
            clock.At(.07, () => frames.Publish(1, 1, Solid(90), .07, false, rawRgb: Solid(255)));
            var transport = new RecordingDtls(clock);
            transport.AfterSend = () => { if (clock.Now >= .28) control.SetEnabled(false); };
            var cfg = NativeOracle.Config();
            new SenderLoop(clock).Run(transport, frames, Channels, cfg.Area.Id, cfg.Output, control, CancellationToken.None);
            if (ResponseModes.IsClocked(mode))
            {
                Assert.Equal(0, Red(transport, 1)); // .04, before the new target
                Assert.InRange(Red(transport, 2), 1, 65534); // .08, first response
                Assert.True(Red(transport, 3) > Red(transport, 2)); // .12 without a new capture
                Assert.True(Red(transport, 4) > Red(transport, 3));
                for (int i = 1; i < transport.Sends.Count; i++)
                    Assert.Equal(.04, (double)transport.Sends[i]["at"] - (double)transport.Sends[i - 1]["at"], 8);
            }
            else
            {
                Assert.Equal(.07, (double)transport.Sends[1]["at"], 8);
                Assert.Equal(mode == ResponseModes.Direct ? 65535 : 90 * 257, Red(transport, 1));
                Assert.Equal(Red(transport, 1), Red(transport, 2));
            }
        }

        [Fact]
        public void ChangingResponseDuringAStreamUsesTheSameFramesRawTarget()
        {
            using var frames = new FrameMailbox();
            var clock = new VirtualClock();
            var control = new StreamControl(true, responseMode: ResponseModes.Current);
            frames.Publish(1, 1, Solid(90), 0, false, rawRgb: Solid(255));
            clock.At(.05, () => { control.SetResponseMode(ResponseModes.Direct); frames.Wake(); });
            clock.At(.10, () => { control.SetResponseMode(ResponseModes.Current); frames.Wake(); });
            var transport = new RecordingDtls(clock);
            transport.AfterSend = () => { if (transport.Sends.Count == 3) control.SetEnabled(false); };
            var cfg = NativeOracle.Config();
            new SenderLoop(clock).Run(transport, frames, Channels, cfg.Area.Id, cfg.Output, control, CancellationToken.None);
            Assert.Equal(90 * 257, Red(transport, 0));
            Assert.Equal(65535, Red(transport, 1));
            Assert.Equal(90 * 257, Red(transport, 2));
        }

        [Fact]
        public void DirectDominantSelectionDoesNotRetainTemporalSmoothing()
        {
            using var frames = new FrameMailbox();
            var map = new DominantColourMap(new ZoneMap(Channels, 1, 1));
            var black = ColourComparisonTests.Palette((0, 0, 0, 1));
            var white = ColourComparisonTests.Palette((255, 255, 255, 1));
            frames.Publish(1, 1, Solid(0), 0, false, Enumerable.Repeat(black, 4).ToArray());
            map.Apply(frames.Latest, smooth: false);
            frames.Publish(1, 1, Solid(90), .07, false, Enumerable.Repeat(white, 4).ToArray());
            Assert.All(map.Apply(frames.Latest, smooth: false)[0], c => Assert.Equal(1, c, 8));
        }

        [Fact]
        public void ClockedResponseRetargetsWithoutOvershootAndIdleGainCannotPolluteItsState()
        {
            var response = new OutputColourResponse();
            response.Apply(Grey(0), true, 0, 1);
            double rising = response.Apply(Grey(1), true, .04, 1)[0][0];
            double falling = response.Apply(Grey(0), true, .08, 1)[0][0];
            Assert.InRange(falling, 0, rising);
            Assert.Equal(0, response.Apply(Grey(0), false, .12, 0)[0][0]);
            Assert.True(response.Apply(Grey(0), false, .16, 1)[0][0] > 0);
            response.Reset();
            Assert.Equal(.3, response.Apply(Grey(.3), true, .2, 1)[0][0], 10);
        }

        [Theory]
        [InlineData(ResponseModes.OutputClocked)]
        [InlineData(ResponseModes.Fast)]
        public void ClockedResponseHonoursHoldCancellationAndIdleRelease(string mode)
        {
            using var frames = new FrameMailbox();
            var clock = new VirtualClock();
            var control = new StreamControl(true, responseMode: mode);
            frames.Publish(1, 1, Solid(0), 0, false, rawRgb: Solid(0));
            clock.At(.05, () => frames.Publish(1, 1, Solid(255), .05, false, rawRgb: Solid(255)));
            clock.At(.10, () => control.Hold(clock.Now, .10));
            var cfg = NativeOracle.Config();
            cfg.Output.IdleAfterSeconds = .3; cfg.Output.IdleFadeMs = 80; cfg.Output.ReleaseAfterIdleSeconds = .5;
            var transport = new RecordingDtls(clock);
            new SenderLoop(clock).Run(transport, frames, Channels, cfg.Area.Id, cfg.Output, control, CancellationToken.None);
            Assert.Equal(Red(transport, 2), Red(transport, 3));
            Assert.Equal(Red(transport, 2), Red(transport, 4));
            Assert.Equal(0, Red(transport, transport.Sends.Count - 1));
            Assert.InRange(clock.Now, .55, .60);

            using var stop = new CancellationTokenSource();
            clock.At(clock.Now + .02, stop.Cancel);
            var cancelled = new RecordingDtls(clock);
            Assert.Throws<OperationCanceledException>(() => new SenderLoop(clock).Run(cancelled, frames, Channels,
                cfg.Area.Id, new OutputSettings(), control, stop.Token));
            Assert.Single(cancelled.Sends);
        }

        [Fact]
        public void RawFramesAreCopiedAndRepairedWithTheSameZoneNeighbour()
        {
            using var frames = new FrameMailbox();
            var raw = Solid(30); raw[0] = 60;
            var filtered = Solid(90); filtered[3] = 0; filtered[4] = 135; filtered[5] = 0;
            frames.Publish(1, 1, filtered, 0, rawRgb: raw);
            raw[0] = 200;
            Assert.Equal(60, frames.Latest.RawZones[0][0]);
            Assert.Equal(60, frames.Latest.RawZones[1][0]);
        }

        [Fact]
        public void ResponseChoiceSurvivesOldPollsCloseAndRestart()
        {
            var state = new PanelViewState { Reached = true, ServiceState = "streaming" };
            state.Response.ReadStatus(ResponseModes.Current); // a TV that saved Current
            var nav = new PanelNavigation();
            for (int i = 0; nav.HomeFocus != PanelNavigation.Help && i < 10; i++) nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Accept, state);
            nav.Handle(PanelKey.Down, state); nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Response, nav.Page);
            nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Back, state);
            Assert.Equal(ResponseModes.Current, state.Response.Selected);
            nav.Handle(PanelKey.Accept, state);
            nav.Handle(PanelKey.Down, state); nav.Handle(PanelKey.Down, state);
            var action = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelActionKind.Response, action.Kind);
            state.Response.Select(action.Value);
            state.Response.ReadStatus(ResponseModes.Current);
            var request = new Dictionary<string, string>();
            PanelCloseRequest.WriteClose(request.Add, 1, state.Areas, state.Colours, state.Response);
            Assert.Equal(ResponseModes.OutputClocked, request["response_mode"]);
            Assert.False(PanelCloseRequest.StartWasAccepted(PanelProtocol.Version, "true", "streaming", "",
                "area", "area", "average", "average", action.Value, ResponseModes.Current));
            string saved = null;
            using var frames = new FrameMailbox();
            var service = new NativeSyncService(NativeOracle.Config(), frames, c => saved = c.Serialize());
            service.SetResponseMode(action.Value);
            Assert.Equal(action.Value, SyncConfiguration.Parse(saved).Tv.ResponseMode);
            Assert.Throws<ConfigurationException>(() => service.SetResponseMode("invalid"));
        }

        [Fact]
        public void AcknowledgedResponseFollowsPhoneChangesWithoutResendingOnClose()
        {
            var choice = new PanelResponseChoice();
            choice.Select(ResponseModes.Current);
            choice.ReadStatus(ResponseModes.Current);
            choice.ReadStatus(ResponseModes.OutputClocked);
            var request = new Dictionary<string, string>();
            choice.WriteRequest(request.Add);
            Assert.Empty(request);
            Assert.Equal(ResponseModes.OutputClocked, choice.Selected);
            Assert.True(PanelCloseRequest.StartWasAccepted(PanelProtocol.Version, "true", "connecting", "",
                null, "phone-area", null, ColourModes.Dominant, null, ResponseModes.OutputClocked,
                null, BrightnessLevels.Dim));
        }

        [Fact]
        public void OutputClockedIsTheDefaultButASavedChoiceIsKept()
        {
            var json = JObject.Parse(NativeOracle.Config().Serialize());
            ((JObject)json["tv"]).Remove("response_mode");
            var unsaved = SyncConfiguration.Parse(json.ToString());
            Assert.Equal(ResponseModes.OutputClocked, unsaved.Tv.ResponseMode);
            using (var frames = new FrameMailbox())
                Assert.Equal(ResponseModes.OutputClocked, new NativeSyncService(unsaved, frames, _ => { }).Control.ResponseMode);
            Assert.Equal(ResponseModes.OutputClocked, new PanelViewState().Response.Selected);
            json["tv"]["response_mode"] = ResponseModes.Current;
            var saved = SyncConfiguration.Parse(json.ToString());
            Assert.Equal(ResponseModes.Current, saved.Tv.ResponseMode);
            using (var frames = new FrameMailbox())
                Assert.Equal(ResponseModes.Current, new NativeSyncService(saved, frames, _ => { }).Control.ResponseMode);
        }

        [Fact]
        public void FastProfileSettlesSmallChangesSoonerWithoutOvershoot()
        {
            var baseline = new OutputColourResponse();
            var fast = new OutputColourResponse(true);
            baseline.Apply(Grey(.3), true, 0, 1);
            fast.Apply(Grey(.3), true, 0, 1);
            double normal = 0, quick = 0, previous = .3;
            for (int i = 1; i <= 5; i++)
            {
                normal = baseline.Apply(Grey(.4), i == 1, i * .04, 1)[0][0];
                quick = fast.Apply(Grey(.4), i == 1, i * .04, 1)[0][0];
                Assert.InRange(quick, previous, .4);
                previous = quick;
            }
            Assert.True(quick >= .39); // 90% of the visible step within 200 ms.
            Assert.True(normal < .39);
            Assert.True(quick > normal);
        }

        [Fact]
        public void FastProfilePreservesSceneCutResponseAndSavedSetting()
        {
            var baseline = new OutputColourResponse();
            var fast = new OutputColourResponse(true);
            baseline.Apply(Grey(0), true, 0, 1);
            fast.Apply(Grey(0), true, 0, 1);
            for (int i = 1; i <= 4; i++)
                Assert.Equal(baseline.Apply(Grey(1), i == 1, i * .04, 1)[0][0],
                    fast.Apply(Grey(1), i == 1, i * .04, 1)[0][0], 12);
            using var frames = new FrameMailbox();
            string saved = null;
            var service = new NativeSyncService(NativeOracle.Config(), frames, c => saved = c.Serialize());
            service.SetResponseMode(ResponseModes.Fast);
            Assert.Equal(ResponseModes.Fast, SyncConfiguration.Parse(saved).Tv.ResponseMode);
        }
    }
}

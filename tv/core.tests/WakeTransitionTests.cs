using System;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public partial class StandbyTests
    {
        private static int Component(JObject packet, int channel = 0, int component = 0)
        {
            int offset = HueStreamEncoder.HeaderSize + channel * HueStreamEncoder.ChannelRecordSize + 1 + component * 2;
            return Convert.ToInt32(((string)packet["message"]).Substring(2 * offset, 4), 16);
        }

        [Theory]
        [InlineData(ArtMode.Tv)]
        [InlineData(ArtMode.External)]
        [InlineData(ArtMode.KeepSyncing)]
        public void ReturningFromArtOrPowerBlendsFromTheNewSnapshotAndManualLaunchIsImmediate(string policy)
        {
            using var rig = new Rig(6);
            var sync = rig.Sync;
            sync.SetResumeOnWake(true);
            sync.SetArtModePolicy(policy);
            if (policy == ArtMode.External) sync.ObserveArtMode(policy, false);
            // Begin with a normal, explicit Start.
            sync.SetEnabled(false);
            Assert.Null(sync.StartIfAwake());
            rig.OnFirstSend = () =>
            {
                if (policy == ArtMode.KeepSyncing) sync.ScreenChanged(false);
                else sync.ObserveArtMode(policy, true);
            };
            rig.Clock.At(2, () =>
            {
                if (policy == ArtMode.KeepSyncing) sync.ScreenChanged(true);
                else sync.ObserveArtMode(policy, false);
            });
            rig.Run();
            Assert.Equal(2, rig.Sessions.Count);
            int target = Component(rig.Sessions[0].Sends.Single());
            Assert.True(target > 0);
            var packets = rig.Sessions[1].Sends;
            int[] levels = packets.Select(p => Component(p)).ToArray();
            Assert.Equal(0, levels[0]);
            Assert.Equal(target, levels.Last());
            Assert.True(levels.SequenceEqual(levels.OrderBy(n => n)));
            Assert.True(levels.Distinct().Count() >= 37);
            double start = (double)packets[0]["at"];
            int firstFull = Array.IndexOf(levels, target);
            Assert.InRange((double)packets[firstFull]["at"] - start, 1.49, 1.55);
            Assert.Equal(1, rig.Bridge.Count("renderers"));
            Assert.Equal(2, rig.Bridge.Count("snapshot"));
            Assert.Equal(2, rig.Bridge.Count("restore"));
        }

        [Fact]
        public void BootIntoArtworkHasNoCaptureOrHueUntilTheBackgroundCheckThenFadesOutOfArt()
        {
            using var rig = new Rig(6);
            rig.Sync.SetArtModePolicy(ArtMode.Tv);
            rig.Sync.SetResumeOnWake(true);
            rig.Sync.ServiceStarted();
            Assert.True(rig.Sync.Standby);
            rig.Clock.At(1.5, () => rig.Sync.ObserveArtMode(ArtMode.Tv, true));
            rig.Clock.At(2.2, () => rig.Sync.ObserveArtMode(ArtMode.Tv, null));
            rig.Clock.At(3, () =>
            {
                Assert.True(rig.Sync.ArtPaused);
                Assert.Equal(0, rig.Bridge.Count("verify"));
                rig.Sync.ObserveArtMode(ArtMode.Tv, false);
            });
            rig.Run();
            var packets = rig.Sessions.Single().Sends;
            Assert.Equal(0, Component(packets.First()));
            Assert.True(Component(packets.Last()) > 0);
        }

        [Fact]
        public void AutomaticBootFadesButStoppingDuringFadeRestoresAndDoesNotRestart()
        {
            using var rig = new Rig(5);
            rig.Sync.SetResumeOnWake(true);
            rig.Sync.ServiceStarted();
            rig.OnFirstSend = () => rig.Sync.SetEnabled(false);
            rig.Clock.At(2, () => rig.Sync.ScreenChanged(false));
            rig.Clock.At(3, () => rig.Sync.ScreenChanged(true));
            rig.Run();
            Assert.Equal(0, Component(rig.Sessions.Single().Sends.Single()));
            Assert.False(rig.Sync.Control.Enabled);
            Assert.Equal(1, rig.Bridge.Count("restore"));
        }

        [Theory]
        [InlineData(ResponseModes.Current)]
        [InlineData(ResponseModes.Direct)]
        [InlineData(ResponseModes.OutputClocked)]
        [InlineData(ResponseModes.Fast)]
        public void BlendsLitAndOffChannelsAtOutputRateAndFreezesThroughMenuHolds(string mode)
        {
            using var frames = new FrameMailbox();
            var clock = new VirtualClock();
            var transport = new RecordingDtls(clock);
            var cfg = NativeOracle.Config();
            cfg.Output.IdleAfterSeconds = 10;
            var control = new StreamControl(true, responseMode: mode);
            var source = new[] { new[] { .8, .5, .3 }, new double[3] };
            var channels = new[] { new Channel(7, -1, 1, 0), new Channel(4, 1, 1, 0) };
            frames.Publish(1, 1, Enumerable.Repeat((byte)128, 12).ToArray(), 0, false);
            clock.At(.52, () => control.Hold(clock.Now, 1));
            clock.At(3.4, () => control.SetEnabled(false));
            new SenderLoop(clock).Run(transport, frames, channels, cfg.Area.Id, cfg.Output, control,
                CancellationToken.None, wakeColours: source);
            var packets = transport.Sends;
            Assert.Equal(52428, Component(packets[0]));
            Assert.Equal(32768, Component(packets[0], 0, 1));
            Assert.Equal(0, Component(packets[0], 1));
            Assert.Equal(128 * 257, Component(packets.Last()));
            Assert.Equal(128 * 257, Component(packets.Last(), 1));
            Assert.Single(packets.Where(p => (double)p["at"] >= .6 && (double)p["at"] < 1.5)
                .Select(p => Component(p, 1)).Distinct());
            Assert.InRange(Component(packets.First(p => (double)p["at"] > 1.6), 1), 2000, 17000);
            Assert.True(packets.Select(p => Component(p, 1)).Distinct().Count() >= 37);
        }

        [Fact]
        public void ChannelIdsAndStripSegmentsUseTheRightLampWithoutSavingAChangedSnapshot()
        {
            var channels = new[] { "light-0001-0000-0000-0000-000000000001", "off", "white", "colour",
                "light-0001-0000-0000-0000-000000000001", "unknown" }
                .Select((id, i) => new Channel(10 - i, 0, 1, 0, light: id)).ToArray();
            var states = NativeOracle.Data["states"].Cast<JObject>().Select(s => (JObject)s.DeepClone()).ToArray();
            var original = new JArray(states).DeepClone();
            var bridge = new Bridge();
            var initial = WakeTransition.StartingColours(channels, new[] { "white", "colour", "off" },
                states, bridge, CancellationToken.None);
            Assert.Equal(initial[3], initial[0]);
            Assert.Equal(initial[3], initial[4]);
            Assert.Equal(.67, initial[3].Max(), 5);
            Assert.Equal(.54, initial[2].Max(), 5);
            Assert.True(initial[2][0] > initial[2][2]);
            Assert.Equal(new double[3], initial[1]);
            Assert.Equal(new double[3], initial[5]);
            Assert.Equal(1, bridge.Count("renderers"));
            Assert.True(JToken.DeepEquals(original, new JArray(states)));
        }

        [Fact]
        public void OneLampOrAllOffNeedsNoExtraRequestsAndUnknownBrightnessStaysDark()
        {
            var channel = new Channel(4, 0, 1, 0, light: "entertainment");
            var channels = new[] { channel };
            var lamp = new JObject { ["id"] = "lamp", ["on"] = true, ["brightness"] = 33 };
            var bridge = new Bridge();
            var lit = WakeTransition.StartingColours(channels, new[] { "lamp" }, new[] { lamp }, bridge, CancellationToken.None);
            Assert.Equal(new[] { .33, .33, .33 }, lit.Single());
            foreach (var value in new JToken[] { null, new JValue("unknown"), new JValue(-1), new JValue(200) })
            {
                lamp["brightness"] = value;
                var dark = WakeTransition.StartingColours(channels, new[] { "lamp", "other" }, new[] { lamp }, bridge, CancellationToken.None);
                Assert.Equal(new double[3], dark.Single());
            }
            Assert.Empty(bridge.Trace);
        }

        [Fact]
        public void TransitionTracksNewPicturesWithoutModifyingTheLiveOrStartingColors()
        {
            var start = new[] { new double[3] };
            var red = new[] { new[] { 1d, 0d, 0d } };
            var blue = new[] { new[] { 0d, 0d, 1d } };
            var blend = new WakeTransition(start);
            Assert.Equal(0, blend.Blend(red, 1)[0][0]);
            Assert.Equal(.15625, blend.Blend(red, 1.375)[0][0]);
            Assert.Equal(new[] { 0d, 0d, .5 }, blend.Blend(blue, 1.75).Single());
            Assert.Same(red, blend.Blend(red, 2.5));
            Assert.True(blend.Complete);
            Assert.Equal(0, start[0][0]);
            Assert.Equal(1, blue[0][2]);
        }
    }
}

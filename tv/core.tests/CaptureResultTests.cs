using System;
using System.Linq;
using System.Threading;
using HueSyncProbe;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class CaptureResultTests
    {
        private static byte[] Solid(byte value) { return Enumerable.Repeat(value, 12).ToArray(); }
        private static long Tick(double seconds) { return (long)Math.Round(seconds * 1000000); }

        [Theory]
        [InlineData(0, 0, 0, 3)]
        [InlineData(0, 320, 360, 0)]
        [InlineData(0, 640, 180, 0)]
        [InlineData(0, 640, 360, 3)]
        [InlineData(25, 640, 360, 0)]
        [InlineData(-1, 640, 360, 0)]
        public void RejectedResultNeverCopiesOrRepublishesTheLastGoodFrame(int ret, int w, int h, int format)
        {
            using var frames = new FrameMailbox();
            var gate = new CaptureResultGate(1000000);
            int processed = 0;
            Assert.True(gate.Process(0, 640, 360, 0, 640, 360, 0, Tick(.06), () =>
            {
                processed++;
                return frames.Publish(1, 1, Solid(100), 0, false, captureReturnedAt: .06, publishedAt: .07);
            }));
            EdgeFrame good = frames.Latest;
            Assert.False(gate.Process(ret, w, h, format, 640, 360, Tick(.08), Tick(.14), () =>
            {
                processed++;
                return frames.Publish(1, 1, Solid(100), .08, false);
            }));
            Assert.Same(good, frames.Latest);
            Assert.Equal(1, processed);
            Assert.Equal(0, good.CapturedAt);
            Assert.Equal(.06, good.CaptureReturnedAt);
            Assert.Equal(.07, good.PublishedAt);
            Assert.Equal(2, gate.Attempts);
            Assert.Equal(1, gate.Accepted);
            Assert.Equal(1, gate.Published);
            Assert.Equal(ret == 0 ? 1 : 0, gate.InvalidMetadata);
            Assert.Equal(ret != 0 ? 1 : 0, gate.NativeErrors);
            Assert.Equal(60, gate.Milliseconds(gate.LongestInvalidTicks), 8);

            // Recovery can legitimately be black; pixel equality isn't validity.
            Assert.True(gate.Process(0, 640, 360, 0, 640, 360, Tick(.15), Tick(.21), () =>
                frames.Publish(1, 1, Solid(0), .15, captureReturnedAt: .21, publishedAt: .22)));
            Assert.Equal(2, frames.Latest.Sequence);
            Assert.All(frames.Latest.CopyZones(), zone => Assert.All(zone, channel => Assert.Equal(0, channel)));
            Assert.Equal(130, gate.Milliseconds(gate.LongestInvalidTicks), 8);
            Assert.Contains("invalid_run=0.0ms", gate.Describe(Tick(.22), 0));
        }

        [Theory]
        [InlineData(ResponseModes.Current)]
        [InlineData(ResponseModes.Direct)]
        [InlineData(ResponseModes.OutputClocked)]
        public void ContinuedInvalidResultsAllowIdleFadeAndRelease(string mode)
        {
            using var frames = new FrameMailbox();
            var gate = new CaptureResultGate(1000000);
            var clock = new VirtualClock();
            var control = new StreamControl(true, responseMode: mode);
            gate.Process(0, 640, 360, 0, 640, 360, 0, 0,
                () => frames.Publish(1, 1, Solid(255), 0, false, rawRgb: Solid(255)));
            int invalidCopies = 0;
            for (int i = 1; i <= 11; i++)
            {
                double at = i * .05;
                clock.At(at, () => gate.Process(0, 0, 0, 3, 640, 360, Tick(at - .02), Tick(at), () =>
                {
                    invalidCopies++;
                    return frames.Publish(1, 1, Solid(255), clock.Now, false, rawRgb: Solid(255));
                }));
            }
            var config = NativeOracle.Config();
            config.Output.IdleAfterSeconds = .2;
            config.Output.IdleFadeMs = 80;
            config.Output.ReleaseAfterIdleSeconds = .5;
            using var stop = new CancellationTokenSource();
            clock.At(.9, stop.Cancel); // Bounds a regression that republishes forever.
            var transport = new RecordingDtls(clock);
            var stats = new SenderLoop(clock).Run(transport, frames, new[] { new Channel(0, 0, 1, 0) },
                config.Area.Id, config.Output, control, stop.Token);
            Assert.Equal(0, invalidCopies);
            Assert.Equal(1, gate.Published);
            Assert.True(gate.InvalidMetadata > 0);
            Assert.Equal(1, stats.Fresh);
            Assert.InRange(clock.Now, .5, .7);
            string packet = (string)transport.Sends.Last()["message"];
            Assert.Equal(0, Convert.ToInt32(packet.Substring(106, 4), 16));
            Assert.Equal(0, frames.Latest.CapturedAt);
        }

        [Fact]
        public void RepeatedNativeFailuresSlowDownUntilOneValidFrame()
        {
            var gate = new CaptureResultGate(1000000);
            Assert.Equal(Config.FrameBudgetMs, gate.DelayMs(false, 0));
            Assert.Equal(0, gate.DelayMs(false, 81));
            for (int i = 1; i <= 12; i++)
            {
                Assert.False(gate.Process(-3, 0, 0, 0, 640, 360, 0, 1, () => true));
                Assert.Equal(i < 6 ? Config.FrameBudgetMs : 250, gate.DelayMs(false, 90));
            }
            Assert.True(gate.Process(0, 640, 360, 0, 640, 360, 1, 2, () => true));
            Assert.Equal(Config.FrameBudgetMs - 10, gate.DelayMs(false, 10));
        }

        [Fact]
        public void AllInvalidInputRemainsEmptyAndReportsPreciseTime()
        {
            using var frames = new FrameMailbox();
            var gate = new CaptureResultGate(1000000);
            for (int i = 0; i < 20; i++)
                Assert.False(gate.Process(0, 0, 0, 3, 640, 360, i * 1000, i * 1000 + 250,
                    () => throw new Exception("Invalid input must never reach frame processing.")));
            string report = gate.Describe(20000, 0);
            Assert.Null(frames.Latest);
            Assert.Equal(0, gate.Published);
            Assert.Equal(5, gate.Milliseconds(gate.CaptureTicks), 8);
            Assert.Contains("capture_mean=0.250ms", report);
            Assert.Contains("invalid_metadata=20", report);
            Assert.Contains("longest_invalid=20.0ms", report);
            Assert.Contains("source_freshness=unmeasured", report);
        }

        [Fact]
        public void UnusableColoursAreNotCountedAsPublishedAndTimingIsValidated()
        {
            using var frames = new FrameMailbox();
            var gate = new CaptureResultGate(1000000);
            byte[] unwritten = Enumerable.Range(0, 4).SelectMany(_ => new byte[] { 0, 135, 0 }).ToArray();
            Assert.True(gate.Process(0, 640, 360, 0, 640, 360, 0, 10,
                () => frames.Publish(1, 1, unwritten, 0)));
            Assert.Equal(1, gate.Accepted);
            Assert.Equal(0, gate.Published);
            Assert.Null(frames.Latest);
            Assert.Throws<ArgumentException>(() => frames.Publish(1, 1, Solid(100), 1, captureReturnedAt: .9));
            Assert.Throws<ArgumentException>(() => frames.Publish(1, 1, Solid(100), 1, captureReturnedAt: 1.1, publishedAt: 1.05));
            Assert.Throws<ArgumentException>(() => frames.Publish(1, 1, Solid(100), double.NaN));
        }

        [Fact]
        public void SenderReportsCaptureCallAgeSeparatelyFromPublicationAge()
        {
            using var frames = new FrameMailbox();
            frames.Publish(1, 1, Solid(100), 0, false, captureReturnedAt: .06, publishedAt: .07);
            var clock = new VirtualClock();
            clock.Advance(.1);
            var control = new StreamControl(true);
            var transport = new RecordingDtls(clock);
            transport.AfterSend = () => control.SetEnabled(false);
            var config = NativeOracle.Config();
            var stats = new SenderLoop(clock).Run(transport, frames, new[] { new Channel(0, 0, 1, 0) },
                config.Area.Id, config.Output, control, CancellationToken.None);
            Assert.Equal(.1, stats.TotalAgeSeconds, 8);
            Assert.Equal(.03, stats.TotalPublicationAgeSeconds, 8);
            Assert.Contains("new_frames=1", stats.Describe(clock.Now));
            Assert.Contains("call_age_mean=100.0ms", stats.Describe(clock.Now));
            Assert.Contains("publication_age_mean=30.0ms", stats.Describe(clock.Now));
        }
    }
}

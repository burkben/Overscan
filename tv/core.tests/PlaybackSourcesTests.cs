using System;
using System.Threading;
using HueSyncProbe;
using Tizen.Applications;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    [Collection(SamplerState.Name)]
    public class PlaybackSourcesTests
    {
        readonly PlaybackSources _sources = new PlaybackSources();
        double _now;
        int _calls, _samples, _result;
        bool _samplerAvailable = true;

        void Tick(double time, bool enabled = true, bool paused = false)
        {
            _now = time;
            _sources.Tick(enabled, paused, () => _now,
                () => { _calls++; return _result; },
                inWindow => { Assert.True(inWindow()); _samples++; return _samplerAvailable; });
        }

        [Fact]
        public void FirstEligibleTickAttemptsVideoAndStopPreventsNewReads()
        {
            Tick(0, false);
            Tick(80, paused: true);
            Assert.Equal(0, _calls);
            Tick(80.1);
            Assert.Equal(1, _calls);
            Tick(81, false);
            Tick(140, false);
            Assert.Equal(1, _calls);
            Tick(140.1);
            Assert.Equal(2, _calls);
        }

        [Theory]
        [InlineData(-1, 0.5)]
        [InlineData(PlaybackSources.InvalidFrame, 0.5)]
        [InlineData(PlaybackSources.UnsupportedLayout, 2.0)]
        [InlineData(PlaybackSources.LateFrame, 2.0)]
        [InlineData(-4, 2.0)]
        public void VideoEdgesVideoNeedsNoStopAndKeepsCheckingWhenEdgesAreMissing(int reason, double window)
        {
            Tick(0);
            _result = reason;
            Tick(1);
            Assert.Equal(1, _samples);
            _samplerAvailable = false;
            Tick(1 + window - .01);
            Assert.Equal(2, _calls);
            _result = 0;
            Tick(1 + window);
            Assert.Equal(3, _calls);
            Assert.Equal("full frame", _sources.Mode);
        }

        [Theory]
        [InlineData(-4, "edge colors (video refused)")]
        [InlineData(PlaybackSources.UnsupportedLayout, "edge colors (unsupported frame format, retrying)")]
        public void RepeatedVideoErrorsKeepEdgeSamplingAndPauseSuspendsBothSources(int reason, string status)
        {
            _result = reason;
            Tick(0);
            Tick(0.5);
            Tick(1.99);
            Assert.Equal(1, _calls);
            Tick(2);
            Assert.Equal(status, _sources.Mode);
            Assert.False(_sources.ProviderUnavailable);
            Assert.Equal(2, _calls);
            Assert.Equal(4, _samples);
            Tick(4, paused: true);
            Assert.Equal(2, _calls);
            Assert.Equal(4, _samples);
            _result = 0;
            Tick(5);
            Assert.Equal("full frame", _sources.Mode);
        }

        [Fact]
        public void InterruptedReadDoesNotSelectVideo()
        {
            _result = PlaybackSources.Interrupted;
            Tick(0);
            Assert.Equal("idle", _sources.Mode);
            Assert.Equal(0, _samples);
            _result = 0;
            Tick(.2);
            Assert.Equal("full frame", _sources.Mode);
        }

        [Theory]
        [InlineData(PlaybackSources.MissingProvider, "edge colors (video provider unavailable)")]
        [InlineData(PlaybackSources.BufferCheckFailed, "edge colors (buffer check failed)")]
        [InlineData(-9, "edge colors (video provider stopped: -9)")]
        public void FailedProviderStaysOnEdgesWithoutRepeatedCalls(int error, string status)
        {
            Tick(0);
            _result = error;
            Tick(1);
            Tick(8);
            Tick(20, false);
            Tick(65);
            Assert.Equal(status, _sources.Mode);
            Assert.Equal(2, _calls);
            Assert.Equal(3, _samples);
        }

        [Fact]
        public void SwitchingTheOptInChangesProviderWithoutRestartingSync()
        {
            ProtectedFallbackTests.Fresh(new ProtectedFallbackTests.FakeTv());
            bool optIn = false;
            int edges = 0, opened = 0;
            var video = new VideoStandIn(() => { optIn = false; return 0; });
            using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            {
                Sampler.RunWithoutScreenCapture((h, v, rgb, palettes, raw, start, end, bottom) =>
                {
                    // Opting out during the video read discards that frame.
                    Assert.Equal(raw[0], raw[1]);
                    if (++edges == 1)
                    {
                        Assert.Equal(0, opened);
                        optIn = true;
                    }
                    else cancel.Cancel();
                    return true;
                }, (kind, message) => {}, cancel.Token, () => true, () => false, () => false,
                    new CaptureHealth(), () => optIn, () => { opened++; return video; });
            }
            Assert.Equal(2, edges);
            Assert.Equal(1, opened);
            Assert.True(video.Closed);
            Assert.Equal("Capture source: edge color sampler", Sampler.SourceReport(true, true, false));
            Assert.Equal("Capture source: edge color sampler", Sampler.SourceReport(true, true, true));
            Assert.Equal("Last capture source: edge color sampler", Sampler.SourceReport(true, false, false));
            Assert.Equal("Capture source: off", Sampler.SourceReport(false, false, false));
        }

        [Fact]
        public void MissingTvLibraryPublishesThroughTheExistingColourSampler()
        {
            var tv = new ProtectedFallbackTests.FakeTv();
            ProtectedFallbackTests.Fresh(tv);
            using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(4)))
            {
                int packets = 0;
                Sampler.RunPlaybackFallback((h,v,rgb,palettes,raw,start,end,bottom) =>
                {
                    Assert.Equal(6 * (h + v), rgb.Length);
                    Assert.Contains(rgb, c => c > 0);
                    packets++;
                    cancel.Cancel();
                    return true;
                }, (kind, message) => {}, cancel.Token, () => true, () => false, () => false, new CaptureHealth());
                Assert.Equal(1, packets);
                Assert.Equal("edge color sampler", Sampler.LastSource);
            }
        }

        const string VideoMarker = "huesync.video.guard", VideoCall = "secvideo_api_capture_video_main";

        /// <summary>A service start that has not yet made the video call.</summary>
        static void FreshVideoGuard(string marker = null)
        {
            ProtectedFallbackTests.Field("_videoCallReturned", false);
            ProtectedFallbackTests.Field("_videoGuardStatus", "");
            if (marker == null) Preference.Remove(VideoMarker); else Preference.Set(VideoMarker, marker);
        }

        [Fact]
        public void AnOpenMenuKeepsACaptureReportAndOnlySyncOffClearsIt()
        {
            ProtectedFallbackTests.Fresh(new ProtectedFallbackTests.FakeTv());
            var health = new CaptureHealth(() => false);
            health.Attempt(false, false, 0);
            health.Attempt(false, false, CaptureHealth.ReportAfterSeconds + 1);
            Assert.Equal(CaptureHealth.Rejected, health.Status);
            var frame = new VideoStandIn(() => 0);
            Action<bool> run = syncOn =>
            {
                using (var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(350)))
                    Sampler.RunPlaybackFallback((h, v, rgb, palettes, raw, start, end, bottom) => true,
                        (kind, message) => {}, cancel.Token, () => syncOn, () => true, () => false, health, () => frame);
            };
            // The menu is open with sync on: nothing is read, and the report stays.
            run(true);
            Assert.Equal(CaptureHealth.Rejected, health.Status);
            run(false);
            Assert.Equal("", health.Status);
        }

        [Fact]
        public void TheFirstVideoCallIsMadeUnderACrashMarkerThatIsClearedWhenItReturns()
        {
            ProtectedFallbackTests.Fresh(new ProtectedFallbackTests.FakeTv());
            FreshVideoGuard();
            var during = new System.Collections.Generic.List<string>();
            using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(4)))
            {
                var frame = new VideoStandIn(() => { during.Add(Preference.Get<string>(VideoMarker)); return 0; });
                int videos = 0;
                Sampler.RunPlaybackFallback((h, v, rgb, palettes, raw, start, end, bottom) =>
                {
                    if (++videos == 2) cancel.Cancel();
                    return true;
                }, (kind, message) => {}, cancel.Token, () => true, () => false, () => false, new CaptureHealth(), () => frame);
            }
            // Only the first call is marked; once it has returned the marker reads as done.
            Assert.Equal(new[] { VideoCall, "done" }, during);
            Assert.Equal("done", Preference.Get<string>(VideoMarker));
            Assert.Equal("", Sampler.VideoGuardReport);
        }

        [Fact]
        public void AVideoCallThatEndedTheServiceIsNotRetriedUntilTheSwitchIsTurnedOnAgain()
        {
            ProtectedFallbackTests.Fresh(new ProtectedFallbackTests.FakeTv());
            // What an earlier service start left behind when the call never returned.
            FreshVideoGuard(VideoCall);
            int reads = 0, edges = 0, videos = 0;
            string report = null;
            var frame = new VideoStandIn(() => { reads++; return 0; });
            using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                Sampler.RunPlaybackFallback((h, v, rgb, palettes, raw, start, end, bottom) =>
                {
                    if (raw[0] == raw[1] && raw[1] == raw[2])
                    {
                        // The color sampler carries on while the reader is left alone.
                        if (++edges == 1)
                        {
                            Assert.Equal(0, reads);
                            Assert.Equal(VideoCall, Preference.Get<string>(VideoMarker));
                            report = Sampler.VideoGuardReport;
                            Sampler.RearmVideoReader();
                        }
                    }
                    else { videos++; cancel.Cancel(); }
                    return true;
                }, (kind, message) => {}, cancel.Token, () => true, () => false, () => false, new CaptureHealth(), () => frame);
            }
            Assert.Equal("Alternative video capture not in use: an earlier read ended the service at \""
                + VideoCall + "\"; turn the switch off and on to try again", report);
            Assert.True(edges > 0);
            Assert.Equal(1, videos);
            Assert.Equal(1, reads);
            Assert.Equal("", Sampler.VideoGuardReport);
            Assert.Equal("done", Preference.Get<string>(VideoMarker));
        }

        sealed class VideoStandIn : IPlaybackFrame
        {
            readonly Func<int> _read;
            public byte[] Y { get; } = new byte[S95fFrame.Width * S95fFrame.Height];
            public byte[] UV { get; } = new byte[S95fFrame.Width * S95fFrame.Height / 2];
            public bool Closed { get; private set; }
            public VideoStandIn(Func<int> read)
            {
                _read = read;
                Array.Fill(Y, (byte)81);
                for (int i = 0; i < UV.Length; i += 2) { UV[i] = 90; UV[i + 1] = 240; }
            }
            public int Read() => _read();
            public void Dispose() { Closed = true; }
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(-4)]
        [InlineData(PlaybackSources.UnsupportedLayout)]
        public void WorkerSendsVideoThenEdgeColoursThenFreshVideoInOneSession(int interruption)
        {
            ProtectedFallbackTests.Fresh(new ProtectedFallbackTests.FakeTv());
            int calls = 0, videos = 0, edges = 0;
            var frame = new VideoStandIn(() => ++calls == 2 ? interruption : 0);
            using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
            using (var mailbox = new FrameMailbox())
            {
                Sampler.RunPlaybackFallback((h,v,rgb,palettes,raw,start,end,bottom) =>
                {
                    bool sent = mailbox.Publish(h, v, rgb, start, false, palettes, raw, end, end, bottom);
                    Assert.True(sent);
                    if (raw[0] == raw[1] && raw[1] == raw[2])
                    {
                        Assert.Equal(1, videos);
                        edges++;
                    }
                    else
                    {
                        Assert.True(raw[0] > raw[2]);
                        if (++videos == 2) cancel.Cancel();
                    }
                    return sent;
                }, (kind, msg) => {}, cancel.Token, () => true, () => false, () => false,
                    new CaptureHealth(), () => frame);
            }
            Assert.True(edges > 0);
            Assert.Equal(2, videos);
            Assert.Equal(3, calls);
            Assert.True(frame.Closed);
            Assert.Equal("alternative video frames (" + S95fFrame.Library + ")", Sampler.LastSource);
        }

        [Fact]
        public void StopDuringVideoReadDiscardsTheLateFrameAndReleasesTheReader()
        {
            ProtectedFallbackTests.Fresh(new ProtectedFallbackTests.FakeTv());
            using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(4)))
            {
                var frame = new VideoStandIn(() => { cancel.Cancel(); return 0; });
                int published = 0;
                Sampler.RunPlaybackFallback((h,v,rgb,palettes,raw,start,end,bottom) => { published++; return true; },
                    (kind,msg) => {}, cancel.Token, () => true, () => false, () => false, new CaptureHealth(), () => frame);
                Assert.Equal(0, published);
                Assert.True(frame.Closed);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using HueSyncProbe;
using Tizen.Applications;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    /// <summary>
    /// The sampler keeps its smoothing and fallback state in statics. Classes
    /// that drive it share this collection so they never run side by side.
    /// </summary>
    [CollectionDefinition(Name)]
    public class SamplerState { public const string Name = "Sampler statics"; }

    /// <summary>
    /// Copy-protected video: the shipped fallback driven by a stand-in for the
    /// TV's color sampler. No vendor library is loaded.
    /// </summary>
    [Collection(SamplerState.Name)]
    public class ProtectedFallbackTests
    {
        const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;
        const string Marker = "huesync.sampler.guard";
        const int Hc = 16, Vc = 9, Zones = (Hc + Vc) * 2, FullWidth = 3840, FullHeight = 2160, Block = 16;
        static readonly Type Fallback = typeof(Sampler);

        /// <summary>A screen that is a grey ramp, dark on the left and bright on the right.</summary>
        internal sealed class FakeTv
        {
            public readonly int[] X = new int[8], Y = new int[8];
            public readonly List<int> PointsX = new List<int>(), PointsY = new List<int>();
            public int Sets;
            public bool Fail, Throw;
            /// The fourth value of each reading (lowInputLagOnOff); 0 is a TV outside Game Mode.
            public int LowInputLag;
            public int Position(int slot, int x, int y)
            {
                if (Throw) throw new InvalidOperationException("stand-in sampler call failed");
                X[slot] = x; Y[slot] = y; PointsX.Add(x); PointsY.Add(y); Sets++; return Fail ? -1 : 0;
            }
            public int Pixel(int slot, IntPtr rgb)
            {
                if (Fail) return -1;
                // The interface reports 10-bit means. Grey passes gamut mapping unchanged.
                int value = X[slot] * 1023 / FullWidth;
                for (int channel = 0; channel < 3; channel++) Marshal.WriteInt32(rgb, channel * 4, value);
                Marshal.WriteInt32(rgb, 12, LowInputLag);
                return 0;
            }
        }

        internal sealed class Run
        {
            public readonly List<byte[]> Frames = new List<byte[]>();
            public readonly List<int> SetsAtFrame = new List<int>();
            public readonly List<bool> HasBottom = new List<bool>();
            public readonly List<string> Log = new List<string>();
            public bool Returned;
            public double Seconds;
        }

        internal static void Field(string name, object value) { Fallback.GetField(name, Any).SetValue(null, value); }
        static T Field<T>(string name) { return (T)Fallback.GetField(name, Any).GetValue(null); }

        /// <summary>Puts every static the fallback reads back to a fresh service start.</summary>
        internal static void Fresh(FakeTv tv, bool samplerPresent = true, int slots = 2, Func<int, int, bool> needsBottom = null,
            int delayMs = 20)
        {
            object sampler = null;
            if (samplerPresent)
            {
                Type type = typeof(ColourSampler);
                Delegate position = Delegate.CreateDelegate(type.GetNestedType("PositionFunc", Any), tv, nameof(FakeTv.Position));
                Delegate pixel = Delegate.CreateDelegate(type.GetNestedType("PixelFunc", Any), tv, nameof(FakeTv.Pixel));
                sampler = type.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single().Invoke(new object[]
                    { "cs_ve", position, pixel, slots, Block, Block, delayMs, FullWidth, FullHeight, "stand-in" });
            }
            Preference.Remove(Marker);
            Field("_colourSampler", sampler);
            Field("_colourSamplerTried", true);
            Field("_colourSamplerStatus", samplerPresent ? "stand-in" : "none");
            Field("_protectedActive", false);
            Field("_nextRound", 0);
            Field("_roundFailures", 0);
            Field("_restUntil", 0L);
            Field("_pointX", null);
            Field("_running", true);
            Field("_needsBottom", needsBottom ?? ((h, v) => true));
            Field("_layoutBottom", true);
            Field("_samplerOnly", false);
            Field("_lowInputLagLogged", false);
            Field("_menuOpened", false);
            Fallback.GetMethod("ResetTemporalState", Any).Invoke(null, new object[] { Zones });
        }

        internal static Run Follow(FakeTv tv, CaptureHealth health = null, int stopAfterFrames = int.MaxValue)
        {
            var run = new Run();
            Func<int, int, byte[], ColourPalette[], byte[], double, double, bool, bool> publish =
                (h, v, packet, palettes, raw, started, returned, hasBottom) =>
                {
                    Assert.Equal(Hc, h);
                    Assert.Equal(Vc, v);
                    Assert.Null(palettes);
                    Assert.True(returned >= started);
                    Assert.Equal(Zones * 3, packet.Length);
                    run.Frames.Add((byte[])raw.Clone());
                    run.HasBottom.Add(hasBottom);
                    run.SetsAtFrame.Add(tv.Sets);
                    return true;
                };
            Action<string, string> log = (kind, message) => run.Log.Add(kind + ": " + message);
            Func<bool> shouldCapture = () => run.Frames.Count < stopAfterFrames;
            var clock = Stopwatch.StartNew();
            run.Returned = (bool)Fallback.GetMethod("FollowProtectedPicture", Any).Invoke(null, new object[]
                { publish, log, CancellationToken.None, shouldCapture, Hc, Vc, new byte[Zones * 3], health });
            run.Seconds = clock.Elapsed.TotalSeconds;
            return run;
        }

        static double Now() { return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency; }

        /// <summary>
        /// A TV without the full-frame capture library: the sampler is the only
        /// source. Runs until <paramref name="done"/> says so after a frame, or
        /// for <paramref name="milliseconds"/> when no frame is expected.
        /// </summary>
        internal static Run SamplerOnly(FakeTv tv, CaptureHealth health = null, Func<Run, bool> done = null,
            Func<Run, bool> capturing = null, int milliseconds = 15000, bool stopInsteadOfCancel = false)
        {
            var run = new Run();
            using (var cancel = new CancellationTokenSource(milliseconds))
            {
                Func<int, int, byte[], ColourPalette[], byte[], double, double, bool, bool> publish =
                    (h, v, packet, palettes, raw, started, returned, hasBottom) =>
                    {
                        Assert.Equal(Hc, h);
                        Assert.Equal(Vc, v);
                        run.Frames.Add((byte[])raw.Clone());
                        run.HasBottom.Add(hasBottom);
                        run.SetsAtFrame.Add(tv.Sets);
                        if (done != null && done(run))
                        {
                            if (stopInsteadOfCancel) Sampler.Stop(); else cancel.Cancel();
                        }
                        return true;
                    };
                Action<string, string> log = (kind, message) => run.Log.Add(kind + ": " + message);
                Func<bool> shouldCapture = () => capturing == null || capturing(run);
                var clock = Stopwatch.StartNew();
                Fallback.GetMethod("RunSamplerOnly", Any).Invoke(null, new object[] { publish, log, cancel.Token, shouldCapture, health });
                run.Seconds = clock.Elapsed.TotalSeconds;
                run.Returned = true;
            }
            return run;
        }

        [Fact]
        public void TheSamplerWaitsForTheMenuOrSyncBeforeLoading()
        {
            var tv = new FakeTv();
            Fresh(tv);
            Field("_colourSamplerTried", false);
            var health = new CaptureHealth();
            // Started at boot: sync off and no menu yet, so nothing is loaded.
            Run waiting = SamplerOnly(tv, health, capturing: r => false, milliseconds: 600);
            Assert.Contains("Sampler: color sampler deferred until the menu opens or sync is on", waiting.Log);
            Assert.False(Field<bool>("_colourSamplerTried"));
            Assert.NotEqual(CaptureHealth.Unavailable, health.Status);

            // The menu opens with sync still off. The sampler loads; this host has
            // none, so capture is reported unavailable before the first Start.
            Sampler.MenuOpened();
            Run opened = SamplerOnly(tv, health, capturing: r => false, milliseconds: 5000);
            Assert.True(opened.Seconds < 4, "seconds=" + opened.Seconds);
            Assert.True(Field<bool>("_colourSamplerTried"));
            Assert.Equal(CaptureHealth.Unavailable, health.Status);
            Field("_menuOpened", false);
        }

        [Fact]
        public void ARefusedPictureIsFollowedThroughTheSamplerRing()
        {
            var tv = new FakeTv();
            Fresh(tv);
            Run run = Follow(tv, stopAfterFrames: 3);

            Assert.True(run.Returned);
            Assert.Equal(3, run.Frames.Count);
            // Every point is read before the first frame; later frames refresh half the ring.
            Assert.Equal(new[] { 16, 24, 32 }, run.SetsAtFrame);
            Assert.Equal(16, tv.PointsX.Zip(tv.PointsY, (x, y) => (x, y)).Take(16).Distinct().Count());

            // Zones run top L-R, right T-B, bottom R-L, left B-T.
            byte[] raw = run.Frames[0];
            Func<int, int> zone = index => raw[index * 3];
            Assert.All(Enumerable.Range(0, Zones), z => Assert.True(raw[z * 3] == raw[z * 3 + 1] && raw[z * 3] == raw[z * 3 + 2]));
            Assert.All(Enumerable.Range(1, 13), z => Assert.True(zone(z + 1) >= zone(z)));
            Assert.True(zone(14) - zone(1) > 150);
            // The corner zones blend toward the neighbouring edge, so they are left out.
            Assert.All(Enumerable.Range(Hc + 1, Vc - 2), z => Assert.True(zone(z) > 235));
            Assert.All(Enumerable.Range(Hc + Vc + 1, 13), z => Assert.True(zone(z + 1) <= zone(z)));
            Assert.All(Enumerable.Range(Hc * 2 + Vc + 1, Vc - 2), z => Assert.True(zone(z) < 15));
            // A zone that holds a sample point carries that sample: x=352 of 3840 is 93/1023, 23/255.
            Assert.InRange(zone(1), 22, 24);
            Assert.All(Field<double[]>("_zoneWeight"), weight => Assert.InRange(weight, 0, 0.999999));
            Assert.Equal("done", Preference.Get<string>(Marker));
        }

        [Fact]
        public void SamplePointsStayInsideAWidescreenPictureAndTheSamplerSpace()
        {
            var tv = new FakeTv();
            Fresh(tv);
            Follow(tv, stopAfterFrames: 1);
            Assert.Equal(16, tv.Sets);
            Assert.All(tv.PointsX, x => Assert.InRange(x, 0, FullWidth - Block));
            // A 2.39:1 film leaves bars over the top and bottom 12.8% of a 16:9 screen.
            Assert.All(tv.PointsY, y => Assert.InRange(y, (int)(FullHeight * 0.128), (int)(FullHeight * 0.872) - Block));
        }

        [Fact]
        public void WithABottomLightTheWholeRingIsReadAndFramesHaveABottom()
        {
            var tv = new FakeTv();
            Fresh(tv, needsBottom: (h, v) => true);
            Run run = Follow(tv, stopAfterFrames: 2);
            Assert.Equal(new[] { 16, 24 }, run.SetsAtFrame);
            Assert.All(run.HasBottom, Assert.True);
            Assert.Contains(tv.PointsY, y => y > FullHeight / 2);
        }

        [Fact]
        public void WithoutABottomLightTheBottomPointsAreNotRead()
        {
            var tv = new FakeTv();
            Fresh(tv, needsBottom: (h, v) => false);
            Run run = Follow(tv, stopAfterFrames: 3);

            // 5 of the 16 points fall on bottom zones; the other 11 keep their places.
            Assert.Equal(11, Field<int[]>("_pointX").Length);
            Assert.Equal(11, tv.PointsX.Zip(tv.PointsY, (x, y) => (x, y)).Take(11).Distinct().Count());
            // 6 rounds before the first frame (the last reads one point), then 3
            // rounds per frame.
            Assert.Equal(new[] { 11, 17, 22 }, run.SetsAtFrame);
            // Nothing is read below the side points' span.
            Assert.All(tv.PointsY, y => Assert.True(y < (int)(FullHeight * 0.85) - Block, "y=" + y));
            Assert.All(run.HasBottom, Assert.False);
            Assert.Contains(run.Log, line => line.Contains("not measuring it"));
        }

        [Fact]
        public void WithoutTheBottomTheSidesAreNotBlendedAcrossIt()
        {
            var tv = new FakeTv();
            Fresh(tv, needsBottom: (h, v) => false);
            byte[] raw = Follow(tv, stopAfterFrames: 1).Frames[0];
            Func<int, int> zone = index => raw[index * 3];
            // The ramp is bright on the right and dark on the left. The lowest
            // right zone keeps the right side's colour, the lowest left zone the
            // left side's, instead of a blend between them.
            // Points sit on zones 23 (right) and 42 (left); 24 and 41 lie between them.
            Assert.True(zone(23) > 235 && zone(42) < 15);
            Assert.Equal(zone(23), zone(24));
            Assert.Equal(zone(42), zone(41));
            // Unmeasured bottom zones copy the top zone above them.
            Assert.All(Enumerable.Range(0, Hc), i =>
                Assert.Equal(zone(Hc - 1 - i), zone(Hc + Vc + i)));
        }

        [Fact]
        public void OnceTheRoomIsReadTheRingDropsTheBottomWithoutWaiting()
        {
            var tv = new FakeTv();
            bool needed = true;
            Fresh(tv, needsBottom: (h, v) => needed);
            Run run = SamplerOnly(tv, done: r =>
            {
                if (r.Frames.Count == 2) needed = false;
                return r.HasBottom.Count(b => !b) >= 2;
            }, milliseconds: 5000);

            Assert.Equal(new[] { true, true, false, false }, run.HasBottom);
            // The smaller ring is read whole before its first frame.
            // The smaller ring is read whole (11 points) before its first frame,
            // then half of it (3 rounds of 2) per frame.
            Assert.Equal(new[] { 16, 24, 35, 41 }, run.SetsAtFrame);
            Assert.Contains(run.Log, line => line.Contains("not measuring it"));
        }

        [Fact]
        public void TimingsReportsWhyTheSamplerIsUsedWhatTheTvReportsAndTheRing()
        {
            Func<string> report = () => (string)Fallback.GetProperty("SamplerReport", Any).GetValue(null);
            var tv = new FakeTv();

            Fresh(tv);
            Field("_colourSamplerTried", false);
            Assert.Equal("", report());

            Fresh(tv);
            Follow(tv, stopAfterFrames: 1);
            Assert.Equal("Color sampler (copy-protected picture): stand-in; 16 points", report());

            Fresh(tv, needsBottom: (h, v) => false);
            SamplerOnly(tv, done: r => r.Frames.Count >= 1);
            Assert.Equal("Color sampler (no full-frame capture): stand-in; 11 points, bottom edge not read", report());

            Fresh(tv, samplerPresent: false);
            Assert.Equal("Color sampler not in use: none", report());
        }

        [Fact]
        public void InGameModeEachReadWaitsLongerThanTheTvReports()
        {
            Func<string> report = () => (string)Fallback.GetProperty("SamplerReport", Any).GetValue(null);
            Func<ColourSampler> sampler = () => Field<ColourSampler>("_colourSampler");
            int minimum = ColourSampler.LowInputLagSettleMs;
            var tv = new FakeTv();
            // Below any Game Mode minimum, so the change shows whatever it is set to.
            Fresh(tv, delayMs: 10);
            Assert.Equal(10, sampler().SettleMs);

            tv.LowInputLag = 1;
            Run on = Follow(tv, stopAfterFrames: 1);
            Assert.Equal(minimum, sampler().SettleMs);
            Assert.Equal(1, on.Log.Count(line => line.Contains("low input lag")));
            Assert.Contains("Sampler: low input lag (Game Mode) reported (1); waiting " + minimum + " ms per read", on.Log);
            Assert.Equal("Color sampler (copy-protected picture): stand-in; 16 points; Game Mode (low input lag 1), "
                + "waiting " + minimum + " ms per read", report());
            // 8 rounds of 2 points before the first frame. The first round's reads are
            // what report Game Mode, so that round still waits the reported 10 ms;
            // the other 7 wait at least the minimum.
            Assert.True(on.Seconds >= 7 * minimum / 1000.0, "seconds=" + on.Seconds);

            tv.LowInputLag = 0;
            Run off = Follow(tv, stopAfterFrames: 1);
            Assert.Equal(10, sampler().SettleMs);
            Assert.Contains("Sampler: low input lag no longer reported; waiting 10 ms per read", off.Log);
            Assert.Equal("Color sampler (copy-protected picture): stand-in; 16 points", report());
        }

        [Fact]
        public void GameModeNeverShortensALongerSettleTheTvReports()
        {
            var tv = new FakeTv { LowInputLag = 1 };
            Fresh(tv, delayMs: 40);
            Follow(tv, stopAfterFrames: 1);
            Assert.Equal(40, Field<ColourSampler>("_colourSampler").SettleMs);
        }

        [Fact]
        public void AFailedReadLeavesTheGameModeValueAlone()
        {
            var tv = new FakeTv { LowInputLag = 1 };
            Fresh(tv);
            Follow(tv, stopAfterFrames: 1);
            tv.Fail = true;
            tv.LowInputLag = 0;
            ColourSampler sampler = Field<ColourSampler>("_colourSampler");
            Assert.NotEqual(0, sampler.Get(0, out _, out _, out _));
            Assert.Equal(1, sampler.LowInputLag);
        }

        [Fact]
        public void ASampledFrameCountsAsAPictureForTheMenu()
        {
            var tv = new FakeTv();
            Fresh(tv);
            var health = new CaptureHealth();
            double now = Now();
            health.Attempt(false, false, now - CaptureHealth.ReportAfterSeconds - 1);
            health.Attempt(false, false, now);
            Assert.Equal(CaptureHealth.Rejected, health.Status);

            Follow(tv, health, stopAfterFrames: 1);
            Assert.Equal("", health.Status);
            // The next refused full-frame retry starts a new wait; it does not report at once.
            health.Attempt(false, false, Now());
            Assert.Equal("", health.Status);
        }

        [Fact]
        public void AFullFrameIsRequestedAgainAfterAboutTwoSeconds()
        {
            var tv = new FakeTv();
            Fresh(tv);
            Run run = Follow(tv);
            Assert.True(run.Returned);
            Assert.InRange(run.Seconds, 1.9, 10);
            Assert.True(run.Frames.Count >= 4, "frames=" + run.Frames.Count);
        }

        [Fact]
        public void AFailingSamplerPublishesNothingThenRests()
        {
            var tv = new FakeTv { Fail = true };
            Fresh(tv);
            var health = new CaptureHealth();
            double now = Now();
            health.Attempt(false, false, now - CaptureHealth.ReportAfterSeconds - 1);
            health.Attempt(false, false, now);

            Run first = Follow(tv, health);
            Assert.False(first.Returned);
            Assert.Empty(first.Frames);
            Assert.Contains(first.Log, line => line.Contains("resting"));
            Assert.Equal(CaptureHealth.Rejected, health.Status);

            int sets = tv.Sets;
            Run second = Follow(tv, health);
            Assert.False(second.Returned);
            Assert.Equal(sets, tv.Sets);
        }

        [Fact]
        public void ATvWithoutTheSamplerKeepsTheNormalBackoff()
        {
            var tv = new FakeTv();
            Fresh(tv, samplerPresent: false);
            Run run = Follow(tv);
            Assert.False(run.Returned);
            Assert.Empty(run.Frames);
            Assert.Equal(0, tv.Sets);
        }

        [Fact]
        public void WithoutTheCaptureLibraryTheSamplerAloneKeepsFollowingThePicture()
        {
            var tv = new FakeTv();
            Fresh(tv);
            var health = new CaptureHealth();
            // Long enough to pass the two-second point where a full frame would be retried.
            Run run = SamplerOnly(tv, health, done: r => r.Frames.Count >= 30);

            Assert.Equal(30, run.Frames.Count);
            Assert.InRange(run.Seconds, 2.0, 14);
            // One whole ring first, then half a ring per frame with no restart at the hand-back.
            Assert.Equal(16, run.SetsAtFrame[0]);
            Assert.All(Enumerable.Range(1, 29), i => Assert.Equal(8, run.SetsAtFrame[i] - run.SetsAtFrame[i - 1]));
            Assert.Equal("", health.Status);
            Assert.Contains(run.Log, line => line.Contains("no full-frame capture; color sampler in use"));
            // The picture is the same grey ramp the protected fallback reads.
            byte[] raw = run.Frames[0];
            Assert.True(raw[14 * 3] - raw[1 * 3] > 150);
        }

        [Fact]
        public void WithoutTheCaptureLibraryPausingStopsSamplingAndResumingReadsTheWholeRingAgain()
        {
            var tv = new FakeTv();
            Fresh(tv);
            long pausedAt = 0;
            int setsWhenPaused = -1, setsWhenResumed = -1;
            Func<Run, bool> capturing = r =>
            {
                if (r.Frames.Count < 3 || setsWhenResumed >= 0) return true;
                if (pausedAt == 0) { pausedAt = Stopwatch.GetTimestamp(); setsWhenPaused = tv.Sets; }
                if ((Stopwatch.GetTimestamp() - pausedAt) * 1000 / Stopwatch.Frequency < 400) return false;
                setsWhenResumed = tv.Sets;
                return true;
            };
            Run run = SamplerOnly(tv, done: r => r.Frames.Count >= 5, capturing: capturing);

            Assert.Equal(setsWhenPaused, setsWhenResumed);
            // Colours from before the pause are not reused: all 16 points are read again.
            Assert.Equal(new[] { 16, 24, 32, 48, 56 }, run.SetsAtFrame);
        }

        [Fact]
        public void WithoutTheCaptureLibraryStopEndsSamplingPromptly()
        {
            var tv = new FakeTv();
            Fresh(tv);
            Run run = SamplerOnly(tv, done: r => r.Frames.Count >= 2, stopInsteadOfCancel: true);
            Assert.Equal(2, run.Frames.Count);
            Assert.InRange(run.Seconds, 0, 2);
        }

        [Fact]
        public void WithoutTheCaptureLibraryAFailingSamplerIsReportedToTheMenu()
        {
            var tv = new FakeTv { Fail = true };
            Fresh(tv);
            var health = new CaptureHealth();
            // The sampler has already been failing for longer than the reporting wait.
            health.Attempt(false, false, Now() - CaptureHealth.ReportAfterSeconds - 1);
            Assert.Equal("", health.Status);

            Run run = SamplerOnly(tv, health, milliseconds: 1500);
            Assert.Empty(run.Frames);
            Assert.Equal(CaptureHealth.Rejected, health.Status);
        }

        [Fact]
        public void WithoutTheCaptureLibraryASamplerCallThatThrowsMakesCaptureUnavailable()
        {
            var tv = new FakeTv { Throw = true };
            Fresh(tv);
            var health = new CaptureHealth();
            Run run = SamplerOnly(tv, health, milliseconds: 5000);
            Assert.Empty(run.Frames);
            Assert.InRange(run.Seconds, 0, 3);
            Assert.Equal(CaptureHealth.Unavailable, health.Status);
        }

        [Fact]
        public void WithNeitherCaptureLibraryNorSamplerCaptureIsUnavailable()
        {
            var tv = new FakeTv();
            Fresh(tv, samplerPresent: false);
            var health = new CaptureHealth();
            Run run = SamplerOnly(tv, health, milliseconds: 5000);
            Assert.Empty(run.Frames);
            Assert.InRange(run.Seconds, 0, 1);
            Assert.Equal(0, tv.Sets);
            Assert.Contains(run.Log, line => line.Contains("color sampler unavailable"));
            Assert.Equal(CaptureHealth.Unavailable, health.Status);
        }

        [Fact]
        public void ASamplerThatEndedTheServiceIsNotTriedAgain()
        {
            Preference.Set(Marker, "cs_ve_get_rgb_measure_pixel");
            try
            {
                Assert.Null(ColourSampler.Load(out string status));
                Assert.Contains("not retried", status);
                Assert.Equal("cs_ve_get_rgb_measure_pixel", Preference.Get<string>(Marker));
            }
            finally { Preference.Remove(Marker); }
        }

        [Fact]
        public void AHostWithoutTheVendorLibraryHasNoSamplerAndLeavesNoCrashMarker()
        {
            Preference.Remove(Marker);
            try
            {
                Assert.Null(ColourSampler.Load(out string status));
                Assert.NotEqual("", status);
                Assert.Equal("done", Preference.Get<string>(Marker));
            }
            finally { Preference.Remove(Marker); }
        }
    }
}

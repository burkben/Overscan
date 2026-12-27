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
            /// When set, the 10-bit R, G and B shown at a block position instead of the ramp.
            public Func<int, int, int[]> Picture;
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
                int[] shown = Picture == null ? new[] { value, value, value } : Picture(X[slot], Y[slot]);
                for (int channel = 0; channel < 3; channel++) Marshal.WriteInt32(rgb, channel * 4, shown[channel]);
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
            Field("_heldFrames", 0L);
            Field("_menuOpened", false);
            Fallback.GetMethod("ResetTemporalState", Any).Invoke(null, new object[] { Zones });
        }

        [Fact]
        public void StandbyDuringASamplerRoundStopsFurtherNativeReads()
        {
            var tv = new FakeTv { Picture = (_, __) => throw new Exception("Unexpected pixel read") };
            Fresh(tv, slots: 4);
            var run = Follow(tv, stillActive: () => tv.Sets < 1);
            Assert.True(run.Returned);
            Assert.Equal(1, tv.Sets);
            Assert.Empty(run.Frames);
        }

        internal static Run Follow(FakeTv tv, CaptureHealth health = null, int stopAfterFrames = int.MaxValue,
            Func<bool> stillActive = null)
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
            Func<bool> shouldCapture = () => run.Frames.Count < stopAfterFrames && (stillActive == null || stillActive());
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
                Fallback.GetMethod("RunSamplerOnly", Any).Invoke(null, new object[] { publish, log, cancel.Token, shouldCapture, health, null });
                run.Seconds = clock.Elapsed.TotalSeconds;
                run.Returned = true;
            }
            return run;
        }

        [Fact]
        public void AutomaticResumeDoesNotLoadTheSamplerDuringTheInitialServiceHold()
        {
            Fresh(new FakeTv());
            Field("_colourSamplerTried", false);
            bool held = true;
            using (var cancel = new CancellationTokenSource(2000))
            {
                Sampler.RunWithoutScreenCapture(null, (kind, message) =>
                {
                    if (!message.Contains("deferred")) return;
                    Assert.False(Field<bool>("_colourSamplerTried"));
                    held = false;
                }, cancel.Token, () => true, () => held, () => false, new CaptureHealth(), () => false);
            }
            Assert.False(held);
            Assert.True(Field<bool>("_colourSamplerTried"));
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
            // Side spots reach up to 10% in from the 4% inset.
            Assert.All(Enumerable.Range(Hc + 1, Vc - 2), z => Assert.True(zone(z) > 215));
            Assert.All(Enumerable.Range(Hc + Vc + 1, 13), z => Assert.True(zone(z + 1) <= zone(z)));
            Assert.All(Enumerable.Range(Hc * 2 + Vc + 1, Vc - 2), z => Assert.True(zone(z) < 35));
            // A zone that holds a sample point carries that point's one read so far.
            // The first read of all is point 0, which sits on zone 1.
            int first = (tv.PointsX[0] * 1023 / FullWidth) >> 2;
            Assert.InRange(zone(1), first - 1, first + 1);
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
        public void EachPointIsReadAtFourSpotsInTurnInsideItsOwnStretchOfEdge()
        {
            var tv = new FakeTv();
            Fresh(tv);
            // 16 reads, then 8 per frame: by the ninth frame every point has been read five times.
            SamplerOnly(tv, done: r => r.Frames.Count >= 9);
            var reads = tv.PointsX.Zip(tv.PointsY, (x, y) => (x, y)).ToList();
            Assert.Equal(16 * 4, reads.Distinct().Count());
            // The fifth visit to a point returns to its first spot: 2 slots, so 8 rounds a ring.
            Assert.Equal(reads[0], reads[4 * 16]);
            Assert.NotEqual(reads[0], reads[16]);
            Assert.All(tv.PointsX, x => Assert.InRange(x, 0, FullWidth - Block));
            Assert.All(tv.PointsY, y => Assert.InRange(y, (int)(FullHeight * 0.128), (int)(FullHeight * 0.872) - Block));
            // Point 0 stands for the top edge's first fifth and stays in it.
            Assert.All(Enumerable.Range(0, 5), visit => Assert.InRange(reads[visit * 16].x, 0, FullWidth / 5));
        }

        [Fact]
        public void ASmallBrightDetailUnderOneSpotDoesNotColourTheEdge()
        {
            // Public issue 6: a yellow rating badge on a dark menu sat under one block.
            var probe = new FakeTv();
            Fresh(probe);
            Follow(probe, stopAfterFrames: 1);
            // The second round's first slot reads point 1, which sits on top zone 4.
            int badgeX = probe.PointsX[2], badgeY = probe.PointsY[2];

            var tv = new FakeTv();
            tv.Picture = (x, y) => x == badgeX && y == badgeY ? new[] { 1023, 800, 0 } : new[] { 0, 0, 0 };
            Fresh(tv);
            Run run = SamplerOnly(tv, done: r => r.Frames.Count >= 12);

            // With one read held, the badge is all the point knows.
            Assert.True(run.Frames[0][4 * 3] > 200, "red=" + run.Frames[0][4 * 3]);
            // From its third read on the median leaves the badge out, including
            // each time its spot comes round again.
            Assert.All(run.Frames.Skip(4), raw => Assert.All(raw, value => Assert.Equal(0, value)));
            Assert.Contains(tv.PointsX.Zip(tv.PointsY, (x, y) => (x, y)).Skip(16), read => read == (badgeX, badgeY));
        }

        [Fact]
        public void AStillDetailedPictureGivesTheSameColoursFrameAfterFrame()
        {
            var tv = new FakeTv();
            // A checkerboard: neighbouring spots of one point see black or white.
            tv.Picture = (x, y) => (x / 64 + y / 64) % 2 == 0 ? new[] { 1023, 1023, 1023 } : new[] { 0, 0, 0 };
            Fresh(tv);
            Run run = SamplerOnly(tv, done: r => r.Frames.Count >= 16);
            // The spots do differ, or this would show nothing.
            Assert.Contains(Enumerable.Range(1, 6), i => !run.Frames[i].SequenceEqual(run.Frames[0]));
            // Once every spot has been read, nothing moves: no shimmer, and the
            // detail is not mistaken for a changed picture.
            Assert.All(run.Frames.Skip(8), raw => Assert.Equal(run.Frames[8], raw));
        }

        [Fact]
        public void AChangedPictureIsFollowedAtOnce()
        {
            var tv = new FakeTv();
            // Black for the first frame's 16 reads and ten more frames of 8, then white.
            int changeAt = 16 + 10 * 8;
            tv.Picture = (x, y) => tv.Sets > changeAt ? new[] { 1023, 1023, 1023 } : new[] { 0, 0, 0 };
            Fresh(tv);
            Run run = SamplerOnly(tv, done: r => r.Frames.Count >= 14);

            Assert.All(run.Frames.Take(11), raw => Assert.All(raw, value => Assert.Equal(0, value)));
            // Half the ring is read per frame, so two frames later every point has
            // one white read. A median over four reads would still be black.
            Assert.All(run.Frames[12], value => Assert.Equal(255, value));
            Assert.All(run.Frames[13], value => Assert.Equal(255, value));
        }

        /// A checkerboard that is still for 11 frames, swaps black and white
        /// every two frames for <paramref name="swaps"/> swaps, then is still.
        static Func<int, int, int[]> SwappingCheckerboard(FakeTv tv, int swaps)
        {
            int changeAt = 16 + 10 * 8;
            return (x, y) =>
            {
                int swap = tv.Sets <= changeAt ? 0 : Math.Min(swaps, (tv.Sets - changeAt - 1) / 16 + 1);
                return (x / 64 + y / 64 + swap) % 2 == 0 ? new[] { 1023, 1023, 1023 } : new[] { 0, 0, 0 };
            };
        }

        [Fact]
        public void WhileThePictureKeepsChangingEachPointStaysAtOneSpot()
        {
            // Public issue 6 on 1.2.10: scrolling a page of thumbnails flashed the
            // lights, each point showing a different spot's detail at every visit.
            var tv = new FakeTv();
            tv.Picture = SwappingCheckerboard(tv, 20);
            Fresh(tv);
            // 11 still frames, 40 changing ones, then long enough to go back to the spots.
            Run run = SamplerOnly(tv, done: r => r.Frames.Count >= 120);
            var reads = tv.PointsX.Zip(tv.PointsY, (x, y) => (x, y)).ToList();

            // From two frames after the first swap until the last one, 16 points are read at 16 places.
            int from = 16 + 12 * 8, until = 16 + 50 * 8;
            Assert.Equal(16, reads.Skip(from).Take(until - from).Distinct().Count());
            Assert.Contains("one spot each while the picture moves", (string)Fallback.GetProperty("SamplerReport", Any).GetValue(null));

            // An even number of swaps ends on the first picture. Once it has been
            // still for a while every spot is read again, and the colours are the
            // medians they were before it moved.
            Assert.Equal(16 * 4, reads.Skip(reads.Count - 16 * 8).Distinct().Count());
            Assert.Equal(run.Frames[9], run.Frames[119]);
            Assert.All(run.Frames.Skip(112), raw => Assert.Equal(run.Frames[119], raw));

            // Going back to the medians is a fade, not a step: between the last
            // frame at one spot and the medians, no frame moves a zone by more
            // than a small part of the way.
            int last = Enumerable.Range(0, 119).Last(n => !run.Frames[n].SequenceEqual(run.Frames[119]));
            int first = Enumerable.Range(1, last - 1).Last(n => run.Frames[n].SequenceEqual(run.Frames[n - 1]));
            Assert.True(last - first >= 12, "the fade took " + (last - first) + " frames");
        }

        [Fact]
        public void AChangeWhileTheOtherSpotsAreReadAgainIsFollowedAtOnce()
        {
            var tv = new FakeTv();
            // Two swaps, still from frame 15. The other spots are read again from
            // about frame 23 to 35; the picture goes white in the middle of that.
            Func<int, int, int[]> swapping = SwappingCheckerboard(tv, 2);
            int whiteAt = 16 + 28 * 8;
            tv.Picture = (x, y) => tv.Sets > whiteAt ? new[] { 1023, 1023, 1023 } : swapping(x, y);
            Fresh(tv);
            Run run = SamplerOnly(tv, done: r => r.Frames.Count >= 34);

            Assert.Contains(run.Frames[28], value => value != 255);
            Assert.All(run.Frames.Skip(31), raw => Assert.All(raw, value => Assert.Equal(255, value)));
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
            Assert.Equal(11, Field<int>("_layoutPoints"));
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
            Assert.True(zone(23) > 215 && zone(42) < 35);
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
            Assert.Equal("Color sampler (copy-protected picture): stand-in; 16 points, 4 spots each", report());

            Fresh(tv, needsBottom: (h, v) => false);
            SamplerOnly(tv, done: r => r.Frames.Count >= 1);
            Assert.Equal("Color sampler (no full-frame capture): stand-in; 11 points, 4 spots each, bottom edge not read", report());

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
            Assert.Equal("Color sampler (copy-protected picture): stand-in; 16 points, 4 spots each; Game Mode (low input lag 1), "
                + "waiting " + minimum + " ms per read", report());
            // 8 rounds of 2 points before the first frame. The first round's reads are
            // what report Game Mode, so that round still waits the reported 10 ms;
            // the other 7 wait at least the minimum.
            Assert.True(on.Seconds >= 7 * minimum / 1000.0, "seconds=" + on.Seconds);

            tv.LowInputLag = 0;
            Run off = Follow(tv, stopAfterFrames: 1);
            Assert.Equal(10, sampler().SettleMs);
            Assert.Contains("Sampler: low input lag no longer reported; waiting 10 ms per read", off.Log);
            Assert.Equal("Color sampler (copy-protected picture): stand-in; 16 points, 4 spots each", report());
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

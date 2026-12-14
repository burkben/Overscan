using System;
using System.Linq;
using System.Reflection;
using HueSyncProbe;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    /// <summary>
    /// Overscan issue 16: on a Frame in Art Mode one light flashed blue for
    /// about a tenth of a second, several times a second, over artwork that
    /// did not change. The guard holds a brief change away from a still
    /// picture back and lets a lasting one through.
    /// </summary>
    public class StillPictureGuardTests
    {
        const int Zones = 50;
        /// About the pace of full-frame capture.
        const double Frame = 0.075;

        static double[] Picture(double r, double g, double b)
        {
            var zones = new double[Zones * 3];
            for (int i = 0; i < Zones; i++) { zones[i * 3] = r; zones[i * 3 + 1] = g; zones[i * 3 + 2] = b; }
            return zones;
        }

        static double[] Art() { return Picture(0.6, 0.5, 0.2); }

        /// The artwork with a few zones on the right gone deep blue.
        static double[] Flash()
        {
            double[] zones = Art();
            for (int zone = 18; zone < 22; zone++) { zones[zone * 3] = 0.02; zones[zone * 3 + 1] = 0.05; zones[zone * 3 + 2] = 0.9; }
            return zones;
        }

        /// Shows the artwork until it counts as still; returns the time of the next frame.
        static double Settle(StillPictureGuard guard, double now = 100)
        {
            for (double until = now + StillPictureGuard.StillSeconds + Frame; now < until; now += Frame)
                Assert.False(guard.Filter(Art(), now));
            return now;
        }

        [Fact]
        public void OnlyAStablePictureUsesReducedCaptureRateAndMovementImmediatelyRestoresIt()
        {
            var guard = new StillPictureGuard();
            var gate = new CaptureResultGate();
            Assert.False(guard.IsStill);
            double now = Settle(guard);
            Assert.True(guard.IsStill);
            Assert.Equal(125, gate.DelayMs(guard.IsStill, 75));
            Assert.True(guard.Filter(Flash(), now + .2));
            Assert.False(guard.IsStill);
            Assert.Equal(0, gate.DelayMs(guard.IsStill, 75));
            Assert.False(guard.Filter(Art(), now + .28));
            Assert.True(guard.IsStill);
            guard.Restart();
            Assert.False(guard.IsStill);
        }

        [Fact]
        public void AFlashAwayFromAStillPictureNeverReachesTheLights()
        {
            var guard = new StillPictureGuard();
            double now = Settle(guard);

            // Every fifth capture is wrong, as in the report.
            for (int i = 0; i < 40; i++, now += Frame)
            {
                double[] frame = i % 5 == 0 ? Flash() : Art();
                Assert.Equal(i % 5 == 0, guard.Filter(frame, now));
                Assert.Equal(Art(), frame);
            }
            Assert.Equal(8, guard.Flashes);
            Assert.Equal(8, guard.HeldFrames);
        }

        [Fact]
        public void AFlashOfTwoFramesIsHeldToo()
        {
            // A wrong colour-sampler point stays in the ring for two frames.
            var guard = new StillPictureGuard();
            double now = Settle(guard);
            for (int i = 0; i < StillPictureGuard.MaxFlashFrames; i++, now += Frame)
            {
                double[] frame = Flash();
                Assert.True(guard.Filter(frame, now));
                Assert.Equal(Art(), frame);
            }
            Assert.False(guard.Filter(Art(), now));
            Assert.Equal(1, guard.Flashes);
            Assert.Equal(2, guard.HeldFrames);
        }

        [Fact]
        public void ARealChangeIsFollowedAfterTheHeldFrames()
        {
            var guard = new StillPictureGuard();
            double now = Settle(guard);
            double[] film = Picture(0.1, 0.3, 0.7);

            for (int i = 0; i < StillPictureGuard.MaxFlashFrames; i++, now += Frame)
            {
                double[] held = (double[])film.Clone();
                Assert.True(guard.Filter(held, now));
                Assert.Equal(Art(), held);
            }
            double[] followed = (double[])film.Clone();
            Assert.False(guard.Filter(followed, now));
            Assert.Equal(film, followed);
            Assert.Equal(0, guard.Flashes);

            // The new picture has only just arrived, so the next change is not doubted.
            now += Frame;
            double[] next = Picture(0.7, 0.1, 0.1);
            Assert.False(guard.Filter(next, now));
            Assert.Equal(Picture(0.7, 0.1, 0.1), next);
        }

        [Fact]
        public void AMovingPictureIsNeverHeld()
        {
            var guard = new StillPictureGuard();
            double now = 100;
            for (int i = 0; i < 200; i++, now += Frame)
            {
                double level = 0.1 + 0.8 * (i % 7) / 7.0;
                double[] frame = Picture(level, 1 - level, 0.3);
                Assert.False(guard.Filter(frame, now));
                Assert.Equal(Picture(level, 1 - level, 0.3), frame);
            }
            Assert.Equal(0, guard.HeldFrames);
        }

        [Fact]
        public void ASlowFadeIsFollowedWithoutDelay()
        {
            var guard = new StillPictureGuard();
            double now = Settle(guard);
            // From the artwork down to black over ten seconds, evenly as displayed:
            // each step is well inside the tolerance.
            double[] art = Art();
            for (int i = 1; i <= 133; i++, now += Frame)
            {
                double k = 1 - i / 133.0;
                double[] frame = Picture(Colour.SrgbToLinear(Colour.LinearToSrgb(art[0]) * k),
                    Colour.SrgbToLinear(Colour.LinearToSrgb(art[1]) * k), Colour.SrgbToLinear(Colour.LinearToSrgb(art[2]) * k));
                Assert.False(guard.Filter(frame, now));
            }
            Assert.Equal(0, guard.HeldFrames);
            // The guard followed the fade, so black is now the still picture.
            double[] flash = Flash();
            Assert.True(guard.Filter(flash, now));
            Assert.Equal(Picture(0, 0, 0), flash);
        }

        [Fact]
        public void NoiseInsideTheToleranceDoesNotEndStillness()
        {
            var guard = new StillPictureGuard();
            double now = 100;
            // One 8-bit step either way on every component.
            for (int i = 0; i < 60; i++, now += Frame)
            {
                double srgb = (180 + (i % 3) - 1) / 255.0;
                double level = Colour.SrgbToLinear(srgb);
                Assert.False(guard.Filter(Picture(level, level, level), now));
            }
            Assert.True(guard.Filter(Flash(), now));
        }

        [Fact]
        public void AGapBetweenFramesStartsAgain()
        {
            // Sync off, the menu or standby: the first frame back is followed at once.
            var guard = new StillPictureGuard();
            double now = Settle(guard) + StillPictureGuard.RestartAfterSeconds + 1;
            double[] back = Picture(0.1, 0.3, 0.7);
            Assert.False(guard.Filter(back, now));
            Assert.Equal(Picture(0.1, 0.3, 0.7), back);
            // And needs its own two seconds before a change is doubted.
            Assert.False(guard.Filter(Flash(), now + Frame));

            guard = new StillPictureGuard();
            Settle(guard);
            guard.Restart();
            Assert.False(guard.Filter(Flash(), 200));
        }

        [Fact]
        public void ADifferentZoneCountStartsAgain()
        {
            var guard = new StillPictureGuard();
            double now = Settle(guard);
            Assert.False(guard.Filter(new double[12], now));
            Assert.Throws<ArgumentNullException>(() => guard.Filter(null, now));
            Assert.Throws<ArgumentException>(() => guard.Filter(new double[12], double.NaN));
        }
    }

    /// <summary>The guard as the shipped sampler applies it to a captured frame.</summary>
    [Collection(SamplerState.Name)]
    public class StillPictureCaptureTests
    {
        const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Static;
        const int W = 640, H = 360, Hc = 16, Vc = 9, Zones = (Hc + Vc) * 2;

        /// A grey NV12 frame, optionally with a deep blue block on the right edge.
        static void Fill(byte[] y, byte[] uv, bool flash)
        {
            for (int i = 0; i < y.Length; i++) y[i] = 180;
            for (int i = 0; i < uv.Length; i++) uv[i] = 128;
            if (!flash) return;
            for (int row = 120; row < 240; row++)
                for (int col = W - 80; col < W; col++)
                {
                    y[row * W + col] = 41;
                    int c = (row / 2) * W + (col / 2) * 2;
                    uv[c] = 240; uv[c + 1] = 110;
                }
        }

        static byte[] Build(bool flash, ColourPalette[] palettes)
        {
            var y = new byte[W * H];
            var uv = new byte[W * H / 2];
            Fill(y, uv, flash);
            return (byte[])typeof(Sampler).GetMethod("BuildFrame", Any).Invoke(null,
                new object[] { y, uv, W, H, 0, H, Hc, Vc, new byte[Zones * 3], palettes });
        }

        [Fact]
        public void ACapturedFlashOverAStillPictureLeavesColoursAndPalettesAlone()
        {
            FieldInfo clock = typeof(Sampler).GetField("_frameClock", Any);
            object realClock = clock.GetValue(null);
            double now = 500;
            clock.SetValue(null, (Func<double>)(() => now));
            try
            {
                typeof(Sampler).GetMethod("ResetTemporalState", Any).Invoke(null, new object[] { Zones });
                // Without stillness the flash is a picture like any other.
                byte[] still = Build(false, null);
                now += 0.075;
                byte[] early = Build(true, null);
                Assert.NotEqual(still, early);

                var stillPalettes = new ColourPalette[Zones];
                for (double until = now + 2.5; now < until; now += 0.075) still = Build(false, stillPalettes = new ColourPalette[Zones]);

                long before = Flashes();
                var palettes = new ColourPalette[Zones];
                byte[] held = Build(true, palettes);
                Assert.Equal(still, held);
                Assert.True(stillPalettes.SequenceEqual(palettes));

                now += 0.075;
                Assert.Equal(still, Build(false, new ColourPalette[Zones]));
                Assert.Equal(before + 1, Flashes());
                Assert.Contains("kept from the lights", Sampler.StillPictureReport);

                // A picture that stays different is followed on the third frame.
                now += 0.075;
                Assert.Equal(still, Build(true, null));
                now += 0.075;
                Assert.Equal(still, Build(true, null));
                now += 0.075;
                Assert.Equal(early, Build(true, null));
            }
            finally
            {
                clock.SetValue(null, realClock);
                typeof(Sampler).GetMethod("ResetTemporalState", Any).Invoke(null, new object[] { Zones });
            }
        }

        static long Flashes()
        {
            return ((StillPictureGuard)typeof(Sampler).GetField("_stillPicture", Any).GetValue(null)).Flashes;
        }
    }
}

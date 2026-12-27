using System;
using System.Reflection;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class ContentAreaHoldTests
    {
        const int Height = 360;

        static (int top, int bottom) Read(ContentAreaHold hold, int top, int bottom, double now, bool sharp = true, bool known = true)
        {
            hold.Apply(ref top, ref bottom, Height, known, sharp, now);
            return (top, bottom);
        }

        [Fact]
        public void TheFirstReadingIsUsedAtOnce()
        {
            var hold = new ContentAreaHold();
            Assert.Equal((45, 315), Read(hold, 45, 315, 0, sharp: false));
        }

        [Fact]
        public void ASharpReadingIsUsedFromItsSecondFrameAndASingleOddFrameNever()
        {
            var hold = new ContentAreaHold();
            Read(hold, 0, 360, 0);
            // One frame of bars, then the full picture again.
            Assert.Equal((0, 360), Read(hold, 45, 315, .03));
            Assert.Equal((0, 360), Read(hold, 0, 360, .06));
            // A film starts: its bars are used from the second frame.
            Assert.Equal((0, 360), Read(hold, 45, 315, .09));
            Assert.Equal((45, 315), Read(hold, 45, 315, .12));
            // And the full picture comes back as quickly.
            Assert.Equal((45, 315), Read(hold, 0, 360, .15));
            Assert.Equal((0, 360), Read(hold, 0, 360, .18));
        }

        [Fact]
        public void ASoftTopThatWandersNeverMovesTheArea()
        {
            // The account picker on a 2022 Frame: the top fades into black and
            // is read at a different row in almost every frame, 80 ms apart.
            var hold = new ContentAreaHold();
            Read(hold, 0, 360, 0);
            int[] tops = { 0, 52, 52, 10, 21, 21, 21, 0, 48, 10, 10, 52, 0, 0, 33 };
            for (int frame = 1; frame <= 600; frame++)
                Assert.Equal((0, 360), Read(hold, tops[frame % tops.Length], 360, frame * .08, sharp: false));
        }

        [Fact]
        public void TheReadingsRecordedOnThePickerNeverMoveTheArea()
        {
            // The top of the picture as read on a 2022 Frame over 17 seconds of
            // that screen, every one with a soft edge and the bottom at 360.
            int[] tops = { 11, 9, 17, 18, 11, 9, 12, 11, 8, 8, 8, 8, 17, 18, 8, 17, 20, 18, 13, 11, 8, 20, 14, 28, 8, 8, 26, 20, 26,
                11, 18, 17, 17, 11, 11, 8, 9, 11, 11, 13, 14, 12, 12, 18, 30, 10, 10, 20, 11, 14, 10, 10, 8, 8, 18, 14, 10, 10, 18,
                17, 17, 9, 18, 11, 11, 13, 11, 11, 24, 17, 10, 11, 11, 17, 18, 11, 11, 14, 18, 8, 9, 10, 10, 13, 18, 22, 10, 14, 18,
                29, 13, 5, 9, 10, 11, 10, 13, 17, 11, 10, 18, 14, 11, 10, 14, 18, 14, 8, 10, 18, 11, 11, 18, 11, 11, 20 };
            foreach (double step in new[] { .08, .2 })
            {
                var hold = new ContentAreaHold();
                Read(hold, 0, 360, 0);
                for (int frame = 0; frame < tops.Length * 4; frame++)
                    Assert.Equal((0, 360), Read(hold, tops[frame % tops.Length], 360, (frame + 1) * step, sharp: false));
            }
        }

        [Fact]
        public void ASoftReadingThatHoldsForASecondIsUsed()
        {
            var hold = new ContentAreaHold();
            Read(hold, 0, 360, 0);
            for (int frame = 1; frame <= 12; frame++)
                Assert.Equal((0, 360), Read(hold, 40, 360, frame * .08, sharp: false));
            // Within the tolerance of the reading that started the wait.
            Assert.Equal((40, 360), Read(hold, 42, 360, 14 * .08, sharp: false));
        }

        [Fact]
        public void AReadingCloseToTheAreaInUseChangesNothing()
        {
            var hold = new ContentAreaHold();
            Read(hold, 45, 315, 0);
            for (int frame = 1; frame <= 50; frame++)
                Assert.Equal((45, 315), Read(hold, 45 + frame % 4, 315 - frame % 3, frame * .03));
        }

        [Fact]
        public void AFrameWithNoLitRunKeepsTheAreaAndBeforeAnyReadingMeansTheFullPicture()
        {
            var hold = new ContentAreaHold();
            Assert.Equal((0, 360), Read(hold, 0, 360, 0, known: false));
            Read(hold, 45, 315, .03);
            // A fade to black inside a film with bars.
            for (int frame = 2; frame <= 20; frame++)
                Assert.Equal((45, 315), Read(hold, 0, 360, frame * .03, known: false));
        }

        [Fact]
        public void AfterAGapTheNextReadingIsUsedAtOnce()
        {
            var hold = new ContentAreaHold();
            Read(hold, 45, 315, 0);
            Assert.Equal((0, 360), Read(hold, 0, 360, 5, sharp: false));
            hold.Restart();
            Assert.Equal((60, 300), Read(hold, 60, 300, 5.03, sharp: false));
        }

    }

    /// The detection in the TV service, on frames like those it gets.
    [Collection(SamplerState.Name)]
    public class ContentAreaDetectionTests
    {
        const int Height = 360;
        const BindingFlags Any = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        static readonly Type Sampler = typeof(HueSyncProbe.LocalApi).Assembly.GetType("HueSyncProbe.Sampler");

        static (int top, int bottom) Area(byte[] y, double now)
        {
            Sampler.GetField("_frameClock", Any).SetValue(null, (Func<double>)(() => now));
            var arguments = new object[] { y, 640, Height, 0, 0 };
            Sampler.GetMethod("FindContentArea", Any).Invoke(null, arguments);
            return ((int)arguments[3], (int)arguments[4]);
        }

        static byte[] Frame(Func<int, int, int> luma)
        {
            var y = new byte[640 * Height];
            for (int row = 0; row < Height; row++)
                for (int column = 0; column < 640; column++) y[row * 640 + column] = (byte)luma(row, column);
            return y;
        }

        [Fact]
        public void AFadeIntoBlackWithASmallLogoIsReadAsTheFullPictureWhileAFilmKeepsItsBars()
        {
            Func<double> clock = (Func<double>)Sampler.GetField("_frameClock", Any).GetValue(null);
            try
            {
                ((ContentAreaHold)Sampler.GetField("_contentArea", Any).GetValue(null)).Restart();
                // A bright full picture, then the picker: lit from row 100 down, a
                // small logo on rows 52 to 63, and above it black that sits at the
                // threshold, lit from a different row in each frame.
                Assert.Equal((0, 360), Area(Frame((row, column) => 120), 0));
                var random = new Random(6);
                for (int frame = 1; frame <= 200; frame++)
                {
                    int from = random.Next(0, 60);
                    byte[] picker = Frame((row, column) => row >= 100 ? 90
                        : row >= 52 && row < 64 && column >= 280 && column < 360 ? 200
                        : row >= from ? 8 : 4);
                    Assert.Equal((0, 360), Area(picker, frame * .08));
                }
                // A film with bars is read by its second frame.
                byte[] film = Frame((row, column) => row >= 45 && row < 315 ? 110 : 2);
                Area(film, 16.1);
                Assert.Equal((45, 315), Area(film, 16.18));
                // And a dark scene in it, or a fade to black, keeps those bars.
                Assert.Equal((45, 315), Area(Frame((row, column) => row >= 80 && row < 300 ? 9 : 2), 16.26));
                Assert.Equal((45, 315), Area(Frame((row, column) => 1), 16.34));
            }
            finally { Sampler.GetField("_frameClock", Any).SetValue(null, clock); }
        }
    }
}

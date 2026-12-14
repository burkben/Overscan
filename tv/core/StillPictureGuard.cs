using System;
using System.Threading;

namespace TizenHueSync.Core
{
    /// <summary>
    /// Keeps brief wrong readings of a still picture away from the lights.
    ///
    /// On a Frame in Art Mode (Overscan issue 16) one light sat on the colour
    /// of the artwork and flashed deep blue for about a tenth of a second,
    /// two or three times a second, while the artwork did not change and held
    /// no such blue. That is one capture's worth of wrong colour at a time.
    /// Which source produced it on that TV is not known.
    ///
    /// The guard sits before temporal smoothing, on the zone colours of every
    /// frame from either source. Once the picture has not changed for
    /// <see cref="StillSeconds"/>, a frame that differs from it is replaced by
    /// the still picture, for at most <see cref="MaxFlashFrames"/> frames in a
    /// row. A picture that goes back to the still one was a flash and never
    /// reached the lights. One that keeps differing is a real change and is
    /// followed from the next frame.
    ///
    /// The cost is that the lights follow the first change after a still
    /// picture <see cref="MaxFlashFrames"/> frames late: leaving a pause, a
    /// menu or Art Mode. A moving picture never becomes still, so nothing
    /// changes for it. A drift that stays inside the tolerance from frame to
    /// frame is followed without delay; a faster fade out of a still picture
    /// starts those frames late like any other change.
    ///
    /// Filter runs on the capture thread. The counters may be read from another.
    /// </summary>
    public sealed class StillPictureGuard
    {
        /// <summary>How long the picture must be unchanged before a change is doubted.</summary>
        public const double StillSeconds = 2.0;
        /// <summary>
        /// Differing frames in a row that are held back. Two covers one bad
        /// full-frame capture and one bad colour-sampler point, which stays in
        /// the ring for the two frames between its reads.
        /// </summary>
        public const int MaxFlashFrames = 2;
        /// <summary>The largest per-component difference, in sRGB display units, that still counts as the same picture.</summary>
        public const double Tolerance = 0.02;
        /// <summary>A gap this long between frames (sync off, menu, standby) starts the guard again.</summary>
        public const double RestartAfterSeconds = 1.0;

        private double[] _still;
        private double _stillSince, _lastAt;
        private int _pending;
        private long _flashes, _heldFrames;

        /// <summary>Runs of differing frames that ended back on the still picture.</summary>
        public long Flashes { get { return Interlocked.Read(ref _flashes); } }
        /// <summary>Frames replaced by the still picture, whether or not the change turned out to be real.</summary>
        public long HeldFrames { get { return Interlocked.Read(ref _heldFrames); } }

        /// The capture thread may slow down only while readings agree. The
        /// first different frame restores normal pacing, even if filtered.
        public bool IsStill { get { return _still != null && _pending == 0 && _lastAt - _stillSince >= StillSeconds; } }

        /// <summary>Forgets the picture. The counters are kept.</summary>
        public void Restart() { _still = null; _pending = 0; }

        /// <summary>
        /// Takes one frame's zone colours in linear light, three values per
        /// zone. Returns true when it replaced them, in place, with the still
        /// picture.
        /// </summary>
        public bool Filter(double[] zones, double now)
        {
            if (zones == null) throw new ArgumentNullException(nameof(zones));
            if (double.IsNaN(now) || double.IsInfinity(now)) throw new ArgumentException("Invalid frame time.");
            bool restart = _still == null || _still.Length != zones.Length || now < _lastAt || now - _lastAt > RestartAfterSeconds;
            _lastAt = now;
            if (restart) { Follow(zones, now); return false; }

            if (Same(zones, _still))
            {
                if (_pending > 0) { Interlocked.Increment(ref _flashes); _pending = 0; }
                // Keep up with a drift too small to count as a change.
                Array.Copy(zones, _still, zones.Length);
                return false;
            }
            if (now - _stillSince >= StillSeconds && _pending < MaxFlashFrames)
            {
                _pending++;
                Interlocked.Increment(ref _heldFrames);
                Array.Copy(_still, zones, zones.Length);
                return true;
            }
            Follow(zones, now);
            return false;
        }

        private void Follow(double[] zones, double now)
        {
            if (_still == null || _still.Length != zones.Length) _still = new double[zones.Length];
            Array.Copy(zones, _still, zones.Length);
            _stillSince = now;
            _pending = 0;
        }

        private static bool Same(double[] a, double[] b)
        {
            for (int i = 0; i < a.Length; i++)
                if (Math.Abs(Colour.LinearToSrgb(a[i]) - Colour.LinearToSrgb(b[i])) > Tolerance) return false;
            return true;
        }
    }
}

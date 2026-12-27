using System;

namespace TizenHueSync.Core
{
    /// <summary>
    /// Keeps the picture area, the rows between letterbox bars, from following
    /// every frame's reading.
    ///
    /// The bars are found by row brightness: the first and last runs of lit
    /// rows. Where a picture fades into black without an edge, that reading has
    /// no stable answer. On an app's account picker (2022 Frame, 1.2.10) the top
    /// of the screen was black with a faint glow rising from the bottom, and the
    /// detected top moved between row 0 and row 50 of 360 from one frame to the
    /// next. The strip of picture read for the top edge moved with it, on and
    /// off a small logo, and the lights along the top stepped between the
    /// logo's colour and black several times a second.
    ///
    /// So a reading replaces the area in use only after it has repeated. One
    /// with a sharp edge, where the first rows of picture are clearly brighter
    /// than a bar, is taken after <see cref="SharpFrames"/> frames in a row:
    /// a film's bars, or a full picture, within a frame or two as before. One
    /// with a soft edge has to hold for <see cref="SoftSeconds"/>, and is not
    /// considered at all while it is within a twelfth of the height of the
    /// area in use: on that screen the readings kept to a band 30 rows deep,
    /// and often enough around one row for a second. A frame with no lit run
    /// on one side says nothing about the bars and changes nothing.
    ///
    /// Used on the capture thread only.
    /// </summary>
    public sealed class ContentAreaHold
    {
        /// <summary>Frames in a row a sharp-edged reading must repeat before it is used.</summary>
        public const int SharpFrames = 2;
        /// <summary>How long a soft-edged reading must repeat before it is used.</summary>
        public const double SoftSeconds = 1.0;
        /// <summary>A gap this long between frames (sync off, another source) starts again from the next reading.</summary>
        public const double RestartAfterSeconds = 1.0;

        private bool _has, _candidate;
        private int _top, _bottom, _candidateTop, _candidateBottom, _candidateFrames, _height;
        private double _candidateSince, _lastAt;

        /// <summary>Forgets the area. The next known reading is used at once.</summary>
        public void Restart() { _has = false; _candidate = false; }

        /// <summary>
        /// Takes one frame's reading and replaces it with the area to use.
        /// <paramref name="known"/> is false when either side had no lit run;
        /// <paramref name="sharp"/> says the picture's first and last rows are
        /// clearly brighter than a bar.
        /// </summary>
        public void Apply(ref int top, ref int bottom, int height, bool known, bool sharp, double now)
        {
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
            if (double.IsNaN(now) || double.IsInfinity(now)) throw new ArgumentException("Invalid frame time.");
            if (_has && (height != _height || now < _lastAt || now - _lastAt > RestartAfterSeconds)) Restart();
            _lastAt = now;
            _height = height;
            if (!known)
            {
                if (_has) { top = _top; bottom = _bottom; } else { top = 0; bottom = height; }
                return;
            }
            int tolerance = Math.Max(2, height / 120);
            if (!_has) { _has = true; _top = top; _bottom = bottom; _candidate = false; return; }
            // A soft edge near the area in use is the same area read less surely.
            int near = sharp ? tolerance : Math.Max(tolerance, height / 12);
            if (Math.Abs(top - _top) <= near && Math.Abs(bottom - _bottom) <= near) _candidate = false;
            else if (_candidate && Math.Abs(top - _candidateTop) <= tolerance && Math.Abs(bottom - _candidateBottom) <= tolerance)
            {
                _candidateFrames++;
                if (sharp ? _candidateFrames >= SharpFrames : now - _candidateSince >= SoftSeconds)
                { _top = _candidateTop; _bottom = _candidateBottom; _candidate = false; }
            }
            else
            {
                _candidate = true; _candidateTop = top; _candidateBottom = bottom;
                _candidateFrames = 1; _candidateSince = now;
            }
            top = _top; bottom = _bottom;
        }
    }
}

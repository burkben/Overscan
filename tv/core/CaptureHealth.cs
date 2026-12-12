using System;

namespace TizenHueSync.Core
{
    /// <summary>
    /// Whether the TV is giving the sampler a usable picture. The capture
    /// thread reports; the panel reply reads. Without this a missing vendor
    /// library or a withheld picture looked like sync that simply did nothing.
    /// </summary>
    public sealed class CaptureHealth
    {
        public const string Unavailable = "unavailable", Rejected = "rejected", Blank = "blank";
        /// <summary>Brief invalid runs are normal; only a sustained one is reported.</summary>
        public const double ReportAfterSeconds = 5;

        private readonly object _gate = new object();
        private readonly Func<bool> _menuOpen;
        private bool _unavailable;
        private double? _failingSince;
        private string _reason = "", _status = "";

        /// <param name="menuOpen">True while Overscan's own menu covers the program. Captures
        /// taken then show the menu, not the program, and must not clear or raise a report.</param>
        public CaptureHealth(Func<bool> menuOpen = null) { _menuOpen = menuOpen ?? (() => false); }

        /// <summary>"" while healthy, paused or not yet known.</summary>
        public string Status { get { lock (_gate) return _unavailable ? Unavailable : _status; } }

        /// <summary>The capture entry point could not be loaded at all.</summary>
        public void MarkUnavailable() { lock (_gate) { _unavailable = true; _failingSince = null; _status = ""; } }

        // A newly selected provider can be available even if the old one wasn't.
        public void Reset() { lock (_gate) { _unavailable = false; _failingSince = null; _reason = _status = ""; } }

        /// <summary>One capture call. Accepted but unpublished means every zone was unwritten.</summary>
        public void Attempt(bool accepted, bool published, double now)
        {
            if (double.IsNaN(now) || double.IsInfinity(now)) throw new ArgumentException("Invalid capture time.");
            bool menuOpen = _menuOpen();
            lock (_gate)
            {
                _unavailable = false;
                if (menuOpen)
                {
                    // Keep an existing report on screen; do not time a new one.
                    if (_status.Length == 0) _failingSince = null;
                    return;
                }
                if (published) { _failingSince = null; _reason = _status = ""; return; }
                if (!_failingSince.HasValue) _failingSince = now;
                _reason = accepted ? Blank : Rejected;
                if (now - _failingSince.Value >= ReportAfterSeconds) _status = _reason;
            }
        }

        /// <summary>Sync is off: no picture is expected, so nothing is failing.</summary>
        public void Paused() { lock (_gate) { _failingSince = null; _reason = _status = ""; } }

        /// <summary>Plain wording for Technical details; "" when healthy.</summary>
        public static string Describe(string status)
        {
            switch (status)
            {
                case Unavailable:
                    return "Screen capture is not available on this TV. Its firmware does not offer the capture "
                        + "interface Overscan uses, so the lights cannot follow the picture. Please report the TV model and Tizen version on GitHub.";
                case Rejected:
                    return "The TV is refusing screen capture for the current app or input, so the lights cannot follow it. Another app or input may work.";
                case Blank:
                    return "The TV is returning an empty picture for the current app or input. This can happen with protected video. Another app or input may work.";
                default: return "";
            }
        }
    }
}

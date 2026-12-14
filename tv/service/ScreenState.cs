using System;
using System.Threading;
using Tizen.Applications;
using Tizen.System;
using TizenHueSync.Core;

namespace HueSyncProbe
{
    /// <summary>
    /// Whether the TV's screen is on, from Tizen's display state. The local API
    /// refuses /v1/start while it is off. Where the TV doesn't report the
    /// state, it is "unknown" and nothing acts on it.
    /// </summary>
    static class ScreenState
    {
        public const string On = "on", Dim = "dim", Off = "off", Unknown = "unknown";

        public static string Current()
        {
            try { return Name(Display.State); }
            catch (Exception) { return Unknown; }
        }

        internal static string Name(DisplayState state)
        {
            switch (state)
            {
                case DisplayState.Normal: return On;
                case DisplayState.Dim: return Dim;
                case DisplayState.Off: return Off;
                default: return Unknown;
            }
        }
    }

    /// <summary>
    /// Only invoked for the opt-in TV source. Query the Frame's Art app
    /// alone. Running in the background is common during normal viewing.
    /// Firmware can hide system apps or use a different ID. Until this app
    /// has actually been seen, absence is an unknown reading.
    /// </summary>
    sealed class FrameArt
    {
        private const string ArtId = "org.tizen.art-app";
        private bool _seen;

        public bool? Current()
        {
            try
            {
                if (!ApplicationManager.IsRunning(ArtId)) return _seen ? false : (bool?)null;
                using (var app = new ApplicationRunningContext(ArtId))
                {
                    switch (app.State)
                    {
                        case ApplicationRunningContext.AppState.Foreground: _seen = true; return true;
                        case ApplicationRunningContext.AppState.Background:
                        case ApplicationRunningContext.AppState.Terminated: _seen = true; return false;
                    }
                }
            }
            catch (Exception) { /* the firmware may not expose this app */ }
            return null;
        }
    }

    /// <summary>
    /// Display callbacks only record the state and queue work. Never call the
    /// app manager, wait for a display read, or cancel a network session on
    /// Tizen's display callback thread. The periodic read covers missed events.
    /// </summary>
    sealed class ScreenWatch : IDisposable
    {
        private const int PollMs = 2000;
        private readonly Func<NativeSyncService> _sync;
        private readonly Action<string> _log;
        private readonly ISyncClock _clock;
        private readonly FrameArt _art = new FrameArt();
        private readonly object _gate = new object(), _applyGate = new object();
        private readonly Timer _poll;
        private volatile string _state = ScreenState.Unknown;
        private volatile bool _off, _events, _disposed;
        private bool _dim, _queued;
        private int _offs, _revision, _appliedOffs, _polling;
        private double _resumeCaptureAt;

        public bool Off { get { return _off; } }

        // Give the TV a moment to switch picture sources. This only gates
        // new native reads. It never sleeps the display or sender thread.
        public bool CanCapture
        {
            get { return !_disposed && !_off && _clock.Now >= Volatile.Read(ref _resumeCaptureAt); }
        }

        public ScreenWatch(Func<NativeSyncService> sync, Action<string> log, ISyncClock clock = null)
        {
            _sync = sync; _log = log; _clock = clock ?? MonotonicClock.Instance;
            try { Display.StateChanged += OnStateChanged; _events = true; }
            catch (Exception ex) { _log("Screen state events are unavailable (" + ex.GetType().Name + ")."); }
            Check();
            _poll = new Timer(_ => Poll(), null, PollMs, PollMs);
        }

        // Only this non-overlapping background poll may query the Art app.
        // A slow app manager must never hold a lock needed by display events,
        // menu requests, Stop or shutdown.
        internal void Poll()
        {
            if (_disposed || Interlocked.Exchange(ref _polling, 1) != 0) return;
            try
            {
                Check();
                int offs = Volatile.Read(ref _offs);
                var sync = _sync();
                if (!CanCapture || sync == null || sync.ArtModePolicy != ArtMode.Tv) return;
                bool? reading = _art.Current();
                lock (_applyGate)
                {
                    if (CanCapture && offs == Volatile.Read(ref _offs) && sync == _sync())
                        sync.ObserveArtMode(ArtMode.Tv, reading);
                }
            }
            catch (Exception ex) { _log("Could not read TV state (" + ex.GetType().Name + ")."); }
            finally { Volatile.Write(ref _polling, 0); }
        }

        public void Check()
        {
            if (_disposed) return;
            int revision = Volatile.Read(ref _revision);
            string state = ScreenState.Current(); // no lock across the native read
            lock (_gate)
            {
                if (_disposed) return;
                // An event or another check may have arrived during this read.
                if (revision == _revision) Record(state);
            }
            Apply(false);
        }

        private void OnStateChanged(object sender, DisplayStateChangedEventArgs e)
        {
            lock (_gate)
            {
                if (_disposed) return;
                Record(ScreenState.Name(e.State));
                if (_queued) return;
                _queued = true;
            }
            ThreadPool.QueueUserWorkItem(_ => Apply(true));
        }

        // Under _gate. An unknown reading leaves both power and dim state alone.
        private void Record(string state)
        {
            _revision++;
            _state = state;
            if (state == ScreenState.Unknown) return;
            bool off = state == ScreenState.Off;
            if (off && !_off) _offs++;
            if ((!off && _off) || (_dim && state == ScreenState.On))
                Volatile.Write(ref _resumeCaptureAt, _clock.Now + 1);
            _off = off;
            _dim = state == ScreenState.Dim;
        }

        private void Apply(bool queued)
        {
            lock (_applyGate)
            {
                bool off;
                int offs;
                lock (_gate)
                {
                    if (queued) _queued = false;
                    if (_disposed) return;
                    off = _off;
                    offs = _offs;
                }
                var sync = _sync();
                try
                {
                    // A quick off/on pair can arrive before the queued work.
                    // Preserve the off edge so wake policy and Art reports reset.
                    if (sync != null && !off && _appliedOffs != offs) sync.ScreenChanged(false);
                    sync?.ScreenChanged(!off);
                    _appliedOffs = offs;
                }
                catch (Exception ex) { _log("Could not apply the screen state (" + ex.GetType().Name + ")."); }
            }
        }

        /// <summary>Screen and artwork readings for Technical details → Power &amp; API.</summary>
        public string Report
        {
            get
            {
                string state = _state;
                var sync = _sync();
                string art = sync == null || sync.ArtModePolicy == ArtMode.KeepSyncing ? "" :
                    "\nArt Mode: " + sync.ArtStatus + " (" + sync.ArtModePolicy + (sync.ArtPaused ? ", paused" : "") + ")";
                if (state == ScreenState.Unknown) return "TV screen: state not reported" + art;
                int offs = Volatile.Read(ref _offs);
                return "TV screen: " + state + (offs == 0 ? "" : ", turned off " + offs + (offs == 1 ? " time" : " times") + " since the service started")
                    + (_events ? "" : " (checked every " + PollMs / 1000 + " s)") + art;
            }
        }

        public void Dispose()
        {
            lock (_gate) _disposed = true;
            _poll.Dispose();
            try { if (_events) Display.StateChanged -= OnStateChanged; }
            catch (Exception) { /* the service is ending */ }
        }
    }
}

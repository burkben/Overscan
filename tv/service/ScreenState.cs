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
    /// Tells the service when the screen turns off or comes back, so it can
    /// release the lights in standby. Tizen's change event is the fast path;
    /// the state is also read every few seconds and on each menu request,
    /// because the event has not been confirmed on every TV. An unknown
    /// reading preserves the last known power state.
    /// </summary>
    sealed class ScreenWatch : IDisposable
    {
        private const int PollMs = 2000;
        private readonly Func<NativeSyncService> _sync;
        private readonly FrameArt _art = new FrameArt();
        private readonly Action<string> _log;
        private readonly object _gate = new object();
        private readonly Timer _poll;
        private volatile string _state = ScreenState.Unknown;
        private volatile bool _off, _events;
        private int _offs;

        /// <summary>The screen is known to be off.</summary>
        public bool Off { get { return _off; } }

        public ScreenWatch(Func<NativeSyncService> sync, Action<string> log)
        {
            _sync = sync; _log = log;
            Check();
            try { Display.StateChanged += OnStateChanged; _events = true; }
            catch (Exception ex) { _log("Screen state events are unavailable (" + ex.GetType().Name + ")."); }
            _poll = new Timer(_ => Check(), null, PollMs, PollMs);
        }

        /// <summary>Reads the state now. Safe from any thread.</summary>
        public void Check() { lock (_gate) Observe(ScreenState.Current()); }

        public void SetArtModePolicy(NativeSyncService sync, string policy)
        {
            lock (_gate)
            {
                sync.SetArtModePolicy(policy, policy == ArtMode.Tv && !_off ? _art.Current() : null);
            }
        }

        private void OnStateChanged(object sender, DisplayStateChangedEventArgs e)
        { lock (_gate) Observe(ScreenState.Name(e.State)); }

        private void Observe(string state)
        {
            // Called under _gate. A new runtime also needs the current state,
            // even when the last event came in before it was constructed.
            _state = state;
            if (state != ScreenState.Unknown && (state == ScreenState.Off) != _off)
            {
                _off = state == ScreenState.Off;
                if (_off) _offs++;
            }
            var sync = _sync();
            if (sync == null) return;
            try
            {
                bool watch = !_off && sync.ArtModePolicy == ArtMode.Tv;
                bool? active = watch ? _art.Current() : null;
                sync.ScreenChanged(!_off, active);
                if (watch) sync.ObserveArtMode(ArtMode.Tv, active);
            }
            catch (Exception ex) { _log("Could not apply the screen state (" + ex.GetType().Name + ")."); }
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
            _poll.Dispose();
            try { if (_events) Display.StateChanged -= OnStateChanged; }
            catch (Exception) { /* the service is ending */ }
        }
    }
}

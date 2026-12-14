using System;
using System.Threading;
using Tizen.System;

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
    /// Tells the service when the screen turns off or comes back, so it can
    /// release the lights in standby. Tizen's change event is the fast path;
    /// the state is also read every few seconds and on each menu request,
    /// because the event has not been confirmed on every TV. An unknown
    /// state changes nothing: sync then keeps running while the TV is off.
    /// </summary>
    sealed class ScreenWatch : IDisposable
    {
        private const int PollMs = 5000;
        private readonly Action<bool> _changed;
        private readonly Action<string> _log;
        private readonly object _gate = new object();
        private readonly Timer _poll;
        private volatile string _state = ScreenState.Unknown;
        private volatile bool _off, _events;
        private int _offs;

        /// <summary>The screen is known to be off.</summary>
        public bool Off { get { return _off; } }

        public ScreenWatch(Action<bool> changed, Action<string> log)
        {
            _changed = changed; _log = log;
            Check();
            try { Display.StateChanged += OnStateChanged; _events = true; }
            catch (Exception ex) { _log("Screen state events are unavailable (" + ex.GetType().Name + ")."); }
            _poll = new Timer(_ => Check(), null, PollMs, PollMs);
        }

        /// <summary>Reads the state now. Safe from any thread.</summary>
        public void Check() { Observe(ScreenState.Current()); }

        private void OnStateChanged(object sender, DisplayStateChangedEventArgs e)
        { Observe(ScreenState.Name(e.State)); }

        private void Observe(string state)
        {
            // One lock orders the event against the poll, so an older reading
            // can never be delivered after a newer one.
            lock (_gate)
            {
                _state = state;
                if (state == ScreenState.Unknown) return;
                bool off = state == ScreenState.Off;
                if (off == _off) return;
                _off = off;
                if (off) _offs++;
                try { _changed(!off); }
                catch (Exception ex) { _log("Could not apply the screen state (" + ex.GetType().Name + ")."); }
            }
        }

        /// <summary>One line for Technical details → Timings.</summary>
        public string Report
        {
            get
            {
                string state = _state;
                if (state == ScreenState.Unknown)
                    return "TV screen: state not reported, so the lights are not released when the TV turns off";
                int offs = Volatile.Read(ref _offs);
                return "TV screen: " + state + (offs == 0 ? "" : ", turned off " + offs + (offs == 1 ? " time" : " times") + " since the service started")
                    + (_events ? "" : " (no change events; checked every " + PollMs / 1000 + " s)");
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

using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using Tizen.Applications;
using TizenHueSync.Core;
using TizenHueSync.Panel;

namespace HueSyncProbe
{
    /// <summary>Capture and Hue streaming share this process; no host is needed.</summary>
    class ServiceApp : ServiceApplication
    {
        private const string UiAppId = "org.tizenhuesync.tv.ui";
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private volatile NativeRuntime _runtime;
        private PairingController _pairing;
        private PhoneControlServer _phone;
        private string _phoneReport = "";
        private readonly object _runtimeGate = new object();
        private NativeSyncService Sync { get { return _runtime?.Sync; } }
        private string _startupError = "";
        private volatile string _lastStats = "";
        private static readonly Stopwatch StartupWatch = new Stopwatch();
        private volatile string _loadTiming = "";
        private int _areaRefresh;
        private const string UpdateKey = "huesync.update.v1";
        // Whether a newer release is out; see UpdateCheck. Asked only while the menu is open.
        private readonly UpdateCheck _updates = new UpdateCheck(
            () => Preference.Contains(UpdateKey) ? Preference.Get<string>(UpdateKey) : null,
            value => Preference.Set(UpdateKey, value));

        protected override void OnCreate()
        {
            base.OnCreate();
            Log("Native Hue service " + PanelProtocol.Version + ": loading settings.");
#if CAPTURE_MEASUREMENT
            Log(CaptureMeasurement.Label + ": diagnostic capture accounting is compiled in. Not a release build.");
#endif
            string stage = "creating settings store";
            try
            {
                stage = "starting on-TV setup";
                _pairing = new PairingController(new PreferenceConfiguration().Store,
                    new HuePairingNetwork(), StartRuntime, StopRuntime);
                _loadTiming = "Service load " + StartupWatch.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + "s";
                Log("Startup " + _loadTiming);
            }
            catch (ConfigurationException ex) { _startupError = ex.Message; Log(_startupError); }
            catch (Exception ex)
            {
                _startupError = StartupDiagnostics.Describe(ex, stage,
                    AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName()).ToArray());
                Log(_startupError);
            }
            try
            {
                _phone = new PhoneControlServer(PhoneControl);
                _phone.Start();
                _phoneReport = "Phone control: http://<TV-IP>:" + _phone.Port + "/";
                Log(_phoneReport);
            }
            catch (System.Net.Sockets.SocketException error)
            {
                _phone?.Dispose(); _phone = null;
                _phoneReport = "Phone control unavailable: " + error.SocketErrorCode;
                Log(_phoneReport);
            }
        }

        private PhoneControlState PhoneControl(PhoneControlChange change)
        {
            lock (_runtimeGate)
            {
                var display = Tizen.System.Display.State;
                if (_stop.IsCancellationRequested
                    || display != Tizen.System.DisplayState.Normal && display != Tizen.System.DisplayState.Dim)
                    return new PhoneControlState(false, null, false, "Turn on the TV to control sync.", "");
                var setup = _pairing?.Status;
                var sync = Sync;
                if (setup == null || !_pairing.AllowsControls(setup.Context) || sync == null)
                    return new PhoneControlState(false, null, false, "Finish setup in Overscan on the TV, then try again.", "");
                if (change != null)
                {
                    if (change.Brightness != null) sync.SetBrightness(change.Brightness);
                    if (change.ColourMode != null) sync.SetColourMode(change.ColourMode);
                    if (change.ResponseMode != null) sync.SetResponseMode(change.ResponseMode);
                    if (change.Enabled.HasValue) sync.SetEnabled(change.Enabled.Value);
                }
                bool holding = sync.Control.HoldUntil > MonotonicClock.Instance.Now;
                string message = !string.IsNullOrEmpty(sync.Error) ? sync.Error
                    : !sync.Control.Enabled ? sync.State == "off"
                        ? "Sync is stopped. Your choices are saved for the next session."
                        : "Sync is stopping and releasing the lights."
                    : holding ? "Close Overscan on the TV to resume picture sync."
                    : sync.State != "streaming" ? "Sync is enabled and waiting to send colors."
                    : "";
                return new PhoneControlState(true, sync.Control.Brightness, sync.Control.Enabled, message, sync.SettingsWarning,
                    sync.Control.ColourMode, sync.Control.ResponseMode,
                    sync.Control.Enabled && sync.State == "streaming" && sync.Receiving && !holding);
            }
        }

        private void Log(string message)
        {
            if (message.StartsWith("sent=", StringComparison.Ordinal)) _lastStats = message;
            Tizen.Log.Info("TizenHueSync", message);
        }

        protected override void OnAppControlReceived(AppControlReceivedEventArgs e)
        {
            base.OnAppControlReceived(e);
            ReceivedAppControl request = e.ReceivedAppControl;
            // AppControl belongs to the bundled panel. The phone listener
            // has a separate path into the same native sync controls.
            string error = "";
            try
            {
                if (request.CallerApplicationId != UiAppId)
                    error = "The Hue service did not recognize its control panel. Restart the TV and reopen Overscan.";
                else
                {
                    // The menu is open: look for a newer release, at most once a day, in the background.
                    _updates.CheckIfDue(_stop.Token);
                    request.ExtraData.TryGet("setup_context", out string context);
                    if (_pairing != null && context == _pairing.Status.Context)
                    {
                        if (request.ExtraData.TryGet("setup_cancel", out string cancel) && cancel == "true") _pairing.Cancel();
                        if (request.ExtraData.TryGet("setup_action", out string action))
                        {
                            request.ExtraData.TryGet("setup_request", out string id);
                            request.ExtraData.TryGet("setup_value", out string value);
                            _pairing.Request(id, context, action, value);
                        }
                        // Old Room/Start packets cannot cross a reset or execute
                        // while a reset worker is releasing the previous bridge.
                        if (_pairing.AllowsControls(context))
                        {
                            var sync = Sync;
                            if (request.ExtraData.TryGet("hold_seconds", out string hold)
                                && double.TryParse(hold, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
                                sync?.Hold(seconds);
                            if (request.ExtraData.TryGet("enabled", out string enabled))
                            {
                                if (enabled != "true" && enabled != "false") throw new ArgumentException();
                                sync?.SetEnabled(enabled == "true");
                            }
                            if (request.ExtraData.TryGet("colour_mode", out string mode)) sync?.SetColourMode(mode);
                            if (request.ExtraData.TryGet("response_mode", out string response)) sync?.SetResponseMode(response);
                            if (request.ExtraData.TryGet("brightness", out string brightness)) sync?.SetBrightness(brightness);
                            // Sent only while the menu's brightness picker is open. A request
                            // without it, including the close request, ends the preview.
                            request.ExtraData.TryGet("brightness_preview", out string preview);
                            sync?.PreviewBrightness(string.IsNullOrEmpty(preview) ? null : preview);
                            if (request.ExtraData.TryGet("areas_refresh", out string refresh) && refresh == "true") RefreshAreas();
                            if (request.ExtraData.TryGet("area_id", out string area)) sync?.SelectArea(area);
                        }
                    }
                }
            }
            catch (ConfigurationException ex) { error = ex.Message; }
            catch (Exception ex)
            {
                error = "Could not apply the control request (" + ex.GetType().Name + ").";
                Log(error);
            }
            // Reply once. A transport failure must not throw out of the Tizen
            // event handler or recursively retry the same broken reply.
            try { Reply(request, error); }
            catch (Exception ex) { Log("Could not reply to the panel (" + ex.GetType().Name + ")."); }
        }

        private void Reply(ReceivedAppControl request, string error)
        {
            if (!request.IsReplyRequest) return;
            var reply = new AppControl();
            var setup = _pairing?.Status;
            var runtime = _runtime;
            var sync = runtime?.Sync;
            string effectiveError = error != "" ? error : _startupError != "" ? _startupError : sync?.Error;
            string sampler = Sampler.SamplerReport, edge = Sampler.CaptureEdgeReport;
            PanelProtocol.WriteStatus((key, value) => reply.ExtraData.Add(key, value),
                sync != null && sync.Control.Enabled, sync != null && sync.Receiving,
                error != "" || _startupError != "" ? "error" : sync?.State ?? "setup", sync?.AreaName,
                _lastStats, sync?.SettingsWarning, effectiveError,
                _loadTiming + (runtime == null ? "" : "; " + runtime.CaptureTiming)
                    + (string.IsNullOrEmpty(sync?.StartupReport) ? "" : "\n" + sync.StartupReport)
                    + (edge.Length == 0 ? "" : "\n" + edge)
                    + (sampler.Length == 0 ? "" : "\n" + sampler)
                    + "\n" + _updates.Report(PanelProtocol.Version)
                    + "\n" + _phoneReport, sync?.ShutdownReport,
                sync?.Control.ColourMode, sync?.AreaId, sync?.AreasJson, sync?.AreasError,
                Volatile.Read(ref _areaRefresh) != 0, sync?.Control.ResponseMode
#if CAPTURE_MEASUREMENT
                , capture: runtime?.CaptureReport
#endif
                , lightColours: sync?.LightColours, captureProblem: runtime?.CaptureHealth.Status,
                brightness: sync?.Control.Brightness, updateVersion: _updates.NewerThan(PanelProtocol.Version));
            if (setup != null)
                PanelProtocol.WriteSetup((key, value) => reply.ExtraData.Add(key, value), setup);
            request.ReplyToLaunchRequest(reply, AppControlReplyResult.Succeeded);
        }

        private void StartRuntime(SyncConfiguration configuration, Action<SyncConfiguration> save)
        {
            lock (_runtimeGate)
            {
                _stop.Token.ThrowIfCancellationRequested();
                if (_runtime != null) throw new ConfigurationException("The previous sync is still stopping. Try reset again.");
                _lastStats = "";
                _runtime = new NativeRuntime(configuration, save, Log);
            }
        }

        private bool StopRuntime()
        {
            lock (_runtimeGate)
            {
                if (_runtime == null) return true;
                if (!_runtime.Stop()) return false;
                _runtime = null; _lastStats = "";
                return true;
            }
        }

        private void RefreshAreas()
        {
            var runtime = _runtime;
            if (runtime == null || Interlocked.CompareExchange(ref _areaRefresh, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { runtime.Sync.RefreshAreas(runtime.Token); }
                finally { Interlocked.Exchange(ref _areaRefresh, 0); }
            });
        }

        protected override void OnTerminate()
        {
            _phone?.Dispose();
            _stop.Cancel(); _pairing?.Cancel();
            lock (_runtimeGate) _runtime?.Stop(false);
            base.OnTerminate();
        }

        static void Main(string[] args) { StartupWatch.Start(); new ServiceApp().Run(args); }
    }
}

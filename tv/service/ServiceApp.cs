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
        private readonly object _runtimeGate = new object();
        private NativeSyncService Sync { get { return _runtime?.Sync; } }
        private string _startupError = "";
        private volatile string _lastStats = "";
        private static readonly Stopwatch StartupWatch = new Stopwatch();
        private volatile string _loadTiming = "";
        private int _areaRefresh;
        private string _guardReset = "";

        protected override void OnCreate()
        {
            base.OnCreate();
            // Before PairingController starts the runtime and its capture thread.
            // The service starts at boot (on-boot in the manifest) or when the menu
            // opens it, so this runs on both.
            var outcome = SamplerGuard.Outcome.NothingToClear; string step = null; Exception failure = null;
            try { outcome = SamplerGuard.ResetOncePerBoot(out step); }
            catch (Exception ex) { failure = ex; }
            _guardReset = SamplerGuard.Describe(outcome, step, failure);
            Log(_guardReset + ".");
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
            // Only the bundled panel controls the stream. No LAN control
            // endpoint and no credential-bearing AppControl messages exist.
            string error = "";
            try
            {
                if (request.CallerApplicationId != UiAppId)
                    error = "The Hue service did not recognize its control panel. Restart the TV and reopen Overscan.";
                else
                {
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
            string sampler = Sampler.SamplerReport;
            sampler = _guardReset + (sampler.Length == 0 ? "" : "\n" + sampler);
            PanelProtocol.WriteStatus((key, value) => reply.ExtraData.Add(key, value),
                sync != null && sync.Control.Enabled, sync != null && sync.Receiving,
                error != "" || _startupError != "" ? "error" : sync?.State ?? "setup", sync?.AreaName,
                _lastStats, sync?.SettingsWarning, effectiveError,
                _loadTiming + (runtime == null ? "" : "; " + runtime.CaptureTiming)
                    + (string.IsNullOrEmpty(sync?.StartupReport) ? "" : "\n" + sync.StartupReport)
                    + (sampler.Length == 0 ? "" : "\n" + sampler), sync?.ShutdownReport,
                sync?.Control.ColourMode, sync?.AreaId, sync?.AreasJson, sync?.AreasError,
                Volatile.Read(ref _areaRefresh) != 0, sync?.Control.ResponseMode
#if CAPTURE_MEASUREMENT
                , capture: runtime?.CaptureReport
#endif
                , lightColours: sync?.LightColours, captureProblem: runtime?.CaptureHealth.Status);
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
            _stop.Cancel(); _pairing?.Cancel();
            lock (_runtimeGate) _runtime?.Stop(false);
            base.OnTerminate();
        }

        static void Main(string[] args) { StartupWatch.Start(); new ServiceApp().Run(args); }
    }
}

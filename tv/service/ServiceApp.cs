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
        private ScreenWatch _screen;
        private readonly object _runtimeGate = new object();
        private NativeSyncService Sync { get { return _runtime?.Sync; } }
        private string _startupError = "";
        private volatile string _lastStats = "";
        private static readonly Stopwatch StartupWatch = new Stopwatch();
        private volatile string _loadTiming = "";
        private int _areaRefresh;
        private const string ApiClientsKey = "huesync.api.clients.v2";
        private LocalApi _api;
        private ApiAccess _apiAccess;
        private string _apiAddress, _apiForgotten;
        private LaunchRecord _launches;
        private string _guardReset = "";
        private string _boot;
        private const string UpdateKey = "huesync.update.v1";
        // Whether a newer release is out; see UpdateCheck. Asked only while the menu is open.
        private readonly UpdateCheck _updates = new UpdateCheck(
            () => Preference.Contains(UpdateKey) ? Preference.Get<string>(UpdateKey) : null,
            value => Preference.Set(UpdateKey, value));

        protected override void OnCreate()
        {
            base.OnCreate();
            // Before PairingController starts the runtime and its capture thread.
            // The service starts at boot (on-boot in the manifest) or when the menu
            // opens it, so this runs on both.
            _boot = LaunchRecord.CurrentBoot();
            var outcome = SamplerGuard.Outcome.NothingToClear; string step = null; Exception failure = null;
            try { outcome = SamplerGuard.ResetOncePerBoot(_boot, out step); }
            catch (Exception ex) { failure = ex; }
            _guardReset = SamplerGuard.Describe(outcome, step, failure);
            Log(_guardReset + ".");
            double? uptime = LaunchRecord.ReadSystemUptime();
            _launches = new LaunchRecord(UiAppId, uptime - StartupWatch.Elapsed.TotalSeconds);
            Log("Native Hue service " + PanelProtocol.Version + ": loading settings.");
#if CAPTURE_MEASUREMENT
            Log(CaptureMeasurement.Label + ": diagnostic capture accounting is compiled in. Not a release build.");
#endif
            string stage = "creating settings store";
            try
            {
                stage = "watching the screen state";
                // Before the runtime exists: StartRuntime reads the first state.
                _screen = new ScreenWatch(on => Sync?.ScreenChanged(on), Log);
                stage = "starting on-TV setup";
                // Sync left on in an earlier boot is held off, so a TV doesn't light
                // the room on its own at power-on; the first launch request decides
                // whether it resumes. Sync turned on in this boot stays on when the
                // service starts again (auto-restart after a crash).
                _pairing = new PairingController(new PreferenceConfiguration().Store,
                    new HuePairingNetwork(), StartRuntime, StopRuntime,
                    startOff: !LaunchRecord.SyncWasActiveIn(_boot));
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
            // The local API: unauthenticated GET /status; /start and /stop need a
            // key that a device gets from /register with the code the menu shows.
            // The port opens only once a device is registered, or while the menu
            // shows a code.
            _apiAccess = new ApiAccess(() => Preference.Contains(ApiClientsKey) ? Preference.Get<string>(ApiClientsKey) : null,
                value => Preference.Set(ApiClientsKey, value));
            _api = new LocalApi(LocalApi.DefaultPort, _apiAccess, StatusJson, SetSyncFromApi, Log);
            _api.Refresh();
        }

        private string StatusJson()
        {
            var sync = _runtime?.Sync;
            string state = _startupError != "" ? "error" : sync?.State ?? "setup";
            return "{\"app\":\"Overscan\",\"version\":" + LocalApi.Json(PanelProtocol.Version)
                + ",\"state\":" + LocalApi.Json(state)
                + ",\"enabled\":" + LocalApi.Json(sync != null && sync.Control.Enabled)
                + ",\"receiving\":" + LocalApi.Json(sync != null && sync.Receiving)
                + ",\"area\":" + LocalApi.Json(sync?.AreaName)
                + ",\"screen\":" + LocalApi.Json(ScreenState.Current())
                + ",\"service_uptime_seconds\":" + ((long)StartupWatch.Elapsed.TotalSeconds).ToString(CultureInfo.InvariantCulture)
                + "}";
        }

        /// <summary>
        /// /start and /stop, after the API key was checked. Same conditions as the
        /// menu's Start: setup finished, a room chosen and capture available.
        /// /start also needs the screen on; stopping is always allowed.
        /// Returns null, or why sync was not changed. Runs on the API thread.
        /// </summary>
        private string SetSyncFromApi(bool enabled)
        {
            var pairing = _pairing;
            var runtime = _runtime;
            var sync = runtime?.Sync;
            if (pairing == null || sync == null || !pairing.AllowsControls(pairing.Status.Context))
                return "Overscan is not set up on this TV yet; open it on the TV";
            if (enabled && string.IsNullOrEmpty(sync.AreaId)) return "choose a room in Overscan on the TV first";
            if (enabled && runtime.CaptureHealth.Status == CaptureHealth.Unavailable) return "this TV doesn't let Overscan read the screen";
            if (enabled && ScreenState.Current() == ScreenState.Off) return "the TV screen is off";
            sync.SetEnabled(enabled);
            return null;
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
            try { _launches?.Record(request.Operation, request.Uri, request.CallerApplicationId); }
            catch (Exception ex) { Log("Could not record the launch (" + ex.GetType().Name + ")."); }
            // Only the bundled panel and API keys it let a device register control
            // the stream. No credential-bearing AppControl messages exist.
            string error = "";
            try
            {
                // Sync held off at service start resumes only when the menu started
                // the service. A start by the system (at boot) leaves it off.
                if (_pairing != null && _pairing.TakeHeldOff())
                {
                    bool menu = request.CallerApplicationId == UiAppId;
                    if (menu) Sync?.SetEnabled(true);
                    Log("Sync was left on in an earlier boot; " + (menu ? "resumed: the menu started the service." : "kept off: the service was not started by the menu."));
                }
                if (request.CallerApplicationId != UiAppId)
                    error = "The Hue service did not recognize its control panel. Restart the TV and reopen Overscan.";
                else
                {
                    // The TV is up: the color sampler may load before sync is on.
                    Sampler.MenuOpened();
                    // The pairing code exists only while the menu shows it.
                    if (request.ExtraData.TryGet("api_pairing", out string pairing))
                    {
                        if (pairing == "open") { _apiAccess?.OpenPairing(); _apiAddress = LocalApi.LocalAddress(); }
                        else _apiAccess?.ClosePairing();
                    }
                    // Forget devices. The menu repeats the request until a reply arrives;
                    // its ID keeps a repeat from removing a device that registered since.
                    if (request.ExtraData.TryGet("api_forget", out string forget) && forget.Length > 0
                        && forget != _apiForgotten && _apiAccess != null)
                    {
                        if (!_apiAccess.ForgetAll()) throw new ConfigurationException("The registered devices could not be forgotten. Try again.");
                        _apiForgotten = forget;
                        Log("API: forgot all registered devices.");
                    }
                    // Open or close the port to match.
                    _api?.Refresh();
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
                            // A menu request with the screen on ends a standby left
                            // from the last time the TV was off. Read the state now:
                            // the menu can open before the next periodic check.
                            _screen?.Check();
                            sync?.MenuOpened();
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
                            if (request.ExtraData.TryGet("alternative_video_capture", out string video) && sync != null)
                            {
                                if (video != "true" && video != "false") throw new ArgumentException();
                                // The switch is offered only where standard screen capture did
                                // not load. Elsewhere it changes nothing, and a real capture
                                // report must not be cleared by it.
                                if (Sampler.ScreenCaptureMissing && sync.AlternativeVideoCapture != (video == "true"))
                                {
                                    // Turning it on by hand allows a reader that once ended
                                    // the service one more guarded attempt.
                                    if (video == "true") Sampler.RearmVideoReader();
                                    sync.SetAlternativeVideoCapture(video == "true");
                                    _runtime?.CaptureHealth.Reset();
                                }
                            }
                            if (request.ExtraData.TryGet("brightness", out string brightness)) sync?.SetBrightness(brightness);
                            if (request.ExtraData.TryGet("resume_on_wake", out string wake))
                            {
                                if (wake != "true" && wake != "false") throw new ArgumentException();
                                sync?.SetResumeOnWake(wake == "true");
                            }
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
            string sampler = Sampler.SamplerReport, edge = Sampler.CaptureEdgeReport, still = Sampler.StillPictureReport;
            sampler = _guardReset + (sampler.Length == 0 ? "" : "\n" + sampler);
            if (_api != null)
                sampler = _api.Report + (_launches == null ? "" : "\nLaunch: " + _launches.Summary)
                    + (sampler.Length == 0 ? "" : "\n" + sampler);
            // Without this key the menu does not show the switch.
            bool captureChoice = sync != null && Sampler.ScreenCaptureMissing;
            if (captureChoice) reply.ExtraData.Add("alternative_video_capture", sync.AlternativeVideoCapture ? "true" : "false");
            string videoGuard = Sampler.VideoGuardReport;
            string source = Sampler.SourceReport(sync?.Control.Enabled == true, sync?.Receiving == true,
                sync != null && sync.Control.HoldUntil > MonotonicClock.Instance.Now);
            PanelProtocol.WriteStatus((key, value) => reply.ExtraData.Add(key, value),
                sync != null && sync.Control.Enabled, sync != null && sync.Receiving,
                error != "" || _startupError != "" ? "error" : sync?.State ?? "setup", sync?.AreaName,
                _lastStats, sync?.SettingsWarning, effectiveError,
                source + (captureChoice ? "\nAlternative video capture: " + (sync.AlternativeVideoCapture ? "on" : "off") : "")
                    + (captureChoice && videoGuard.Length > 0 ? "\n" + videoGuard : "")
                    + "\n" + _loadTiming + (runtime == null ? "" : "; " + runtime.CaptureTiming)
                    + (string.IsNullOrEmpty(sync?.StartupReport) ? "" : "\n" + sync.StartupReport)
                    + (edge.Length == 0 ? "" : "\n" + edge)
                    + (sampler.Length == 0 ? "" : "\n" + sampler)
                    + (still.Length == 0 ? "" : "\n" + still)
                    + (_screen == null ? "" : "\n" + _screen.Report)
                    + "\n" + _updates.Report(PanelProtocol.Version), sync?.ShutdownReport,
                sync?.Control.ColourMode, sync?.AreaId, sync?.AreasJson, sync?.AreasError,
                Volatile.Read(ref _areaRefresh) != 0, sync?.Control.ResponseMode
#if CAPTURE_MEASUREMENT
                , capture: runtime?.CaptureReport
#endif
                , lightColours: sync?.LightColours, captureProblem: runtime?.CaptureHealth.Status,
                brightness: sync?.Control.Brightness, updateVersion: _updates.NewerThan(PanelProtocol.Version),
                resumeOnWake: sync == null ? null : sync.ResumeOnWake ? "true" : "false");
            if (setup != null)
                PanelProtocol.WriteSetup((key, value) => reply.ExtraData.Add(key, value), setup);
            if (_apiAccess != null)
                PanelProtocol.WriteApi((key, value) => reply.ExtraData.Add(key, value), _apiAccess.Code,
                    _apiAddress, LocalApi.DefaultPort, _apiAccess.LastRegistered, _apiAccess.ClientCount);
            request.ReplyToLaunchRequest(reply, AppControlReplyResult.Succeeded);
        }

        private void StartRuntime(SyncConfiguration configuration, Action<SyncConfiguration> save)
        {
            lock (_runtimeGate)
            {
                _stop.Token.ThrowIfCancellationRequested();
                if (_runtime != null) throw new ConfigurationException("The previous sync is still stopping. Try reset again.");
                _lastStats = "";
                // Each save with sync active notes this boot; see LaunchRecord.SyncWasActiveIn.
                _runtime = new NativeRuntime(configuration, config =>
                {
                    save(config);
                    if (config.Output.Enabled) LaunchRecord.SyncActiveIn(_boot);
                }, Log);
                // A runtime created while the screen is off starts released.
                if (_screen != null && _screen.Off) _runtime.Sync.ScreenChanged(false);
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
            _stop.Cancel(); _pairing?.Cancel(); _screen?.Dispose();
            _api?.Dispose();
            lock (_runtimeGate) _runtime?.Stop(false);
            base.OnTerminate();
        }

        static void Main(string[] args) { StartupWatch.Start(); new ServiceApp().Run(args); }
    }
}

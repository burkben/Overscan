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
        // Serialize remote changes with the menu's command-and-reply pair.
        // Otherwise a later remote change can land between applying a TV
        // choice and acknowledging it, causing the menu to retry that choice.
        private readonly object _controlsGate = new object();
        private NativeSyncService Sync { get { return _runtime?.Sync; } }
        private string _startupError = "";
        private volatile string _lastStats = "";
        private static readonly Stopwatch StartupWatch = new Stopwatch();
        private volatile string _loadTiming = "";
        private const string ApiClientsKey = "huesync.api.clients.v2";
        private LocalApi _api;
        private ApiAccess _apiAccess;
        private string _apiAddress, _apiForgotten;
        private LaunchRecord _launches;
        private string _startupPower = "not set up";
        private string _guardReset = "";
        private bool _serviceStarting;
        private const string UpdateKey = "huesync.update.v1";
        // Whether a newer release is out; see UpdateCheck. Asked only while the menu is open.
        private readonly UpdateCheck _updates = new UpdateCheck(
            () => Preference.Contains(UpdateKey) ? Preference.Get<string>(UpdateKey) : null,
            value => Preference.Set(UpdateKey, value));

        protected override void OnCreate()
        {
            base.OnCreate();
            // Before PairingController starts the runtime and its capture thread.
            // Apply the same policy at boot, restart or first menu launch.
            var outcome = SamplerGuard.Outcome.NothingToClear; string step = null; Exception failure = null;
            try { outcome = SamplerGuard.ResetOncePerBoot(LaunchRecord.CurrentBoot(), out step); }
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
                _screen = new ScreenWatch(() => Sync, Log);
                stage = "starting on-TV setup";
                // The runtime this starts follows resume on wake; see StartRuntime.
                _serviceStarting = true;
                try
                {
                    _pairing = new PairingController(new PreferenceConfiguration().Store,
                        new HuePairingNetwork(), StartRuntime, StopRuntime);
                }
                finally { _serviceStarting = false; }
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
            // GET /v1/status is public. Controls and settings require a key
            // issued by /v1/register with the code shown in the menu.
            // The port opens only once a device is registered, or while the menu
            // shows a code.
            _apiAccess = new ApiAccess(() => Preference.Contains(ApiClientsKey) ? Preference.Get<string>(ApiClientsKey) : null,
                value => Preference.Set(ApiClientsKey, value));
            _api = new LocalApi(LocalApi.DefaultPort, _apiAccess, StatusJson, SetSyncFromApi, Log, SettingsFromApi);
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

        // Check setup against the runtime being controlled. A concurrent
        // reset cannot replace that runtime halfway through a command.
        private bool ApiReady(NativeRuntime runtime)
        {
            var pairing = _pairing;
            return runtime != null && runtime == _runtime && !runtime.Token.IsCancellationRequested
                && !_stop.IsCancellationRequested && pairing != null && pairing.AllowsControls(pairing.Status.Context);
        }

        private ApiReply SettingsFromApi(string path)
        {
            var runtime = _runtime;
            if (!ApiReady(runtime)) return ApiReply.Error("open Overscan on the TV to finish setup");
            lock (_runtimeGate)
            lock (_controlsGate)
            {
                if (!ApiReady(runtime)) return ApiReply.Error("TV setup changed. Try again");
                if (path.StartsWith("/v1/art-mode/", StringComparison.Ordinal)) _screen?.Check();
                return ApiSettings.Handle(runtime.Sync, runtime.Token, path);
            }
        }

        /// <summary>
        /// After authentication and setup, /v1/stop works even in standby.
        /// /v1/start requires an available sender, a room and capture.
        /// It is refused when the display reports the screen is off.
        /// Returns null, or why sync was not changed. Runs on the API thread.
        /// </summary>
        private string SetSyncFromApi(bool enabled)
        {
            var runtime = _runtime;
            if (!ApiReady(runtime))
                return "Overscan is not set up on this TV yet; open it on the TV";
            lock (_runtimeGate)
            lock (_controlsGate)
            {
                if (!ApiReady(runtime)) return "TV setup changed. Try again";
                return ApplyPower(runtime, enabled);
            }
        }

        private string ApplyPower(NativeRuntime runtime, bool enabled)
        {
            var sync = runtime.Sync;
            if (enabled && string.IsNullOrEmpty(sync.AreaId)) return "choose a room in Overscan on the TV first";
            if (enabled && runtime.CaptureHealth.Status == CaptureHealth.Unavailable) return "this TV doesn't let Overscan read the screen";
            if (enabled)
            {
                // A start ends a standby as opening the menu does: one left from
                // when the TV turned off, or from the service start without
                // resume on wake. Read the screen first, as the menu does.
                _screen?.Check();
                return sync.StartIfAwake();
            }
            sync.SetEnabled(false);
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
            lock (_controlsGate) HandleControl(e.ReceivedAppControl);
        }

        private void HandleControl(ReceivedAppControl request)
        {
            try { _launches?.Record(request.Operation, request.Uri, request.CallerApplicationId, StartupWatch.Elapsed.TotalSeconds); }
            catch (Exception ex) { Log("Could not record the launch (" + ex.GetType().Name + ")."); }
            // Only the bundled panel may send commands or receive the panel
            // reply, which can carry setup details and an active pairing code.
            bool fromPanel = false;
            string error = "";
            try
            {
                fromPanel = request.CallerApplicationId == UiAppId;
                if (fromPanel)
                {
                    // The TV is up: the color sampler may load before sync is on.
                    Sampler.MenuOpened();
                    // The pairing code exists only while the menu shows it.
                    if (request.ExtraData.TryGet("api_pairing", out string pairing))
                    {
                        if (pairing == "open") { _apiAccess?.OpenPairing(); _apiAddress = LocalApi.LocalAddress(); }
                        else _apiAccess?.ClosePairing();
                    }
                    // The menu repeats a removal request until a reply arrives.
                    // Its ID keeps a repeat from removing a device that registered since.
                    if (request.ExtraData.TryGet("api_forget", out string forget) && forget.Length > 0
                        && forget != _apiForgotten && _apiAccess != null)
                    {
                        bool one = request.ExtraData.TryGet("api_forget_name", out string name);
                        if (!(one ? _apiAccess.Forget(name) : _apiAccess.ForgetAll()))
                            throw new ConfigurationException("Could not forget the selected devices. Try again.");
                        _apiForgotten = forget;
                        Log(one ? "API: forgot one registered device." : "API: forgot all registered devices.");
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
                            if (request.ExtraData.TryGet("hold_seconds", out string hold)
                                && double.TryParse(hold, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
                            {
                                // A late pause or exit packet must not resume a sleeping room.
                                if (seconds > 0) sync?.MenuOpened();
                                sync?.Hold(seconds);
                            }
                            // A Stop in this same request must use the new choice.
                            if (request.ExtraData.TryGet("after_sync", out string afterSync)) sync?.SetAfterSync(afterSync);
                            if (request.ExtraData.TryGet("enabled", out string enabled))
                            {
                                if (enabled != "true" && enabled != "false") throw new ArgumentException();
                                if (enabled == "true") error = sync?.StartIfAwake() ?? "";
                                else sync?.SetEnabled(false);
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
                            if (request.ExtraData.TryGet("art_mode_policy", out string policy) && sync != null)
                                sync.SetArtModePolicy(policy);
                            // Sent only while the menu's brightness picker is open. A request
                            // without it, including the close request, ends the preview.
                            request.ExtraData.TryGet("brightness_preview", out string preview);
                            sync?.PreviewBrightness(string.IsNullOrEmpty(preview) ? null : preview);
                            if (request.ExtraData.TryGet("areas_refresh", out string refresh) && refresh == "true")
                                sync?.RequestAreas(_runtime.Token, force: true);
                            if (request.ExtraData.TryGet("area_id", out string area)) sync?.SelectArea(area);
                            bool previewStrip = request.ExtraData.TryGet("calibration_preview", out string calibrationPreview)
                                && calibrationPreview == "true";
                            if (previewStrip || sync?.CalibrationActive == true) sync?.PreviewCalibration(previewStrip);
                            if (request.ExtraData.TryGet("calibration_save", out string calibration))
                                sync?.SaveCalibration(calibration);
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
            try
            {
                if (fromPanel) Reply(request, error);
                else if (request.IsReplyRequest)
                    request.ReplyToLaunchRequest(new AppControl(), AppControlReplyResult.Failed);
            }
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
            string longest = Sampler.LongestCaptureReport;
            string power = (_screen?.Report ?? "TV screen: unavailable")
                + (sync == null ? "" : "\nResume on wake: " + (sync.ResumeOnWake ? "on" : "off")
                    + "\nArt Mode choice: " + ArtMode.Label(sync.ArtModePolicy)
                    + (sync.ArtSeen ? " (artwork detected this session)" : ""))
                + "\nService uptime: " + ((long)StartupWatch.Elapsed.TotalSeconds).ToString(CultureInfo.InvariantCulture) + "s"
                + (_launches == null ? "" : "\nLaunch: " + _launches.Summary)
                + (string.IsNullOrEmpty(_launches?.MenuTiming) ? "" : "\n" + _launches.MenuTiming)
                + "\nSaved sync at launch: " + _startupPower + (sync == null ? "" : ", now " + (sync.Control.Enabled ? "on" : "off") + " (" + sync.State + ")")
                + (string.IsNullOrEmpty(sync?.RestoreReport) ? "" : "\n" + sync.RestoreReport)
                + (longest.Length == 0 ? "" : "\n" + longest)
                + (_api == null ? "" : "\n" + _api.Report)
                + "\n" + _guardReset;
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
                    + "\n" + _updates.Report(PanelProtocol.Version), sync?.ShutdownReport,
                sync?.Control.ColourMode, sync?.AreaId, sync?.AreasJson, sync?.AreasError,
                sync?.AreasLoading == true, sync?.Control.ResponseMode
#if CAPTURE_MEASUREMENT
                , capture: runtime?.CaptureReport
#endif
                , lightColours: sync?.LightColours, captureProblem: runtime?.CaptureHealth.Status,
                brightness: sync?.Control.Brightness, updateVersion: _updates.NewerThan(PanelProtocol.Version),
                resumeOnWake: sync == null ? null : sync.ResumeOnWake ? "true" : "false",
                artModePolicy: sync?.ArtModePolicy, artStatus: sync?.ArtStatus, artPaused: sync?.ArtPaused == true,
                artSeen: sync?.ArtSeen == true, powerReport: power, afterSync: sync?.AfterSync);
            string calibration = sync?.CalibrationJson;
            if (!string.IsNullOrEmpty(calibration)) reply.ExtraData.Add("strip_calibration", calibration);
            reply.ExtraData.Add("calibration_active", sync != null && sync.CalibrationActive ? "true" : "false");
            if (setup != null)
                PanelProtocol.WriteSetup((key, value) => reply.ExtraData.Add(key, value), setup);
            if (_apiAccess != null)
                PanelProtocol.WriteApi((key, value) => reply.ExtraData.Add(key, value), _apiAccess.Code,
                    _apiAddress, LocalApi.DefaultPort, _apiAccess.LastRegistered, _apiAccess.ClientCount,
                    _apiAccess.Code == null ? null : _apiAccess.ClientNames);
            request.ReplyToLaunchRequest(reply, AppControlReplyResult.Succeeded);
        }

        private void StartRuntime(SyncConfiguration configuration, Action<SyncConfiguration> save)
        {
            lock (_runtimeGate)
            {
                _stop.Token.ThrowIfCancellationRequested();
                if (_runtime != null) throw new ConfigurationException("The previous sync is still stopping. Try reset again.");
                _lastStats = "";
                if (_serviceStarting) _startupPower = configuration.Output.Enabled ? "on" : "off";
                _runtime = new NativeRuntime(configuration, save, Log, () => _screen.CanCapture);
                // Apply the screen state before either worker can start.
                _screen?.Check();
                // Sync left on before the service started (at power-on, or before a
                // crash) waits for the menu unless resume on wake is on.
                if (_serviceStarting) _runtime.Sync.ServiceStarted();
                _runtime.Start();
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

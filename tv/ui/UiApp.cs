using System;
using System.Diagnostics;
using System.Globalization;
using Tizen.Applications;
using Tizen.NUI;
using TizenHueSync.Panel;
using NuiTimer = Tizen.NUI.Timer;

namespace HueSyncProbe.Ui
{
    /// <summary>The existing panel now controls the local light owner via AppControl.</summary>
    class UiApp : NUIApplication
    {
        private const string ServiceAppId = "org.tizenhuesync.tv.service";
        private const double HoldLeaseSeconds = 8;
        private Window _window;
        private PanelRenderer _renderer;
        private readonly PanelNavigation _navigation = new PanelNavigation();
        private NuiTimer _repaint;
        private bool _foreground = true;
        private readonly PanelLightColours _lightColours = new PanelLightColours();
        private bool _sending;
        private bool _reached, _enabled;
        private string _area = "", _error = "", _serviceState = "waiting", _stats = "", _warning = "", _capture = "", _captureProblem = "", _update = "";
        private int _pendingPower = -1, _lastPower = -1;
        private int _optimistic = -1;
        private double _optimisticUntil, _nextRequest, _requestStarted;
        private AppControl _request;
        private long _requestId;
        private int _requestPower = -1, _failedRequests;
        private string _connectionError = "";
        private string _startup = "", _shutdown = "", _powerReport = "";
        private readonly Stopwatch _closing = new Stopwatch();
        private bool _exiting, _startOnClose;
        private PanelColourChoice _colourChoice = new PanelColourChoice();
        private PanelResponseChoice _responseChoice = new PanelResponseChoice();
        private string _wantedCapture, _reportedCapture;
        private PanelBrightnessChoice _brightnessChoice = new PanelBrightnessChoice();
        private PanelWakeChoice _wakeChoice = new PanelWakeChoice();
        private PanelArtChoice _artChoice = new PanelArtChoice();
        private PanelAfterSyncChoice _afterSyncChoice = new PanelAfterSyncChoice();
        private string _artStatus = "";
        private bool _artPaused, _artSeen;
        private PanelCalibration _calibration = new PanelCalibration();
        private PanelAreaChoice _areaChoice = new PanelAreaChoice();
        private readonly PanelSetup _setup = new PanelSetup();
        private bool _refreshAreas = true, _areasLoading;
        private string _areasError = "";
        private string _apiCode = "", _apiAddress = "", _apiRegistered = "";
        private int _apiPort = 8765, _apiClients;
        // A pending Forget devices request's ID, resent until a reply arrives; "" when none.
        private string _apiForget = "", _apiForgetName;
        private string[] _apiNames = new string[0];

        protected override void OnCreate()
        {
            base.OnCreate();
            PanelRenderer.RegisterFonts();
            BuildUi();
            _repaint = new NuiTimer(250);
            _repaint.Tick += OnRepaint;
            _repaint.Start();
            SendControl();
        }

        private void BuildUi()
        {
            _window = Window.Instance;
            _window.KeyEvent += OnKeyEvent;
            _renderer = new PanelRenderer(_window);
            Render();
        }

        private PanelViewState ViewState()
        {
            bool on = _enabled;
            if (_optimistic >= 0 && MonotonicSeconds() < _optimisticUntil) on = _optimistic == 1;
            else _optimistic = -1;
            return new PanelViewState
            {
                Reached = _reached, Enabled = on, ServiceState = _serviceState,
                Starting = _closing.IsRunning && _startOnClose,
                PowerPending = _pendingPower >= 0 || _requestPower >= 0 || on != _enabled,
                ConnectionError = _connectionError, Error = _error, Warning = _warning,
                Areas = _areaChoice, Colours = _colourChoice, AreasLoading = _areasLoading,
                Response = _responseChoice, Brightness = _brightnessChoice, Wake = _wakeChoice,
                Art = _artChoice, ArtStatus = _artStatus, ArtPaused = _artPaused, ArtSeen = _artSeen, AfterSync = _afterSyncChoice,
                PowerReport = _powerReport,
                AlternativeCapture = (_wantedCapture ?? _reportedCapture) == "true",
                CaptureChoiceAvailable = !string.IsNullOrEmpty(_reportedCapture),
                Calibration = _calibration,
                AreasError = _areasError, Startup = _startup, Shutdown = _shutdown, Stats = _stats, Capture = _capture, CaptureProblem = _captureProblem,
                ApiCode = _apiCode, ApiAddress = _apiAddress, ApiRegistered = _apiRegistered, ApiPort = _apiPort, ApiClients = _apiClients,
                ApiNames = _apiNames,
                Setup = _setup, LightColours = _lightColours.Current(MonotonicSeconds()), Sending = _sending, UpdateVersion = _update,
            };
        }

        private static double MonotonicSeconds() { return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency; }
        private void Render() { if (!_foreground && !_closing.IsRunning) return; _renderer.Render(PanelScene.Create(_navigation, ViewState())); }

        private bool OnRepaint(object sender, NuiTimer.TickEventArgs e)
        {
            if (_closing.IsRunning)
            {
                // A service failure must not trap the user in the panel.
                if (_closing.Elapsed.TotalSeconds >= (_startOnClose ? 4 : 1))
                {
                    if (_startOnClose) FailStart("The TV service did not confirm sync. Try again or press BACK to watch TV.");
                    else FinishClose();
                }
                return true;
            }
            if (_request != null && MonotonicSeconds() - _requestStarted >= 4)
            {
                FailRequest(PanelConnection.Timeout);
            }
            if (_foreground && _request == null && _failedRequests < PanelConnection.MaxAttempts && MonotonicSeconds() >= _nextRequest) SendControl();
            Render();
            return true;
        }

        private static string Read(AppControl reply, string key)
        {
            return reply.ExtraData.TryGet(key, out string value) ? value : "";
        }

        private void SendControl()
        {
            _nextRequest = MonotonicSeconds() + 2;
            _requestStarted = MonotonicSeconds();
            long id = ++_requestId;
            int power = _pendingPower;
            string calibrationSave = null;
            _pendingPower = -1;
            _requestPower = power;
            try
            {
                var request = new AppControl { ApplicationId = ServiceAppId, Operation = AppControlOperations.Default };
                _setup.WriteRequest((key, value) => request.ExtraData.Add(key, value));
                request.ExtraData.Add("hold_seconds", (_foreground ? HoldLeaseSeconds : 0).ToString(CultureInfo.InvariantCulture));
                // Every poll from the External access page renews the code's short
                // lease; any other request closes it.
                request.ExtraData.Add("api_pairing", _foreground && _navigation.Page == PanelPage.Api ? "open" : "close");
                string forget = _apiForget;
                if (forget.Length > 0) request.ExtraData.Add("api_forget", forget);
                if (forget.Length > 0 && _apiForgetName != null) request.ExtraData.Add("api_forget_name", _apiForgetName);
                if (_setup.Ready)
                {
                    if (power >= 0) request.ExtraData.Add("enabled", power == 1 ? "true" : "false");
                    _colourChoice.WriteRequest((key, value) => request.ExtraData.Add(key, value));
                    _responseChoice.WriteRequest((key, value) => request.ExtraData.Add(key, value));
                    if (_wantedCapture != null) request.ExtraData.Add("alternative_video_capture", _wantedCapture);
                    _brightnessChoice.WriteRequest((key, value) => request.ExtraData.Add(key, value));
                    _wakeChoice.WriteRequest((key, value) => request.ExtraData.Add(key, value));
                    _artChoice.WriteRequest((key, value) => request.ExtraData.Add(key, value));
                    _afterSyncChoice.WriteRequest((key, value) => request.ExtraData.Add(key, value));
                    // While the brightness picker is open the lights show its highlighted level.
                    string preview = _navigation.BrightnessPreview;
                    if (preview != null) request.ExtraData.Add("brightness_preview", preview);
                    _areaChoice.WriteRequest((key, value) => request.ExtraData.Add(key, value));
                    if (_refreshAreas) { request.ExtraData.Add("areas_refresh", "true"); _refreshAreas = false; }
                    calibrationSave = _calibration.WriteRequest((key, value) => request.ExtraData.Add(key, value),
                        _foreground && _navigation.Page == PanelPage.Calibration);
                }
                _request = request;
                AppControl.SendLaunchRequest(request, (launch, reply, result) =>
                {
                    if (id != _requestId) return;
                    try
                    {
                        if (result != AppControlReplyResult.Succeeded || reply == null)
                        {
                            FailRequest(PanelConnection.LaunchFailed);
                            return;
                        }
                        string versionError = PanelConnection.VersionError(Read(reply, "version"));
                        if (versionError.Length > 0) { FailRequest(versionError); return; }
                        ReadStatus(reply, request, calibrationSave);
                        if (PanelCloseRequest.PowerConfirmed(_requestPower, _lastPower, _pendingPower, Read(reply, "enabled")))
                            _lastPower = _optimistic = -1;
                        if (_apiForget == forget) _apiForget = "";
                        _request = null; _requestPower = -1;
                        _reached = true; _connectionError = ""; _failedRequests = 0;
                        if (_pendingPower >= 0) _nextRequest = 0;
                    }
                    catch (Exception ex) { FailRequest("Could not read the Hue service reply (" + ex.GetType().Name + ")."); }
                });
            }
            catch (Exception ex)
            {
                FailRequest("The TV could not launch the Hue service (" + ex.GetType().Name
                    + ").\nRestart the TV or reinstall " + PanelProtocol.Version + ".");
            }
        }

        private void ReadStatus(AppControl reply, AppControl request, string calibrationSave = null)
        {
            if (_setup.ReadStatus(key => Read(reply, key))) ClearBridgeIntents();
            _enabled = Read(reply, "enabled") == "true";
            _area = Read(reply, "area");
            _serviceState = Read(reply, "state");
            _error = Read(reply, "error");
            _stats = Read(reply, "stats");
            _capture = Read(reply, "capture");
            _captureProblem = Read(reply, "capture_problem");
            _update = Read(reply, "update_version");
            _sending = Read(reply, "sending") == "true" && _serviceState == "streaming";
            _lightColours.Read(Read(reply, "light_colours"), Read(reply, "area_id"), MonotonicSeconds());
            _warning = Read(reply, "warning");
            if (_setup.Stage == "ready" && _setup.Message.Length != 0) _warning = _setup.Message;
            _startup = Read(reply, "startup");
            _shutdown = Read(reply, "shutdown");
            _powerReport = Read(reply, "power_report");
            _colourChoice.ReadStatus(Read(reply, "colour_mode"), Read(request, "colour_mode"));
            _responseChoice.ReadStatus(Read(reply, "response_mode"), Read(request, "response_mode"));
            _brightnessChoice.ReadStatus(Read(reply, "brightness"), Read(request, "brightness"));
            _reportedCapture = Read(reply, "alternative_video_capture");
            if (_wantedCapture == _reportedCapture && Read(request, "alternative_video_capture") == _reportedCapture)
                _wantedCapture = null;
            _wakeChoice.ReadStatus(Read(reply, "resume_on_wake"), Read(request, "resume_on_wake"));
            _artChoice.ReadStatus(Read(reply, "art_mode_policy"), Read(request, "art_mode_policy"));
            _afterSyncChoice.ReadStatus(Read(reply, "after_sync"), Read(request, "after_sync"));
            _artStatus = Read(reply, "art_mode");
            _artPaused = Read(reply, "art_paused") == "true";
            _artSeen = Read(reply, "art_seen") == "true";
            _areaChoice.ReadStatus(Read(reply, "area_id"), _area, Read(reply, "areas"), Read(request, "area_id"));
            _areasLoading = Read(reply, "areas_loading") == "true";
            _areasError = Read(reply, "areas_error");
            _apiCode = Read(reply, "api_code");
            _apiAddress = Read(reply, "api_address");
            _apiRegistered = Read(reply, "api_registered");
            _apiNames = Read(reply, "api_names").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (!int.TryParse(Read(reply, "api_port"), NumberStyles.None, CultureInfo.InvariantCulture, out _apiPort)) _apiPort = 8765;
            int.TryParse(Read(reply, "api_clients"), NumberStyles.None, CultureInfo.InvariantCulture, out _apiClients);
            if (_calibration.ReadStatus(Read(reply, "strip_calibration"), Read(reply, "calibration_active") == "true",
                Read(reply, "area_id"), calibrationSave, _error.Length == 0 && Read(reply, "warning").Length == 0))
            {
                _navigation.CalibrationSaved();
                _nextRequest = DateTime.MinValue;
            }
            else if (_navigation.Page == PanelPage.Calibration && _calibration.Draft == null)
            {
                _navigation.CalibrationUnavailable();
                _nextRequest = DateTime.MinValue;
            }
        }

        private void ClearBridgeIntents()
        {
            _pendingPower = _lastPower = _optimistic = _requestPower = -1;
            _areaChoice = new PanelAreaChoice(); _colourChoice = new PanelColourChoice();
            _responseChoice = new PanelResponseChoice();
            _brightnessChoice = new PanelBrightnessChoice();
            _wantedCapture = _reportedCapture = null;
            _wakeChoice = new PanelWakeChoice();
            _artChoice = new PanelArtChoice(); _artPaused = _artSeen = false; _artStatus = "";
            _afterSyncChoice = new PanelAfterSyncChoice();
            _calibration = new PanelCalibration();
            _refreshAreas = true;
            _lightColours.Clear();
        }

        private void FailRequest(string error)
        {
            if (_pendingPower < 0 && _requestPower >= 0) _pendingPower = _requestPower;
            _requestPower = -1;
            _request = null; _requestId++;
            _reached = false; _connectionError = error;
            // Relaunching a service that answered with another version won't
            // replace it. Wait for Retry or the next time the menu opens.
            _failedRequests = error == PanelConnection.Mismatch ? PanelConnection.MaxAttempts : _failedRequests + 1;
            _refreshAreas = true;
            _nextRequest = MonotonicSeconds() + 2;
            Tizen.Log.Info("TizenHueSync", error.Replace('\n', ' '));
            // Tizen retains reply callbacks until a reply arrives. Bound
            // automatic retries when a crashed/old service never answers.
        }

        private void ReleaseHold()
        {
            try
            {
                var request = new AppControl { ApplicationId = ServiceAppId, Operation = AppControlOperations.Default };
                _setup.WriteContext((key, value) => request.ExtraData.Add(key, value));
                if (!_setup.Ready) request.ExtraData.Add("setup_cancel", "true");
                request.ExtraData.Add("api_pairing", "close");
                if (_setup.Ready && _wantedCapture != null) request.ExtraData.Add("alternative_video_capture", _wantedCapture);
                PanelCloseRequest.WriteClose((key, value) => request.ExtraData.Add(key, value),
                    _setup.Ready ? _lastPower : -1, _areaChoice, _colourChoice, _responseChoice, _brightnessChoice, _wakeChoice, _artChoice, _afterSyncChoice);
                AppControl.SendLaunchRequest(request);
            }
            catch (Exception) { /* the eight-second lease still expires */ }
        }

        private void ClosePanel(bool start = false)
        {
            _foreground = false;
            _startOnClose = start;
            _closing.Restart();
            // Keep the process alive until the service acknowledges release.
            // Previously BACK sent a one-way request and immediately exited;
            // if it was lost, the last eight-second hold had to expire.
            long closeId = ++_requestId;
            _request = null;
            _requestPower = -1;
            try
            {
                var request = new AppControl { ApplicationId = ServiceAppId, Operation = AppControlOperations.Default };
                _setup.WriteContext((key, value) => request.ExtraData.Add(key, value));
                if (!_setup.Ready) request.ExtraData.Add("setup_cancel", "true");
                request.ExtraData.Add("api_pairing", "close");
                if (_setup.Ready && _wantedCapture != null) request.ExtraData.Add("alternative_video_capture", _wantedCapture);
                int closePower = _setup.Ready ? _lastPower : -1;
                PanelCloseRequest.WriteClose((key, value) => request.ExtraData.Add(key, value),
                    closePower, _areaChoice, _colourChoice, _responseChoice, _brightnessChoice, _wakeChoice, _artChoice, _afterSyncChoice);
                AppControl.SendLaunchRequest(request, (launch, reply, result) =>
                {
                    if (closeId != _requestId || !_closing.IsRunning) return;
                    if (!_startOnClose)
                    {
                        if (result == AppControlReplyResult.Succeeded && reply != null)
                        {
                            try
                            {
                                if (Read(reply, "version") == PanelProtocol.Version) ReadStatus(reply, request);
                                if (PanelCloseRequest.PowerConfirmed(closePower, _lastPower, -1, Read(reply, "enabled")))
                                    _lastPower = -1;
                            }
                            catch (Exception) { /* a bad reply must never prevent BACK */ }
                            FinishClose();
                        }
                        return;
                    }
                    try
                    {
                        if (result != AppControlReplyResult.Succeeded || reply == null)
                        { FailStart("The TV service could not confirm sync. Try again or open Help."); return; }
                        string versionError = PanelConnection.VersionError(Read(reply, "version"));
                        if (versionError.Length > 0) { FailStart(versionError); return; }
                        ReadStatus(reply, request);
                        _pendingPower = -1;
                        _optimistic = -1;
                        if (PanelCloseRequest.StartWasAccepted(Read(reply, "version"), Read(reply, "enabled"),
                            Read(reply, "state"), Read(reply, "warning"), _areaChoice.Selected, Read(reply, "area_id"),
                            _colourChoice.Selected, Read(reply, "colour_mode"), _responseChoice.Selected, Read(reply, "response_mode"),
                            _brightnessChoice.Selected, Read(reply, "brightness")) && !_artPaused && !_afterSyncChoice.Pending &&
                            (_wantedCapture == null || string.IsNullOrEmpty(_reportedCapture) || _wantedCapture == _reportedCapture))
                        {
                            _lastPower = -1;
                            FinishClose();
                        }
                        else FailStart("Sync or a setting wasn't confirmed. Open Help before trying again.", true);
                    }
                    catch (Exception ex) { FailStart("Could not read the start reply (" + ex.GetType().Name + ")."); }
                });
            }
            catch (Exception)
            {
                if (start) FailStart("The TV could not send the start request. Try again or open Help.");
                else FinishClose();
            }
        }

        private void FailStart(string error, bool replied = false)
        {
            _closing.Reset();
            _startOnClose = false;
            _foreground = true; _renderer?.ResumeMotion();
            _pendingPower = _lastPower = _optimistic = -1;
            FailRequest(error); // invalidates a late close reply as well
            if (replied)
            {
                _reached = true;
                _connectionError = "";
                if (_warning.Length == 0) _warning = error;
            }
            Render();
        }

        private void FinishClose()
        {
            if (_exiting) return;
            _exiting = true;
            _renderer?.PauseMotion();
            Exit();
        }

        private void OnKeyEvent(object sender, Window.KeyEventArgs e)
        {
            if (e.Key.State != Key.StateType.Down) return;
            string keyName = e.Key.KeyPressedName;
            string digitName = keyName.StartsWith("KP_", StringComparison.Ordinal) ? keyName.Substring(3) : keyName;
            if (digitName.Length == 1 && digitName[0] >= '0' && digitName[0] <= '9')
            { _navigation.EnterIpDigit(digitName[0] - '0', ViewState()); Render(); return; }
            PanelKey key;
            switch (e.Key.KeyPressedName)
            {
                case "Up": key = PanelKey.Up; break;
                case "Down": key = PanelKey.Down; break;
                case "Left": key = PanelKey.Left; break;
                case "Right": key = PanelKey.Right; break;
                case "Return": case "KP_Enter": case "Select": case "Enter": key = PanelKey.Accept; break;
                case "XF86Back": case "Escape": case "BackSpace": key = PanelKey.Back; break;
                default: return;
            }
            if (_closing.IsRunning)
            {
                if (key == PanelKey.Back) { _startOnClose = false; _closing.Restart(); }
                return;
            }
            PanelAction action = _navigation.Handle(key, ViewState());
            switch (action.Kind)
            {
                case PanelActionKind.Close: ClosePanel(); return;
                case PanelActionKind.StartAndClose:
                    _pendingPower = _lastPower = _optimistic = 1;
                    _optimisticUntil = MonotonicSeconds() + 3;
                    ClosePanel(true);
                    if (!_exiting) Render();
                    return;
                case PanelActionKind.Power:
                    _pendingPower = _lastPower = _optimistic = action.Value == "true" ? 1 : 0;
                    _optimisticUntil = MonotonicSeconds() + 3;
                    break;
                case PanelActionKind.Area: _areaChoice.Select(action.Value); break;
                case PanelActionKind.Colour: _colourChoice.Select(action.Value); break;
                case PanelActionKind.Response: _responseChoice.Select(action.Value); break;
                case PanelActionKind.Brightness: _brightnessChoice.Select(action.Value); break;
                case PanelActionKind.AlternativeCapture: _wantedCapture = action.Value; break;
                case PanelActionKind.Wake: _wakeChoice.Select(action.Value == "true"); break;
                case PanelActionKind.Art: _artChoice.Select(action.Value); break;
                case PanelActionKind.AfterSync: _afterSyncChoice.Select(action.Value); break;
                case PanelActionKind.Preview: break; // only needs the request sent below
                case PanelActionKind.CalibrationSave: break;
                case PanelActionKind.RefreshAreas: _refreshAreas = true; break;
                case PanelActionKind.Setup:
                    if (action.Value == "reset") ClearBridgeIntents();
                    _setup.Request(action.Value, action.Parameter);
                    break;
                case PanelActionKind.CancelSetup: _setup.Cancel(); break;
                case PanelActionKind.ApiForget:
                    _apiForget = Guid.NewGuid().ToString("N"); _apiForgetName = action.Value; break;
            }
            if (action.Kind != PanelActionKind.None && (_failedRequests < PanelConnection.MaxAttempts
                || action.Kind == PanelActionKind.Retry || action.Kind == PanelActionKind.Power))
            {
                _nextRequest = 0;
                _failedRequests = 0;
                // Dispatch immediately when free; preserve the fast power-off path.
                if (_request == null) SendControl();
            }
            Render();
        }

        protected override void OnPause()
        {
            base.OnPause(); _foreground = false; _renderer?.PauseMotion(); ReleaseHold();
        }
        protected override void OnResume()
        {
            base.OnResume();
            if (_closing.IsRunning) return;
            _foreground = true; _renderer?.ResumeMotion(); _nextRequest = 0; _failedRequests = 0;
            _refreshAreas = true;
        }
        protected override void OnTerminate()
        {
            _foreground = false;
            ReleaseHold();
            _repaint?.Stop();
            _renderer?.Dispose();
            base.OnTerminate();
        }
    }

    static class Program
    {
#if RENDERER_SANDBOX
        static void Main(string[] args) => new PanelSandboxApp().Run(args);
#else
        static void Main(string[] args) => new UiApp().Run(args);
#endif
    }
}

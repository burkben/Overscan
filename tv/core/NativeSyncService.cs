using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TizenHueSync.Core
{
    /// <summary>Owns the bridge session and light restoration, entirely off Tizen.</summary>
    public sealed class NativeSyncService
    {
        private readonly SyncConfiguration _config;
        private readonly FrameMailbox _frames;
        private readonly ISyncClock _clock;
        private readonly Action<SyncConfiguration> _save;
        private readonly Action<string> _log;
        private readonly Func<BridgeSettings, BridgeTrust, IBridgeClient> _makeBridge;
        private readonly Func<BridgeSettings, CancellationToken, IDtlsSession> _connect;
        private readonly Func<string, CancellationToken, string> _discover;
        private readonly object _gate = new object();
        private CancellationTokenSource _session;
        private bool _sessionCalibration;
        private double _calibrationUntil;
        private int _horizontalZones = StripCalibration.LegacyHorizontalZones, _verticalZones = StripCalibration.LegacyVerticalZones;
        private volatile string _state = "waiting";
        private volatile string _error = "";
        private sealed class LightSnapshot
        {
            public readonly string AreaId, Colours;
            public LightSnapshot(string areaId, string colours) { AreaId = areaId; Colours = colours; }
        }
        private volatile LightSnapshot _lightColours;
        public string LightColours
        {
            get
            {
                lock (_gate)
                {
                    var snapshot = _lightColours;
                    return (Control.Enabled || CalibrationActive) && State == "streaming" && snapshot != null && snapshot.AreaId == _config.Area.Id
                        ? snapshot.Colours : "";
                }
            }
        }
        private volatile string _settingsWarning = "";
        private volatile string _startupReport = "";
        private volatile string _shutdownReport = "";
        private volatile string _restoreReport = "";
        // Only for an automatic reconnect in the same room. Taking the
        // bridge's post-drop color as a new baseline loses the original room.
        private IReadOnlyList<JObject> _interruptedLights;
        private double _retryUntil;
        private volatile string _areasJson = "[]", _areasError = "";
        private EntertainmentArea[] _areas = new EntertainmentArea[0];
        private volatile bool _areasLoading;
        private double _areasChecked = double.NegativeInfinity;
        // One snapshot binds the session's channels to the profile and area used for capture.
        private sealed class BottomLayout
        {
            public readonly Channel[] Channels;
            public readonly string AreaId;
            public readonly StripCalibration Calibration;
            public BottomLayout(Channel[] channels, string areaId, StripCalibration calibration)
            { Channels = channels; AreaId = areaId; Calibration = calibration; }
        }
        private volatile BottomLayout _bottomLayout;
        private sealed class BottomNeed
        {
            public readonly BottomLayout Layout; public readonly int HCount, VCount; public readonly bool Needed;
            public BottomNeed(BottomLayout layout, int h, int v, bool needed)
            { Layout = layout; HCount = h; VCount = v; Needed = needed; }
        }
        private volatile BottomNeed _bottomNeed;
        private int _areaRevision;
        // Neither a power transition nor a change of artwork may clear the
        // other's hold. The workers read their combined state without a lock.
        private bool _screenOff, _powerStandby, _artPaused, _artSeen;
        private bool _awaitingTvArt, _wakeBlendPending;
        private bool? _artActive;
        private volatile bool _standby;

        public StreamControl Control { get; }
        public string State { get { return _state; } }
        public string Error { get { return _error; } }
        public string SettingsWarning { get { return _settingsWarning; } }
        public string StartupReport { get { return _startupReport; } }
        public string ShutdownReport { get { return _shutdownReport; } }
        public string RestoreReport { get { return _restoreReport; } }
        public string AreaName { get { lock (_gate) return _config.Area.Name ?? "Entertainment area"; } }
        public string AreaId { get { lock (_gate) return _config.Area.Id; } }
        public string AreasJson { get { return _areasJson; } }
        public string AreasError { get { return _areasError; } }
        // Capture asks this every frame. It must not wait for _gate, which is
        // held while a setting is written to storage.
        public bool CalibrationActive { get { return Volatile.Read(ref _calibrationUntil) > _clock.Now; } }
        public string CalibrationJson
        {
            get
            {
                lock (_gate)
                {
                    StripCalibration seed = CalibrationSeed();
                    if (seed == null) return "";
                    StripCalibration saved = _config.Tv.StripCalibration;
                    return JsonConvert.SerializeObject(SameStrip(saved, seed) ? saved : seed);
                }
            }
        }

        private StripCalibration CalibrationSeed()
        {
            return Array.Find(_areas, area => string.Equals(area.Id, _config.Area.Id,
                StringComparison.OrdinalIgnoreCase))?.Calibration;
        }

        private static bool SameStrip(StripCalibration left, StripCalibration right)
        {
            return left != null && right != null
                && string.Equals(left.AreaId, right.AreaId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(left.LightId, right.LightId, StringComparison.OrdinalIgnoreCase)
                && left.ChannelIds.SequenceEqual(right.ChannelIds);
        }

        /// <summary>Renews the foreground calibration lease without changing saved sync power.</summary>
        public void PreviewCalibration(bool active)
        {
            CancellationTokenSource cancel = null;
            lock (_gate)
            {
                if (active && CalibrationSeed() == null)
                    throw new ConfigurationException("This area has no supported gradient strip. Refresh the area list.");
                bool wasActive = _calibrationUntil > _clock.Now;
                Volatile.Write(ref _calibrationUntil, active ? _clock.Now + 8 : 0);
                if (wasActive != active || !active && _sessionCalibration)
                { cancel = _session; _lightColours = null; }
                else if (active && _sessionCalibration && _session != null && !_session.IsCancellationRequested)
                    _session.CancelAfter(TimeSpan.FromSeconds(8));
            }
            try { cancel?.Cancel(); }
            catch (ObjectDisposedException) { }
            _frames.Wake();
        }

        /// <summary>Saves screen positions for the selected strip through the existing settings store.</summary>
        public void SaveCalibration(string json)
        {
            StripCalibration profile;
            try
            {
                profile = JsonConvert.DeserializeObject<StripCalibration>(json,
                    new JsonSerializerSettings { MaxDepth = 8, TypeNameHandling = TypeNameHandling.None });
            }
            catch (JsonException) { throw new ConfigurationException("The strip calibration is invalid."); }
            if (profile == null) throw new ConfigurationException("The strip calibration is empty.");
            profile.Validate();
            CancellationTokenSource cancel = null;
            lock (_gate)
            {
                StripCalibration seed = CalibrationSeed();
                if (!SameStrip(profile, seed))
                    throw new ConfigurationException("The strip or entertainment area changed. Reopen calibration.");
                StripCalibration previous = _config.Tv.StripCalibration;
                StripCalibration displayed = SameStrip(previous, seed) ? previous : seed;
                // An untouched edge preview must preserve the original 3D room placement.
                if (displayed.HorizontalZones == profile.HorizontalZones && displayed.VerticalZones == profile.VerticalZones
                    && displayed.Positions.SequenceEqual(profile.Positions)) return;
                _config.Tv.StripCalibration = profile.Clone();
                try { _save(_config); }
                catch
                {
                    _config.Tv.StripCalibration = previous;
                    throw new ConfigurationException("Could not save strip calibration. Your previous mapping is unchanged.");
                }
                BottomLayout layout = _bottomLayout;
                if (layout != null) _bottomLayout = new BottomLayout(layout.Channels, layout.AreaId, _config.Tv.StripCalibration);
                if (!_sessionCalibration) cancel = _session;
                _settingsWarning = "";
            }
            try { cancel?.Cancel(); }
            catch (ObjectDisposedException) { }
            _frames.Wake();
        }

        public bool AreasLoading { get { return _areasLoading; } }
        // Keep a verified list usable during the periodic background refresh.
        // A failed read invalidates it even if the menu still shows old labels.
        public IReadOnlyList<EntertainmentArea> Areas
        {
            get { lock (_gate) return Array.AsReadOnly(_areasError == "" ? _areas : Array.Empty<EntertainmentArea>()); }
        }
        public bool Receiving
        {
            get { EdgeFrame frame = _frames.Latest; return !_standby && frame != null && _clock.Now - frame.CapturedAt <= _config.Output.IdleAfterSeconds; }
        }

        public NativeSyncService(SyncConfiguration config, FrameMailbox frames,
            Action<SyncConfiguration> save, Action<string> log = null, ISyncClock clock = null,
            Func<BridgeSettings, BridgeTrust, IBridgeClient> makeBridge = null,
            Func<BridgeSettings, CancellationToken, IDtlsSession> connect = null,
            Func<string, CancellationToken, string> discover = null)
        {
            config.Validate();
            _config = config; _frames = frames; _save = save ?? throw new ArgumentNullException(nameof(save));
            _clock = clock ?? MonotonicClock.Instance;
            _log = log ?? (_ => { });
            _makeBridge = makeBridge ?? ((settings, trust) => new BridgeClient(settings, trust, _log));
            _connect = connect ?? ((settings, token) => DtlsClient.Connect(settings, token));
            _discover = discover ?? BridgeDiscovery.Find;
            Control = new StreamControl(config.Output.Enabled, config.Tv.ColourMode, config.Tv.ResponseMode, config.Tv.Brightness);
            // External reports are deliberately ephemeral. On startup wait for
            // the paired automation to say what is on screen before taking Hue.
            _standby = _artPaused = config.Tv.ArtModePolicy == ArtMode.External;
        }

        /// <summary>
        /// Whether the streaming room has a light along the bottom edge of an
        /// hCount x vCount capture (see ZoneMap.NeedsBottom). True until a session
        /// has read the room, so nothing is skipped before its lights are known.
        /// Both picture sources ask: the colour sampler to skip reading that edge,
        /// screen capture to keep it out of the mapping.
        /// </summary>
        public bool NeedsBottomZones(int hCount, int vCount)
        {
            BottomLayout layout = _bottomLayout;
            if (layout == null) return true;
            BottomNeed cached = _bottomNeed;
            if (cached != null && cached.Layout == layout && cached.HCount == hCount && cached.VCount == vCount)
                return cached.Needed;
            bool needed = ZoneMap.NeedsBottom(layout.Channels, hCount, vCount, _config.Output.Fit, layout.Calibration, layout.AreaId);
            _bottomNeed = new BottomNeed(layout, hCount, vCount, needed);
            return needed;
        }

        public void SetResponseMode(string mode)
        {
            lock (_gate)
            {
                if (mode == Control.ResponseMode && _settingsWarning == "") return;
                Control.SetResponseMode(mode);
                _config.Tv.ResponseMode = mode;
                _frames.Wake();
                _log("Response mode: " + mode + " (output-clocked uses continuous 25 Hz)");
                try { _save(_config); _settingsWarning = ""; }
                catch (Exception) { _settingsWarning = "The response choice could not be saved; a restart may reset it."; }
            }
        }

        public void SetColourMode(string mode)
        {
            // Live change: no DTLS disconnect, area restart or new light snapshot.
            lock (_gate)
            {
                if (mode == Control.ColourMode && _settingsWarning == "") return;
                Control.SetColourMode(mode);
                _config.Tv.ColourMode = mode;
                _frames.Wake();
                try { _save(_config); _settingsWarning = ""; }
                catch (Exception) { _settingsWarning = "The color choice could not be saved; a restart may reset it."; }
            }
        }

        public bool AlternativeVideoCapture
        {
            get { lock (_gate) return _config.Tv.AlternativeVideoCapture; }
        }

        public void SetAlternativeVideoCapture(bool enabled)
        {
            lock (_gate)
            {
                if (_config.Tv.AlternativeVideoCapture == enabled) return;
                _config.Tv.AlternativeVideoCapture = enabled;
                try { _save(_config); _settingsWarning = ""; }
                catch (Exception) { _settingsWarning = "The capture choice could not be saved; a restart may reset it."; }
            }
        }

        public void SetBrightness(string level)
        {
            // Live change, like the colour mode: the sender reads it per packet.
            lock (_gate)
            {
                if (level == Control.Brightness && _settingsWarning == "") return;
                Control.SetBrightness(level);
                _config.Tv.Brightness = level;
                _frames.Wake();
                _log("Brightness: " + level);
                try { _save(_config); _settingsWarning = ""; }
                catch (Exception) { _settingsWarning = "The brightness choice could not be saved; a restart may reset it."; }
            }
        }

        /// <summary>
        /// Shows the scene the menu holds at <paramref name="level"/> without
        /// saving anything; null returns it to the saved level. Only a held
        /// scene uses it.
        /// </summary>
        public void PreviewBrightness(string level)
        {
            if (level == Control.PreviewBrightness) return;
            Control.SetPreviewBrightness(level);
            _frames.Wake();
        }

        /// <summary>
        /// Power or Art Mode has suspended the stream. The lights are released
        /// and capture stops, but the saved on/off choice is kept.
        /// </summary>
        public bool Standby { get { return _standby; } }
        public bool ResumeOnWake { get { lock (_gate) return _config.Tv.ResumeOnWake; } }
        public string AfterSync { get { lock (_gate) return _config.Tv.AfterSync; } }
        public string ArtModePolicy { get { lock (_gate) return _config.Tv.ArtModePolicy; } }
        public bool ArtPaused { get { lock (_gate) return _artPaused; } }
        // Opening the TV menu can put the Art app in the background before
        // the user sees this report. Retain one bit of evidence for this run.
        public bool ArtSeen { get { lock (_gate) return _artSeen; } }
        public string ArtStatus { get { lock (_gate) return !_artActive.HasValue ? "unknown" : _artActive.Value ? "on" : "off"; } }

        // Called with _gate held. Cancel outside it, as in SetEnabled.
        private CancellationTokenSource UpdateStandby()
        {
            bool paused = _powerStandby || _artPaused || _awaitingTvArt;
            if (_standby && !paused)
            {
                _frames.RequireFreshPicture(_clock.Now);
                _wakeBlendPending = Control.Enabled;
            }
            _standby = paused;
            if (!_standby) return null;
            _interruptedLights = null;
            _lightColours = null;
            return _session;
        }

        private void ApplyStandby(CancellationTokenSource cancel)
        {
            try { cancel?.Cancel(); }
            catch (ObjectDisposedException) { /* the session already ended */ }
            _frames.Wake();
        }

        /// <summary>Only the TV menu can choose the source, independently of wake.</summary>
        public void SetArtModePolicy(string policy, bool? tvActive = null)
        {
            if (!ArtMode.IsValid(policy)) throw new ArgumentException("Unknown Art Mode choice.");
            CancellationTokenSource cancel;
            lock (_gate)
            {
                if (policy == _config.Tv.ArtModePolicy) return;
                _config.Tv.ArtModePolicy = policy;
                _awaitingTvArt = false;
                _artActive = policy == ArtMode.Tv && !_screenOff ? tvActive : null;
                _artSeen = _artActive == true;
                _artPaused = policy == ArtMode.External || _artActive == true;
                cancel = UpdateStandby();
                try { _save(_config); _settingsWarning = ""; }
                catch (Exception) { _settingsWarning = "The Art Mode choice could not be saved. A restart may reset it."; }
            }
            ApplyStandby(cancel);
        }

        /// <summary>
        /// Never infer artwork from a dim or unchanging picture. A missing
        /// reading can't resume a paused room. Only an explicit off can.
        /// </summary>
        public bool ObserveArtMode(string source, bool? active)
        {
            CancellationTokenSource cancel;
            lock (_gate)
            {
                if (_screenOff || source != _config.Tv.ArtModePolicy || source == ArtMode.KeepSyncing) return false;
                if (!_awaitingTvArt && _artActive == active) return true;
                bool wasWaiting = _awaitingTvArt;
                _awaitingTvArt = false;
                _artActive = active;
                if (active == true) _artSeen = true;
                if (active.HasValue && _artPaused != active.Value)
                {
                    _artPaused = active.Value;
                    _log(_artPaused ? "Art Mode started. Releasing the lights." : "Art Mode ended.");
                }
                else if (!wasWaiting) return true;
                cancel = UpdateStandby();
            }
            ApplyStandby(cancel);
            return true;
        }

        /// <summary>The platform reports the screen on or off. Repeats are ignored.</summary>
        public void ScreenChanged(bool on, bool? tvArtActive = null)
        {
            CancellationTokenSource cancel = null;
            lock (_gate)
            {
                if (on != _screenOff) return;
                _screenOff = !on;
                if (!on)
                {
                    _powerStandby = true;
                    _artActive = null;
                    if (_config.Tv.ArtModePolicy == ArtMode.External) _artPaused = true;
                    _log("TV screen off: releasing the lights.");
                }
                else
                {
                    if (_config.Tv.ResumeOnWake) _powerStandby = false;
                    if (_config.Tv.ArtModePolicy == ArtMode.Tv)
                    {
                        // The app-manager check runs outside the display callback.
                        // Do not capture or take the room before its first result.
                        _awaitingTvArt = !tvArtActive.HasValue;
                        _artActive = tvArtActive;
                        if (tvArtActive == true) _artSeen = true;
                        if (tvArtActive.HasValue) _artPaused = tvArtActive.Value;
                    }
                    _log(_powerStandby ? "TV screen on. Sync waits for the menu." : "TV screen on.");
                }
                cancel = UpdateStandby();
            }
            ApplyStandby(cancel);
        }

        /// <summary>
        /// The menu sent a request. With the screen on, that ends a standby
        /// left over from the last time the TV was off. A request that
        /// arrives while the screen is off (the menu was open when the TV was
        /// switched off) must not light the room.
        /// </summary>
        public void MenuOpened()
        {
            lock (_gate)
            {
                if (_screenOff || !_powerStandby) return;
                _powerStandby = false;
                UpdateStandby();
            }
            _frames.Wake();
        }

        /// <summary>
        /// The service has just started, at power-on, after a crash or because the
        /// menu opened it. Without resume on wake, sync left on waits for the menu
        /// as it does after the screen turns off, so the TV doesn't light the room
        /// on its own. The saved choice is kept.
        /// </summary>
        public void ServiceStarted()
        {
            lock (_gate)
            {
                if (_config.Tv.ArtModePolicy == ArtMode.Tv) _awaitingTvArt = true;
                if (_config.Output.Enabled)
                {
                    if (_config.Tv.ResumeOnWake) _wakeBlendPending = true;
                    else
                    {
                        _powerStandby = true;
                        _log("Service started: sync waits for the menu.");
                    }
                }
                UpdateStandby();
            }
            _frames.Wake();
        }

        public void SetResumeOnWake(bool resume)
        {
            lock (_gate)
            {
                if (resume == _config.Tv.ResumeOnWake) return;
                _config.Tv.ResumeOnWake = resume;
                _log("Resume on wake: " + (resume ? "on" : "off"));
                try { _save(_config); _settingsWarning = ""; }
                catch (Exception) { _settingsWarning = "The resume-on-wake choice could not be saved; a restart may reset it."; }
            }
        }

        public void SetAfterSync(string value)
        {
            if (!RestoreMode.IsValid(value)) throw new ArgumentException("Unknown stop choice.");
            lock (_gate)
            {
                if (_config.Tv.AfterSync == value && _settingsWarning == "") return;
                _config.Tv.AfterSync = value;
                _interruptedLights = null;
                try { _save(_config); _settingsWarning = ""; }
                catch (Exception) { _settingsWarning = "Could not save the stop choice. A restart may reset it."; }
            }
        }

        /// <summary>
        /// A remote Start may release the wait for the menu. Recheck power
        /// and Art Mode under the same lock that changes the saved switch.
        /// </summary>
        public string StartIfAwake()
        {
            lock (_gate)
            {
                if (_screenOff) return "the TV screen is off";
                if (_artPaused) return "sync is paused by the Art Mode setting on the TV";
                if (_state == "error" || _state == "stopped")
                    return "the sync service has stopped. Open Overscan on the TV to check the error";
                _powerStandby = false;
                UpdateStandby();
                SetEnabled(true);
                return null;
            }
        }

        public void SetEnabled(bool enabled)
        {
            CancellationTokenSource cancel = null;
            lock (_gate)
            {
                _config.Output.Enabled = enabled;
                Control.SetEnabled(enabled);
                if (!enabled)
                {
                    _interruptedLights = null;
                    _wakeBlendPending = false;
                    _lightColours = null;
                    cancel = _session;
                }
            }
            // Cancellation can invoke HttpClient callbacks; do not run those
            // while holding the same gate a TLS pin persistence callback needs.
            try { cancel?.Cancel(); }
            catch (ObjectDisposedException) { /* the session already ended */ }
            _frames.Wake();
            // Begin release before doing synchronous Preference serialization
            // and storage. A slow save must not hold the network session open.
            lock (_gate)
            {
                try { _save(_config); _settingsWarning = ""; }
                catch (Exception)
                {
                    _settingsWarning = "The power setting could not be saved; a restart may reset it.";
                }
            }
        }

        public void Hold(double seconds)
        {
            Control.Hold(_clock.Now, seconds);
            _frames.Wake();
        }

        /// <summary>
        /// The menu and API share a single background read. Polls never block
        /// the API's Stop command on a bridge timeout or require opening Room
        /// after a cold boot. An explicit refresh in the menu bypasses the cache.
        /// </summary>
        public void RequestAreas(CancellationToken token, bool force = false)
        {
            lock (_gate)
            {
                if (_areasLoading || _screenOff || token.IsCancellationRequested) return;
                if (!force && _clock.Now - _areasChecked < (_areasError == "" ? 60 : 10)) return;
                _areasLoading = true;
            }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { RefreshAreas(token, _horizontalZones, _verticalZones); }
                finally { _areasLoading = false; }
            });
        }

        /// <summary>The capture's zone counts, which a strip's starting positions are laid out on.</summary>
        public void SetCaptureZones(int horizontal, int vertical)
        {
            _horizontalZones = horizontal; _verticalZones = vertical;
        }

        /// <summary>Run off the platform event thread. Listing areas never takes light ownership.</summary>
        public void RefreshAreas(CancellationToken token, int hCount = StripCalibration.LegacyHorizontalZones,
            int vCount = StripCalibration.LegacyVerticalZones)
        {
            try
            {
                using (IBridgeClient bridge = _makeBridge(_config.Bridge, CreateTrust()))
                {
                    bridge.VerifyIdentity(token);
                    EntertainmentArea[] areas = EntertainmentArea.FromBridge(bridge.Areas(token), _config.Output.Fit, hCount, vCount);
                    lock (_gate)
                    {
                        _areas = areas;
                        _areasJson = EntertainmentArea.WriteList(areas);
                        _areasError = areas.Length == 0 ? "No usable entertainment areas. Create one in the Hue app." : "";
                        _areasChecked = _clock.Now;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    _areasError = ex is BridgeException || ex is BridgeIdentityException
                        ? ex.Message : "Could not load entertainment areas. Try again.";
                    _areasChecked = _clock.Now;
                }
            }
        }

        public void SelectArea(string id)
        {
            CancellationTokenSource cancel;
            lock (_gate)
            {
                EntertainmentArea selected = Array.Find(_areas, a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
                if (selected == null || _areasError != "") throw new ConfigurationException("That area is unavailable. Refresh the area list.");
                bool changed = !string.Equals(_config.Area.Id, selected.Id, StringComparison.OrdinalIgnoreCase);
                if (!changed && _config.Tv.AreaSelectedOnTv) return;
                AreaSettings previous = _config.Area;
                bool previouslySelected = _config.Tv.AreaSelectedOnTv;
                _config.Area = new AreaSettings { Id = selected.Id, Name = selected.Name };
                _config.Tv.AreaSelectedOnTv = true;
                try { _save(_config); _settingsWarning = ""; }
                catch
                {
                    _config.Area = previous;
                    _config.Tv.AreaSelectedOnTv = previouslySelected;
                    throw new ConfigurationException("Could not save the area choice. The previous area remains selected.");
                }
                if (!changed) return;
                _interruptedLights = null;
                Volatile.Write(ref _calibrationUntil, 0);
                _bottomLayout = null;
                _lightColours = null;
                _areaRevision++;
                _error = "";
                cancel = _session;
            }
            // The old session's area ID and light snapshot are fixed at its start.
            // Cancel it, let its cleanup complete, then the loop takes the new area.
            try { cancel?.Cancel(); }
            catch (ObjectDisposedException) { }
            _frames.Wake();
        }

        private BridgeTrust CreateTrust()
        {
            lock (_gate)
                return new BridgeTrust(_config.Bridge.Id, _config.Bridge.CertificateSha256, pin =>
                {
                    lock (_gate)
                    {
                        string old = _config.Bridge.CertificateSha256;
                        // Area listing and streaming may establish TLS concurrently.
                        // A second TOFU callback must honour the first persisted pin.
                        if (!string.IsNullOrEmpty(old) && !string.Equals(old, pin, StringComparison.OrdinalIgnoreCase))
                            throw new BridgeIdentityException("The Hue bridge certificate has changed.");
                        _config.Bridge.CertificateSha256 = pin;
                        try { _save(_config); }
                        catch { _config.Bridge.CertificateSha256 = old; throw; }
                    }
                });
        }

        public void Run(CancellationToken token)
        {
            int attempt = 0;
            double[] backoff = { 1, 2, 5, 10, 20, 30 };
            while (!token.IsCancellationRequested)
            {
                int areaRevision = Volatile.Read(ref _areaRevision);
                try
                {
                    string idle = CalibrationActive ? "waiting" : IdleState();
                    SetState(idle);
                    while (!token.IsCancellationRequested
                        && !CalibrationActive && (!Control.Enabled || _standby || !Receiving))
                    {
                        _clock.WaitUntil(_clock.Now + 0.25, token, _frames.Changed);
                        // Stop, Start and the screen can each change what the wait is for.
                        string now = IdleState();
                        if (now != idle && !token.IsCancellationRequested) SetState(idle = now);
                    }
                    token.ThrowIfCancellationRequested();
                    using (var session = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        string areaId;
                        bool waking;
                        bool calibrating;
                        StripCalibration calibration;
                        lock (_gate)
                        {
                            _session = session;
                            areaId = _config.Area.Id;
                            calibrating = _calibrationUntil > _clock.Now;
                            _sessionCalibration = calibrating;
                            // A calibration session never consumes the fade kept for a wake.
                            waking = !calibrating && _wakeBlendPending;
                            calibration = (calibrating ? CalibrationSeed() : _config.Tv.StripCalibration)?.Clone();
                            if (calibrating)
                                session.CancelAfter(TimeSpan.FromSeconds(Math.Max(.001, _calibrationUntil - _clock.Now)));
                            else if (!Control.Enabled || _standby) session.Cancel();
                        }
                        try { RunSession(session.Token, areaId, waking, calibrating, calibration); attempt = 0; }
                        finally { lock (_gate) { _session = null; _sessionCalibration = false; } }
                    }
                }
                catch (OperationCanceledException) { if (token.IsCancellationRequested) break; }
                catch (BridgeIdentityException ex) { Fail(ex.Message); return; }
                catch (ConfigurationException ex) { Fail(ex.Message); return; }
                catch (Exception ex)
                {
                    // Our own exception messages contain no credentials. Never
                    // expose arbitrary network/parser exception text to the UI.
                    _error = ex is BridgeException || ex is DtlsException ? ex.Message : "Hue session failed (" + ex.GetType().Name + ").";
                    SetState("retrying");
                    _log(_error);
                    try
                    {
                        if (ex is BridgeConnectionException && _config.Bridge.HttpsPort == 443)
                        {
                            string ip = _discover(_config.Bridge.Id, token);
                            if (ip != null && ip != _config.Bridge.Ip)
                            {
                                lock (_gate)
                                {
                                    _config.Bridge.Ip = ip;
                                    try { _save(_config); }
                                    catch (Exception) { throw new ConfigurationException("Could not save the rediscovered bridge address."); }
                                }
                            }
                        }
                        double deadline = _clock.Now + backoff[Math.Min(attempt++, backoff.Length - 1)];
                        // Incoming video must not defeat reconnect backoff.
                        while ((Control.Enabled && !_standby || CalibrationActive) && _clock.Now < deadline && areaRevision == Volatile.Read(ref _areaRevision))
                            _clock.WaitUntil(Math.Min(deadline, _clock.Now + 0.25), token);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (ConfigurationException failure) { Fail(failure.Message); return; }
                }
            }
            SetState("stopped");
        }

        private void RunSession(CancellationToken token, string areaId, bool waking, bool calibrating, StripCalibration calibration)
        {
            token.ThrowIfCancellationRequested();
            SetState("connecting");
            var startup = new SessionTiming(_clock, report => _startupReport = report, _log);
            startup.Begin("bridge");
            var trust = CreateTrust();
            using (IBridgeClient bridge = _makeBridge(_config.Bridge, trust))
            {
                bridge.VerifyIdentity(token);
                Channel[] channels;
                IReadOnlyList<string> ids;
                IReadOnlyList<JObject> previous;
                double[][] wakeColours = null;
                // Forget the previous room's lights until this session reads its own.
                // Under the gate, so a save in progress cannot put the old ones back.
                lock (_gate) _bottomLayout = null;
                while (true)
                {
                    // Normal sync snapshots after panel release. Calibration
                    // snapshots immediately because its foreground page owns the lease.
                    if (!calibrating) WaitForPlayback(token, startup);
                    startup.Begin("area read");
                    JObject area = bridge.Area(areaId, token);
                    if ((string)area["status"] == "active")
                        throw new BridgeException("The entertainment area is already in use.");
                    foreach (JToken other in bridge.Areas(token))
                        if (other is JObject otherArea && (string)otherArea["status"] == "active")
                            throw new BridgeException("Another entertainment area is in use. Turn off sync on the other TV or device.");
                    channels = BridgeClient.ParseChannels(area);
                    if (calibrating && (calibration == null || !calibration.Matches(areaId, channels)))
                        throw new BridgeException("The strip changed. Refresh the area list and reopen calibration.");
                    lock (_gate)
                    {
                        if (string.Equals(_config.Area.Id, areaId, StringComparison.OrdinalIgnoreCase))
                            _bottomLayout = new BottomLayout(channels, areaId, _config.Tv.StripCalibration);
                    }
                    ids = bridge.LightIdsFor(area, token);
                    startup.Begin("snapshot");
                    previous = bridge.LightStates(ids, token);
                    // An incomplete or still-streaming snapshot would silently
                    // make it impossible to put the whole room back.
                    if (ids.Count == 0 || ids.Count != previous.Count
                        || ids.Any(id => !previous.Any(light => (string)light["id"] == id)))
                        throw new BridgeException("Could not read every light in the room. Retrying before sync.");
                    if (previous.Any(light => (bool?)light["streaming"] == true))
                        throw new BridgeException("A light is still in use. Waiting for the room to be released.");
                    if (waking) wakeColours = WakeTransition.StartingColours(channels, ids, previous, bridge, token);
                    token.ThrowIfCancellationRequested();
                    // A panel opened during those reads needs a new snapshot
                    // after it closes, before the first transition write.
                    if (calibrating || Control.HoldUntil <= _clock.Now && Receiving) break;
                }
                lock (_gate)
                {
                    if (_interruptedLights != null && _clock.Now < _retryUntil
                        && _interruptedLights.Count == ids.Count
                        && _interruptedLights.All(light => ids.Contains((string)light["id"])))
                        previous = _interruptedLights;
                    _interruptedLights = null;
                }
                bool modified = false, startAttempted = false;
                var shutdown = new SessionTiming(_clock, report => _shutdownReport = report, _log, "stop");
                try
                {
                    // Snapshot before ANY write. The try covers transition
                    // writes and ambiguous start timeouts as well as streaming.
                    token.ThrowIfCancellationRequested();
                    modified = true;
                    startup.Begin("prepare");
                    bridge.SetTransitionTimeZero(ids, token);
                    if (!calibrating) WaitForPlayback(token, startup, requireCapture: false);
                    token.ThrowIfCancellationRequested();
                    if (!calibrating && !Receiving) return;
                    startAttempted = true;
                    startup.Begin("area start");
                    bridge.SetStreaming(areaId, true, token);
                    _clock.WaitUntil(_clock.Now + 0.35, token);
                    startup.Begin("DTLS");
                    using (IDtlsSession transport = Connect(token))
                    {
                        try
                        {
                            _error = "";
                            startup.Begin("first frame");
                            Action firstSent = () =>
                                {
                                    // Retain the fade through a failed handshake. A
                                    // cancelled session cannot consume a later wake.
                                    if (waking)
                                        lock (_gate)
                                            if (!token.IsCancellationRequested && !_standby) _wakeBlendPending = false;
                                    startup.Complete();
                                    SetState("streaming");
                                };
                            Action<string> colours = value => _lightColours = new LightSnapshot(areaId, value);
                            var sender = new SenderLoop(_clock);
                            if (calibrating)
                                sender.RunCalibration(transport, channels, areaId, calibration, token, _log, firstSent, colours);
                            else
                                sender.Run(transport, _frames, channels, areaId, _config.Output, Control,
                                    token, _log, firstSent, colours, wakeColours, calibration);
                        }
                        finally
                        {
                            _lightColours = null;
                            SetState("restoring");
                            shutdown.Begin("DTLS close");
                        }
                    }
                }
                finally
                {
                    if (modified)
                    {
                        _lightColours = null;
                        SetState("restoring");
                        // Stop/off cancels session work, not the cleanup that
                        // gives the lights back. Bound teardown independently.
                        using (var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                        {
                            if (startAttempted)
                            {
                                shutdown.Begin("area stop");
                                try { bridge.SetStreaming(areaId, false, cleanup.Token); }
                                catch (BridgeIdentityException) { throw; }
                                catch (Exception) { _log("Could not stop the entertainment stream cleanly."); }
                            }
                            shutdown.Begin("restore");
                            _restoreReport = "Last restore: could not confirm the lights with the bridge";
                            bool complete = false;
                            try
                            {
                                complete = ReturnLights(bridge, areaId, previous, startAttempted, cleanup.Token);
                                _log(_restoreReport);
                            }
                            catch (BridgeIdentityException) { throw; }
                            catch (Exception) { _log("Light restoration was incomplete."); }
                            if (!complete)
                                lock (_gate)
                                {
                                    if (!token.IsCancellationRequested && Control.Enabled && !_standby && _config.Area.Id == areaId)
                                    {
                                        _interruptedLights = previous;
                                        _retryUntil = _clock.Now + 30;
                                    }
                                }
                            shutdown.Complete();
                        }
                    }
                }
            }
        }

        private bool ReturnLights(IBridgeClient bridge, string areaId, IReadOnlyList<JObject> previous,
            bool startAttempted, CancellationToken token)
        {
            // Read the TV choice at release so a change made while streaming
            // applies immediately. The old session always owns its original area.
            string mode = AfterSync;
            var action = mode == RestoreMode.Hue ? HueStopAction.UserChoice
                : mode == RestoreMode.Automatic && startAttempted ? bridge.StopActionFor(areaId, token)
                : HueStopAction.None;
            if (action == HueStopAction.None || action == HueStopAction.Unavailable)
            {
                var result = bridge.RestoreLightStates(previous, token);
                _restoreReport = result.Report(previous.Count, action == HueStopAction.Unavailable);
                return result.Confirmed == previous.Count;
            }

            // The bridge owns this handoff. A difference can be the user's
            // intended scene. Never follow it with a PUT, retry or stale cache.
            _restoreReport = "Last restore: " + HueStopBehavior.Label(action) + ", no TV restore sent";
            try
            {
                _clock.WaitUntil(_clock.Now + 1.1, token);
                // A diagnostic read must not take the full teardown window
                // when a bridge or network is slow during a quick wake.
                using (var read = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    read.CancelAfter(1200);
                    var observed = bridge.LightStates(previous.Select(s => (string)s["id"]).ToArray(), read.Token);
                    _restoreReport = LightRestoreResult.HueReport(action, previous, observed);
                }
            }
            catch (BridgeIdentityException) { throw; }
            catch (Exception) { /* Optional read only. Hue still owns the room. */ }
            return true;
        }

        private void WaitForPlayback(CancellationToken token, SessionTiming startup, bool requireCapture = true)
        {
            while (Control.HoldUntil > _clock.Now || requireCapture && !Receiving)
            {
                startup.Begin(Control.HoldUntil > _clock.Now ? "panel" : "capture");
                // Do not log a new stage for every captured frame.
                bool holding = Control.HoldUntil > _clock.Now;
                do { _clock.WaitUntil(_clock.Now + 0.1, token, _frames.Changed); }
                while (holding ? Control.HoldUntil > _clock.Now : !Receiving && Control.HoldUntil <= _clock.Now);
            }
            token.ThrowIfCancellationRequested();
        }

        private IDtlsSession Connect(CancellationToken token)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                token.ThrowIfCancellationRequested();
                try { return _connect(_config.Bridge, token); }
                catch (DtlsException) when (attempt < 2)
                { _clock.WaitUntil(_clock.Now + 0.5 * (attempt + 1), token); }
            }
            throw new DtlsException("Could not establish DTLS.");
        }

        private string IdleState() { return !Control.Enabled ? "off" : _standby ? "standby" : "waiting"; }
        private void SetState(string state) { _state = state; _log("Hue: " + state); }
        private void Fail(string message) { _error = message; SetState("error"); _log(message); }
    }
}

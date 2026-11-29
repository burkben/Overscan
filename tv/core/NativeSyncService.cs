using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
                    return Control.Enabled && State == "streaming" && snapshot != null && snapshot.AreaId == _config.Area.Id
                        ? snapshot.Colours : "";
                }
            }
        }
        private volatile string _settingsWarning = "";
        private volatile string _startupReport = "";
        private volatile string _shutdownReport = "";
        private volatile string _areasJson = "[]", _areasError = "";
        private EntertainmentArea[] _areas = new EntertainmentArea[0];
        // The streaming room's channels, null until a session has read them.
        private volatile Channel[] _channels;
        private sealed class BottomNeed
        {
            public readonly Channel[] Channels; public readonly int HCount, VCount; public readonly bool Needed;
            public BottomNeed(Channel[] channels, int h, int v, bool needed) { Channels = channels; HCount = h; VCount = v; Needed = needed; }
        }
        private volatile BottomNeed _bottomNeed;
        private int _areaRevision;

        public StreamControl Control { get; }
        public string State { get { return _state; } }
        public string Error { get { return _error; } }
        public string SettingsWarning { get { return _settingsWarning; } }
        public string StartupReport { get { return _startupReport; } }
        public string ShutdownReport { get { return _shutdownReport; } }
        public string AreaName { get { lock (_gate) return _config.Area.Name ?? "Entertainment area"; } }
        public string AreaId { get { lock (_gate) return _config.Area.Id; } }
        public string AreasJson { get { return _areasJson; } }
        public EntertainmentArea[] Areas { get { lock (_gate) return (EntertainmentArea[])_areas.Clone(); } }
        public string AreasError { get { return _areasError; } }
        public bool Receiving
        {
            get { EdgeFrame frame = _frames.Latest; return frame != null && _clock.Now - frame.CapturedAt <= _config.Output.IdleAfterSeconds; }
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
            Channel[] channels = _channels;
            if (channels == null || channels.Length == 0) return true;
            BottomNeed cached = _bottomNeed;
            if (cached != null && cached.Channels == channels && cached.HCount == hCount && cached.VCount == vCount)
                return cached.Needed;
            bool needed = ZoneMap.NeedsBottom(channels, hCount, vCount, _config.Output.Fit);
            _bottomNeed = new BottomNeed(channels, hCount, vCount, needed);
            return needed;
        }

        public void SetResponseMode(string mode)
        {
            lock (_gate)
            {
                if (mode == Control.ResponseMode) return;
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
                if (mode == Control.ColourMode) return;
                Control.SetColourMode(mode);
                _config.Tv.ColourMode = mode;
                _frames.Wake();
                try { _save(_config); _settingsWarning = ""; }
                catch (Exception) { _settingsWarning = "The color choice could not be saved; a restart may reset it."; }
            }
        }

        public void SetBrightness(string level)
        {
            // Live change, like the colour mode: the sender reads it per packet.
            lock (_gate)
            {
                if (level == Control.Brightness) return;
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

        public void SetEnabled(bool enabled)
        {
            CancellationTokenSource cancel = null;
            lock (_gate)
            {
                _config.Output.Enabled = enabled;
                Control.SetEnabled(enabled);
                if (!enabled) { _lightColours = null; cancel = _session; }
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

        /// <summary>Run off the platform event thread; listing areas never takes light ownership.</summary>
        public void RefreshAreas(CancellationToken token)
        {
            try
            {
                using (IBridgeClient bridge = _makeBridge(_config.Bridge, CreateTrust()))
                {
                    bridge.VerifyIdentity(token);
                    EntertainmentArea[] areas = EntertainmentArea.FromBridge(bridge.Areas(token));
                    lock (_gate)
                    {
                        _areas = areas;
                        _areasJson = EntertainmentArea.WriteList(areas);
                        _areasError = areas.Length == 0 ? "No usable entertainment areas. Create one in the Hue app." : "";
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _areasError = ex is BridgeException || ex is BridgeIdentityException
                    ? ex.Message : "Could not load entertainment areas. Try again.";
            }
        }

        public void SelectArea(string id)
        {
            CancellationTokenSource cancel;
            lock (_gate)
            {
                EntertainmentArea selected = Array.Find(_areas, a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
                if (selected == null) throw new ConfigurationException("That area is unavailable. Refresh the area list.");
                bool changed = !string.Equals(_config.Area.Id, selected.Id, StringComparison.OrdinalIgnoreCase);
                if (!changed && _config.Tv.AreaSelectedOnTv) return;
                AreaSettings previous = _config.Area;
                bool previouslySelected = _config.Tv.AreaSelectedOnTv;
                _config.Area = new AreaSettings { Id = selected.Id, Name = selected.Name };
                _config.Tv.AreaSelectedOnTv = true;
                try { _save(_config); }
                catch
                {
                    _config.Area = previous;
                    _config.Tv.AreaSelectedOnTv = previouslySelected;
                    throw new ConfigurationException("Could not save the area choice. The previous area remains selected.");
                }
                if (!changed) return;
                _lightColours = null;
                _areaRevision++;
                _error = "";
                cancel = _session;
            }
            // Stop the old area before starting the selected one. Run retains
            // shared lights' original snapshots until they leave sync ownership.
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

        // Run owns originals across adjacent area sessions. Each light leaves this
        // scope only after its original state has been handed to bridge cleanup.
        private sealed class LightOwnership
        {
            public IBridgeClient Bridge;
            public readonly Dictionary<string, JObject> Originals = new Dictionary<string, JObject>();
        }

        private void RestoreOwned(LightOwnership ownership, IEnumerable<string> ids, CancellationToken token)
        {
            string[] selected = ids.ToArray();
            JObject[] states = selected.Select(id => ownership.Originals[id]).ToArray();
            if (states.Length == 0) return;
            try { ownership.Bridge.RestoreLightStates(states, token); }
            catch (BridgeIdentityException) { throw; }
            catch (Exception) { _log("Light restoration was incomplete."); }
            finally { foreach (string id in selected) ownership.Originals.Remove(id); }
        }

        private void ReleaseOwned(LightOwnership ownership)
        {
            if (ownership.Bridge == null) return;
            try
            {
                using (var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                    RestoreOwned(ownership, ownership.Originals.Keys, cleanup.Token);
            }
            finally { ownership.Bridge.Dispose(); ownership.Bridge = null; }
        }

        private bool CanHandOver(CancellationToken ownerToken, int sessionRevision)
        {
            lock (_gate)
                return !ownerToken.IsCancellationRequested && Control.Enabled
                    && Receiving && Control.HoldUntil <= _clock.Now
                    && _areaRevision != sessionRevision;
        }

        public void Run(CancellationToken token)
        {
            int attempt = 0;
            double[] backoff = { 1, 2, 5, 10, 20, 30 };
            var ownership = new LightOwnership();
            try
            {
                while (!token.IsCancellationRequested)
                {
                    if (!Control.Enabled || !Receiving || Control.HoldUntil > _clock.Now)
                        ReleaseOwned(ownership);
                    int areaRevision = Volatile.Read(ref _areaRevision);
                    try
                    {
                        SetState(Control.Enabled ? "waiting" : "off");
                        while (!token.IsCancellationRequested
                            && (!Control.Enabled || !Receiving))
                        {
                            ReleaseOwned(ownership);
                            _clock.WaitUntil(_clock.Now + 0.25, token, _frames.Changed);
                        }
                        token.ThrowIfCancellationRequested();
                        using (var session = CancellationTokenSource.CreateLinkedTokenSource(token))
                        {
                            string areaId;
                            int sessionRevision;
                            lock (_gate)
                            {
                                _session = session;
                                areaId = _config.Area.Id;
                                sessionRevision = _areaRevision;
                                if (!Control.Enabled) session.Cancel();
                            }
                            try
                            {
                                RunSession(session.Token, token, areaId, sessionRevision, ownership);
                                attempt = 0;
                            }
                            finally { lock (_gate) _session = null; }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        if (token.IsCancellationRequested) break;
                        if (!Control.Enabled || !Receiving || Control.HoldUntil > _clock.Now)
                            ReleaseOwned(ownership);
                    }
                    catch (BridgeIdentityException ex) { Fail(ex.Message); return; }
                    catch (ConfigurationException ex) { Fail(ex.Message); return; }
                    catch (Exception ex)
                    {
                        ReleaseOwned(ownership);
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
                            while (Control.Enabled && _clock.Now < deadline && areaRevision == Volatile.Read(ref _areaRevision))
                                _clock.WaitUntil(Math.Min(deadline, _clock.Now + 0.25), token);
                        }
                        catch (OperationCanceledException) { break; }
                        catch (ConfigurationException failure) { Fail(failure.Message); return; }
                    }
                }
            }
            finally { ReleaseOwned(ownership); }
            SetState("stopped");
        }

        private void RunSession(CancellationToken token, CancellationToken ownerToken, string areaId, int sessionRevision, LightOwnership ownership)
        {
            token.ThrowIfCancellationRequested();
            SetState("connecting");
            var startup = new SessionTiming(_clock, report => _startupReport = report, _log);
            startup.Begin("bridge");
            var trust = CreateTrust();
            if (ownership.Bridge == null) ownership.Bridge = _makeBridge(_config.Bridge, trust);
            IBridgeClient bridge = ownership.Bridge;
            bool handover = false, modified = false;
            bool carried = ownership.Originals.Count != 0;
            // Restart preparation after releasing a pending handover before a
            // playback wait. The next session snapshots again after that wait.
            Action beforeWait = carried ? (Action)(() => { throw new OperationCanceledException(); }) : null;
            try
            {
                bridge.VerifyIdentity(token);
                Channel[] channels;
                IReadOnlyList<string> ids;
                IReadOnlyList<JObject> previous;
                // Forget the previous room's lights until this session reads its own.
                _channels = null;
                while (true)
                {
                    // Read membership and new snapshots after panel release.
                    // A pending handover releases its originals before waiting.
                    WaitForPlayback(token, startup, beforeWait: beforeWait);
                    startup.Begin("area read");
                    JObject area = bridge.Area(areaId, token);
                    if ((string)area["status"] == "active")
                        throw new BridgeException("The entertainment area is already in use.");
                    foreach (JToken other in bridge.Areas(token))
                        if (other is JObject otherArea && (string)otherArea["status"] == "active")
                            throw new BridgeException("Another entertainment area is in use. Turn off sync on the other TV or device.");
                    channels = BridgeClient.ParseChannels(area);
                    _channels = channels;
                    ids = bridge.LightIdsFor(area, token);
                    using (var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                        RestoreOwned(ownership, ownership.Originals.Keys.Where(id => !ids.Contains(id)), cleanup.Token);
                    startup.Begin("snapshot");
                    string[] entering = ids.Where(id => !ownership.Originals.ContainsKey(id)).ToArray();
                    previous = entering.Length == 0 ? new JObject[0] : bridge.LightStates(entering, token);
                    token.ThrowIfCancellationRequested();
                    // A panel opened during those reads needs a new snapshot
                    // after it closes, before the first transition write.
                    if (Control.HoldUntil <= _clock.Now && Receiving) break;
                }
                bool startAttempted = false;
                var shutdown = new SessionTiming(_clock, report => _shutdownReport = report, _log, "stop");
                try
                {
                    // Snapshot before ANY write. The try covers transition
                    // writes and ambiguous start timeouts as well as streaming.
                    token.ThrowIfCancellationRequested();
                    foreach (JObject state in previous)
                    {
                        string id = (string)state["id"];
                        if (!string.IsNullOrEmpty(id) && !ownership.Originals.ContainsKey(id)) ownership.Originals.Add(id, state);
                    }
                    modified = true;
                    startup.Begin("prepare");
                    bridge.SetTransitionTimeZero(ids, token);
                    WaitForPlayback(token, startup, requireCapture: false, beforeWait: beforeWait);
                    token.ThrowIfCancellationRequested();
                    if (!Receiving) return;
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
                            new SenderLoop(_clock).Run(transport, _frames, channels, areaId,
                                _config.Output, Control, token, _log, () =>
                                {
                                    startup.Complete();
                                    SetState("streaming");
                                }, colours => _lightColours = new LightSnapshot(areaId, colours));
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
                            bool stopped = !startAttempted;
                            if (startAttempted)
                            {
                                shutdown.Begin("area stop");
                                try { bridge.SetStreaming(areaId, false, cleanup.Token); stopped = true; }
                                catch (BridgeIdentityException) { throw; }
                                catch (Exception) { _log("Could not stop the entertainment stream cleanly."); }
                            }
                            handover = stopped && token.IsCancellationRequested && CanHandOver(ownerToken, sessionRevision);
                            shutdown.Begin("restore");
                            if (!handover) RestoreOwned(ownership, ownership.Originals.Keys, cleanup.Token);
                            shutdown.Complete();
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (!modified && token.IsCancellationRequested)
                    handover = CanHandOver(ownerToken, sessionRevision);
                throw;
            }
            finally { if (!handover) ReleaseOwned(ownership); }
        }

        private void WaitForPlayback(CancellationToken token, SessionTiming startup, bool requireCapture = true, Action beforeWait = null)
        {
            while (Control.HoldUntil > _clock.Now || requireCapture && !Receiving)
            {
                beforeWait?.Invoke();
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

        private void SetState(string state) { _state = state; _log("Hue: " + state); }
        private void Fail(string message) { _error = message; SetState("error"); _log(message); }
    }
}

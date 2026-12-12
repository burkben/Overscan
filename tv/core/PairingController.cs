using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace TizenHueSync.Core
{
    /// <summary>A credential-free, immutable snapshot for the local control panel.</summary>
    public sealed class PairingStatus
    {
        public string Context { get; }
        public string Stage { get; }
        public bool Busy { get; }
        public string Message { get; }
        public string BridgeIp { get; }
        public string BridgesJson { get; }
        public string AreasJson { get; }
        public string RequestId { get; }
        internal PairingStatus(string context, string stage, bool busy, string message, string bridgeIp,
            PairingBridge[] bridges, EntertainmentArea[] areas, string requestId)
        {
            Context = context; Stage = stage; Busy = busy; Message = message; BridgeIp = bridgeIp;
            BridgesJson = JsonConvert.SerializeObject(bridges); AreasJson = EntertainmentArea.WriteList(areas);
            RequestId = requestId;
        }
    }

    /// <summary>
    /// Owns setup independently of capture. Network/stop work runs off the TV
    /// event thread. A pairing context rejects controls from the previous bridge.
    /// </summary>
    public sealed class PairingController
    {
        private readonly PairingStore _store;
        private readonly IHuePairingNetwork _network;
        private readonly Action<SyncConfiguration, Action<SyncConfiguration>> _start;
        private readonly Func<bool> _stop;
        private readonly TimeSpan _buttonWindow;
        private readonly object _gate = new object();
        private PairingRecord _record;
        private PairingBridge[] _bridges = new PairingBridge[0];
        private EntertainmentArea[] _areas = new EntertainmentArea[0];
        private CancellationTokenSource _cancel;
        private string _lastRequest, _stage, _message = "";
        private bool _busy, _resetting, _heldOff;
        private volatile PairingStatus _status;
        public PairingStatus Status { get { return _status; } }
        public Task Work { get; private set; } = Task.CompletedTask;

        /// <param name="startOff">
        /// Start the runtime with sync off even if it is saved on, without saving
        /// that; see <see cref="TakeHeldOff"/>. Otherwise sync keeps its saved value.
        /// </param>
        public PairingController(PairingStore store, IHuePairingNetwork network,
            Action<SyncConfiguration, Action<SyncConfiguration>> start, Func<bool> stop, TimeSpan? buttonWindow = null,
            bool startOff = false)
        {
            _store = store; _network = network; _start = start; _stop = stop;
            _buttonWindow = buttonWindow ?? TimeSpan.FromSeconds(30);
            try { _record = store.Load(); }
            catch (Exception)
            {
                _record = new PairingRecord();
                _message = "Saved setup could not be read. Find your bridge to set up again.";
            }
            _stage = SavedStage();
            if (_record.Ready)
            {
                if (startOff && _record.Configuration.Output.Enabled)
                {
                    _record.Configuration.Output.Enabled = false;
                    _heldOff = true;
                }
                StartRuntime();
            }
            Publish();
        }

        /// <summary>
        /// True once, when sync is saved on but this start held it off. The caller
        /// may then turn it back on; otherwise it stays off until the next Start.
        /// </summary>
        public bool TakeHeldOff() { lock (_gate) { bool held = _heldOff; _heldOff = false; return held; } }

        public bool AllowsControls(string context)
        { lock (_gate) return !_busy && _stage == "ready" && context == _record.Context; }

        public bool Request(string requestId, string context, string command, string value = null)
        {
            lock (_gate)
            {
                if (string.IsNullOrEmpty(requestId) || requestId.Length > 80 || context != _record.Context) return false;
                if (_lastRequest == requestId) return true;
                if (_busy) return false;
                _lastRequest = requestId;
                _busy = true; _resetting = command == "reset"; _message = "";
                _cancel = new CancellationTokenSource();
                // Discovery probes are bounded even on a noisy LAN. Pairing
                // has its own 30-second button window and can be retried.
                _cancel.CancelAfter(command == "discover" ? TimeSpan.FromSeconds(45) : command == "pair" ? _buttonWindow : TimeSpan.FromSeconds(20));
                if (_resetting) _stage = "resetting";
                Publish();
                Work = Task.Run(() => Run(command, value, _cancel.Token));
                return true;
            }
        }

        public void Cancel()
        {
            CancellationTokenSource cancel;
            lock (_gate) cancel = _resetting ? null : _cancel;
            try { cancel?.Cancel(); } catch (ObjectDisposedException) { }
        }

        private void Run(string command, string value, CancellationToken token)
        {
            try
            {
                switch (command)
                {
                    case "discover":
                        Require(!_record.HasCredentials);
                        _stage = "bridges"; Publish();
                        _bridges = _network.Discover(token);
                        if (_bridges.Length == 0) _message = "No bridges found. Check the network, search again, or enter its IP address.";
                        break;
                    case "choose":
                        Require(!_record.HasCredentials);
                        PairingBridge selected = Array.Find(_bridges, b => b.Id == value);
                        if (selected == null) throw new ConfigurationException("That bridge is no longer listed. Search again.");
                        Choose(selected, token);
                        break;
                    case "manual":
                        Require(!_record.HasCredentials);
                        Choose(_network.Probe(value, token), token);
                        break;
                    case "pair":
                        Require(_record.HasBridge && !_record.HasCredentials);
                        Pair(token);
                        LoadAreas(token);
                        break;
                    case "areas":
                        Require(_record.HasCredentials && !_record.Ready);
                        LoadAreas(token);
                        break;
                    case "area":
                        Require(_record.HasCredentials && !_record.Ready);
                        EntertainmentArea area = Array.Find(_areas, a => a.Id == value);
                        if (area == null) throw new ConfigurationException("That room is no longer listed. Refresh rooms.");
                        var ready = PairingStore.Copy(_record);
                        ready.Configuration.Area = new AreaSettings { Id = area.Id, Name = area.Name };
                        ready.Configuration.Tv.AreaSelectedOnTv = true;
                        Save(ready, token);
                        StartRuntime();
                        _stage = "ready";
                        break;
                    case "reset": Reset(); break;
                    default: throw new ConfigurationException("Unknown setup action. Reopen the app.");
                }
            }
            catch (OperationCanceledException)
            {
                _message = command == "pair" && !_record.HasCredentials
                    ? "Pairing wasn't completed."
                    : "Setup stopped. You can try again.";
                if (_record.HasCredentials) _stage = SavedStage();
            }
            catch (Exception ex)
            {
                _message = ex is ConfigurationException || ex is BridgeException
                    ? ex.Message : "Setup could not finish. Check the bridge and try again.";
                if (_stage == "resetting") _stage = SavedStage();
            }
            finally
            {
                lock (_gate)
                {
                    _busy = false; _resetting = false;
                    _cancel.Dispose(); _cancel = null;
                    Publish();
                }
            }
        }

        private void Choose(PairingBridge bridge, CancellationToken token)
        {
            var next = PairingStore.Copy(_record);
            next.Configuration.Bridge = new BridgeSettings { Id = bridge.Id, Ip = bridge.Ip };
            next.Configuration.Area = new AreaSettings();
            Save(next, token);
            _stage = "button";
        }

        private void Pair(CancellationToken token)
        {
            _stage = "button"; Publish();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    BridgeCredentials credentials = _network.Pair(_record.Configuration.Bridge, pin =>
                    {
                        var pinned = PairingStore.Copy(_record);
                        pinned.Configuration.Bridge.CertificateSha256 = pin;
                        Save(pinned, token);
                    }, token);
                    var paired = PairingStore.Copy(_record);
                    paired.Configuration.Bridge.Username = credentials.Username;
                    paired.Configuration.Bridge.ClientKey = credentials.ClientKey;
                    Save(paired, token);
                    _stage = "areas"; Publish();
                    return;
                }
                catch (LinkButtonNotPressedException)
                {
                    if (token.WaitHandle.WaitOne(1000)) token.ThrowIfCancellationRequested();
                }
            }
        }

        private void LoadAreas(CancellationToken token)
        {
            _stage = "areas"; Publish();
            _areas = _network.Areas(_record.Configuration.Bridge, token);
            if (_areas.Length == 0) _message = "Create an Entertainment area in the Hue phone app, then choose Refresh rooms.";
        }

        private void Reset()
        {
            // Once confirmed, cleanup runs to completion even if the UI closes.
            // The platform must join the old sender AND capture before returning.
            if (!_stop())
            {
                _stage = "reset_failed";
                throw new ConfigurationException("Sync is still shutting down. Your pairing was kept. Wait a moment, then try again.");
            }
            if (_record.Ready) _record = _store.Load(); // includes the persisted off/colour/brightness settings
            var fresh = new PairingRecord();
            fresh.Configuration.Tv.ColourMode = _record.Configuration.Tv.ColourMode;
            fresh.Configuration.Tv.Brightness = _record.Configuration.Tv.Brightness;
            fresh.Configuration.Tv.AlternativeVideoCapture = _record.Configuration.Tv.AlternativeVideoCapture;
            fresh.Configuration.Tv.ResumeOnWake = _record.Configuration.Tv.ResumeOnWake;
            try { _store.Save(fresh); }
            catch
            {
                // A failed reset keeps a usable, stopped old configuration.
                if (_record.Ready)
                {
                    _record.Configuration.Output.Enabled = false;
                    StartRuntime();
                }
                throw;
            }
            _record = fresh;
            _bridges = new PairingBridge[0]; _areas = new EntertainmentArea[0];
            _stage = "welcome";
        }

        private void StartRuntime()
        {
            string context = _record.Context;
            _start(PairingStore.Copy(_record).Configuration, config => _store.SaveConfiguration(context, config));
        }
        private void Save(PairingRecord next, CancellationToken token)
        {
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                _store.Save(next); _record = next;
            }
        }
        private string SavedStage() { return _record.Ready ? "ready" : _record.HasCredentials ? "areas" : _record.HasBridge ? "button" : "welcome"; }
        private static void Require(bool condition)
        { if (!condition) throw new ConfigurationException("Setup has changed. Reopen the app to continue."); }
        private void Publish()
        {
            lock (_gate) _status = new PairingStatus(_record.Context, _stage, _busy, _message,
                _record.Configuration.Bridge.Ip, _bridges, _areas, _lastRequest);
        }
    }
}

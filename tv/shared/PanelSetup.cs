using System;
using System.Linq;
using Newtonsoft.Json;
using TizenHueSync.Core;

namespace TizenHueSync.Panel
{
    internal sealed class PanelSetup
    {
        public string Context { get; private set; } = "";
        public string Stage { get; private set; } = "ready";
        public string Message { get; private set; } = "";
        public string BridgeIp { get; private set; } = "";
        public PairingBridge[] Bridges { get; private set; } = new PairingBridge[0];
        public EntertainmentArea[] Areas { get; private set; } = new EntertainmentArea[0];
        public bool Busy { get { return _busy || _pendingId != null || _cancel; } }
        public bool Ready { get { return Stage == "ready" && !Busy; } }
        private bool _busy, _cancel;
        private string _pendingId, _action, _value;

        // True means the old Room/Start intents must also be discarded.
        public bool ReadStatus(Func<string, string> read)
        {
            string context = read("setup_context");
            // A dependency-load failure may occur before the setup store exists.
            // Preserve the safe startup diagnostic instead of hiding it behind a parser error.
            if (string.IsNullOrEmpty(context) && read("state") == "error") return false;
            if (!Guid.TryParseExact(context, "D", out _)) throw new FormatException();
            bool changed = context != Context;
            if (changed) { _pendingId = null; _cancel = false; }
            Context = context; Stage = read("setup_stage");
            if (!new[] { "ready", "welcome", "bridges", "button", "areas", "resetting", "reset_failed" }.Contains(Stage)) throw new FormatException();
            _busy = read("setup_busy") == "true";
            Message = read("setup_message"); BridgeIp = read("setup_bridge_ip");
            Bridges = JsonConvert.DeserializeObject<PairingBridge[]>(read("setup_bridges"),
                new JsonSerializerSettings { MaxDepth = 8, TypeNameHandling = TypeNameHandling.None }) ?? new PairingBridge[0];
            Areas = EntertainmentArea.ReadList(read("setup_areas"));
            if (_pendingId == read("setup_request")) _pendingId = null;
            if (!_busy && _pendingId == null) _cancel = false;
            return changed;
        }

        public void Request(string action, string value)
        {
            if (Busy || Context.Length == 0) return;
            _pendingId = Guid.NewGuid().ToString("D"); _action = action; _value = value;
        }
        public void Cancel() { _pendingId = null; _cancel = true; }
        public void WriteRequest(Action<string, string> add)
        {
            if (Context.Length == 0) return;
            add("setup_context", Context);
            if (_cancel) add("setup_cancel", "true");
            else if (_pendingId != null)
            {
                add("setup_request", _pendingId); add("setup_action", _action);
                if (!string.IsNullOrEmpty(_value)) add("setup_value", _value);
            }
        }
        public void WriteContext(Action<string, string> add)
        { if (Context.Length != 0) add("setup_context", Context); }
    }
}

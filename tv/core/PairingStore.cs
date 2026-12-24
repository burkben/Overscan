using System;
using Newtonsoft.Json;

namespace TizenHueSync.Core
{
    // Private persistence only. Never serialize this record into logs, UI, or AppControl.
    public sealed class PairingRecord
    {
        public int Schema { get; set; } = 1;
        public string Context { get; set; } = Guid.NewGuid().ToString("D");
        public SyncConfiguration Configuration { get; set; } = new SyncConfiguration
            // Match the tested native-TV preset; the general core/Python
            // default remains absolute and the mapping algorithm is unchanged.
            { Output = new OutputSettings { Enabled = false, Fit = ZoneMap.FitStretch } };
        [JsonIgnore] public bool HasBridge { get { return Configuration.Bridge.Id != null; } }
        [JsonIgnore] public bool HasCredentials { get { return Configuration.Bridge.Username != null; } }
        [JsonIgnore] public bool Ready { get { return Configuration.Area.Id != null; } }
        public void Validate()
        {
            if (Schema != 1 || !Guid.TryParseExact(Context, "D", out _) || Configuration == null)
                throw new ConfigurationException("Saved pairing could not be read. Run setup again.");
            Configuration.ValidateSetup();
            if (HasCredentials && !SyncConfiguration.IsHex(Configuration.Bridge.CertificateSha256, 64))
                throw new ConfigurationException("Saved pairing has no certificate pin. Run setup again.");
            if (Ready) Configuration.Validate();
            else if (Configuration.Output.Enabled)
                throw new ConfigurationException("Incomplete setup cannot enable sync.");
        }
    }

    /// <summary>One atomic TV Preference value; public packages never import seeds.</summary>
    public sealed class PairingStore
    {
        private readonly Func<string> _read;
        private readonly Action<string> _write;
        private readonly object _gate = new object();
        private PairingRecord _current;
        public PairingStore(Func<string> read, Action<string> write) { _read = read; _write = write; }

        public PairingRecord Load()
        {
            lock (_gate)
            {
                if (_current != null) return Copy(_current);
                try
                {
                    string json = _read();
                    var record = json == null ? new PairingRecord() : Decode(json, true);
                    record.Validate();
                    _current = record;
                    return Copy(record);
                }
                catch (JsonException) { throw new ConfigurationException("Saved pairing could not be read. Run setup again."); }
            }
        }

        public void Save(PairingRecord record)
        {
            lock (_gate)
            {
                record.Validate();
                string json = JsonConvert.SerializeObject(record);
                try { _write(json); }
                catch (Exception) { throw new ConfigurationException("Could not save pairing on this TV. Try again."); }
                _current = Decode(json);
            }
        }

        public void SaveConfiguration(string context, SyncConfiguration configuration)
        {
            lock (_gate)
            {
                if (_current == null || _current.Context != context || !_current.Ready)
                    throw new ConfigurationException("This pairing has been replaced. Reopen the menu.");
                var next = Copy(_current);
                next.Configuration = configuration;
                Save(next);
            }
        }

        internal static PairingRecord Copy(PairingRecord value) { return Decode(JsonConvert.SerializeObject(value)); }
        private static PairingRecord Decode(string json, bool stored = false)
        {
            return JsonConvert.DeserializeObject<PairingRecord>(json, stored ? SyncConfiguration.StoredSettings()
                : new JsonSerializerSettings { MaxDepth = 32, TypeNameHandling = TypeNameHandling.None })
                ?? throw new ConfigurationException("Saved pairing could not be read. Run setup again.");
        }
    }
}

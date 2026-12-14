using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TizenHueSync.Core
{
    /// <summary>Pure, testable import/persistence rules; the TV supplies Preference access.</summary>
    public sealed class ConfigurationStore
    {
        private readonly Func<string> _read;
        private readonly Action<string> _write;
        private readonly object _gate = new object();
        private string _revision;
        public ConfigurationStore(Func<string> read, Action<string> write) { _read = read; _write = write; }

        public SyncConfiguration Load(string provisioningJson = null)
        {
            lock (_gate)
            {
                try
                {
                    string saved = _read();
                    JObject stored = saved == null ? null : JObject.Parse(saved);
                    JObject seed = provisioningJson == null ? null : JObject.Parse(provisioningJson);
                    if (seed != null && (stored == null || (string)seed["provisioning_id"] != (string)stored["provisioning_id"]))
                    {
                        if (!Guid.TryParse((string)seed["provisioning_id"], out _))
                            throw new ConfigurationException("Invalid provisioning revision.");
                        var imported = SyncConfiguration.Parse(seed["configuration"]?.ToString());
                        if (stored != null)
                        {
                            var previous = SyncConfiguration.Parse(stored["configuration"]?.ToString());
                            imported.Output.Enabled = previous.Output.Enabled;
                            imported.Tv.ColourMode = previous.Tv.ColourMode;
                            imported.Tv.ResponseMode = previous.Tv.ResponseMode;
                            imported.Tv.Brightness = previous.Tv.Brightness;
                            imported.Tv.AlternativeVideoCapture = previous.Tv.AlternativeVideoCapture;
                            imported.Tv.ResumeOnWake = previous.Tv.ResumeOnWake;
                            imported.Tv.ArtModePolicy = previous.Tv.ArtModePolicy;
                            // A new private build must not reset the downstairs TV
                            // to the area selected in the laptop's pairing file.
                            if (previous.Tv.AreaSelectedOnTv
                                && string.Equals(imported.Bridge.Id, previous.Bridge.Id, StringComparison.OrdinalIgnoreCase))
                            {
                                imported.Area = previous.Area;
                                imported.Tv.AreaSelectedOnTv = true;
                            }
                        }
                        _revision = (string)seed["provisioning_id"];
                        Save(imported);
                        return imported;
                    }
                    if (stored == null)
                        throw new ConfigurationException("No Hue configuration. Install a package provisioned with the Python pairing file.");
                    _revision = (string)stored["provisioning_id"];
                    return SyncConfiguration.Parse(stored["configuration"]?.ToString());
                }
                catch (JsonException) { throw new ConfigurationException("Invalid saved Hue configuration."); }
            }
        }

        public void Save(SyncConfiguration config)
        {
            lock (_gate)
            {
                var envelope = new JObject
                {
                    ["provisioning_id"] = _revision,
                    ["configuration"] = JObject.Parse(config.Serialize())
                };
                _write(envelope.ToString(Formatting.None));
            }
        }
    }
}

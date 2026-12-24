using System;
using System.Linq;
using System.Net;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TizenHueSync.Core
{
    public sealed class ConfigurationException : Exception
    {
        public ConfigurationException(string message) : base(message) { }
    }

    /// <summary>
    /// Imports the existing Python pairing file. Unknown host-only settings are
    /// ignored; credentials are never included in status or diagnostic output.
    /// Persistence is supplied by the platform (Tizen Preference on the TV).
    /// </summary>
    public sealed class SyncConfiguration
    {
        [JsonProperty("bridge")] public BridgeSettings Bridge { get; set; } = new BridgeSettings();
        [JsonProperty("area")] public AreaSettings Area { get; set; } = new AreaSettings();
        [JsonProperty("input")] public InputSettings Input { get; set; } = new InputSettings();
        [JsonProperty("output")] public OutputSettings Output { get; set; } = new OutputSettings();
        [JsonProperty("tv")] public TvSettings Tv { get; set; } = new TvSettings();

        public static SyncConfiguration Parse(string json) { return Parse(json, false); }

        internal static SyncConfiguration ParseStored(string json) { return Parse(json, true); }

        internal static JsonSerializerSettings StoredSettings()
        {
            var settings = new JsonSerializerSettings { MaxDepth = 32, TypeNameHandling = TypeNameHandling.None };
            settings.Converters.Add(new StoredCalibrationConverter());
            return settings;
        }

        private sealed class StoredCalibrationConverter : JsonConverter
        {
            public override bool CanConvert(Type type) { return type == typeof(StripCalibration); }
            public override bool CanWrite { get { return false; } }
            public override object ReadJson(JsonReader reader, Type type, object existing, JsonSerializer serializer)
            {
                // Recovery is restricted to an optional profile in persisted settings.
                // Invalid outer JSON and required configuration still fail their owners.
                JToken value = JToken.Load(reader);
                try { return value.ToObject<StripCalibration>(); }
                catch (JsonException) { return null; }
                catch (ConfigurationException) { return null; }
            }
            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
            { throw new NotSupportedException(); }
        }

        private static SyncConfiguration Parse(string json, bool stored)
        {
            if (string.IsNullOrWhiteSpace(json)) throw new ConfigurationException("Missing Hue configuration.");
            SyncConfiguration config;
            try
            {
                config = JsonConvert.DeserializeObject<SyncConfiguration>(json, stored ? StoredSettings()
                    : new JsonSerializerSettings { MaxDepth = 32, TypeNameHandling = TypeNameHandling.None });
            }
            catch (JsonException) { throw new ConfigurationException("Invalid Hue configuration JSON."); }
            if (config == null) throw new ConfigurationException("Missing Hue configuration.");
            config.Validate();
            return config;
        }

        /// <summary>Contains secrets. Only pass to private configuration storage.</summary>
        public string Serialize() { return JsonConvert.SerializeObject(this); }

        public void Validate()
        { Validate(true, true); }

        // Setup is persisted before credentials and an area exist. The ready
        // controller still uses the original, strict validation above.
        internal void ValidateSetup() { Validate(false, false); }

        private void Validate(bool requirePairing, bool requireArea)
        {
            if (Bridge == null || Area == null || Input == null || Output == null || Tv == null)
                throw new ConfigurationException("Hue configuration sections must be objects.");
            if (!ColourModes.IsValid(Tv.ColourMode))
                throw new ConfigurationException("tv.colour_mode must be average or dominant.");
            if (!ResponseModes.IsValid(Tv.ResponseMode))
                throw new ConfigurationException("Choose Current, Direct or Output-clocked response.");
            Tv.StripCalibration?.Validate();
            bool hasBridge = requirePairing || Bridge.Id != null || Bridge.Ip != null;
            bool hasKeys = requirePairing || Bridge.Username != null || Bridge.ClientKey != null;
            if (hasBridge && !IPAddress.TryParse(Bridge.Ip, out _))
                throw new ConfigurationException("The saved bridge address is invalid. Pair again.");
            if (hasBridge && !IsHex(Bridge.Id, 16))
                throw new ConfigurationException("bridge.id must be the 16-character Hue bridge ID.");
            if (hasKeys && (string.IsNullOrWhiteSpace(Bridge.Username) || Bridge.Username.Length > 128 || Bridge.Username.Any(c => c < 33 || c > 126)))
                throw new ConfigurationException("Missing or invalid bridge username. Pair again.");
            if (hasKeys && !IsHex(Bridge.ClientKey, 32))
                throw new ConfigurationException("bridge.clientkey must contain 32 hexadecimal characters.");
            if (hasKeys && !hasBridge) throw new ConfigurationException("Missing bridge identity. Pair again.");
            if (!string.IsNullOrEmpty(Bridge.CertificateSha256) && !IsHex(Bridge.CertificateSha256, 64))
                throw new ConfigurationException("bridge.cert_sha256 must be a SHA-256 fingerprint.");
            if ((requireArea || Area.Id != null) && !Guid.TryParseExact(Area.Id, "D", out _))
                throw new ConfigurationException("Choose an Entertainment area first.");
            if (Area.Id != null && !hasKeys) throw new ConfigurationException("Pair with a bridge before choosing a room.");
            if (Bridge.HttpsPort < 1 || Bridge.HttpsPort > 65535 || Bridge.StreamPort < 1 || Bridge.StreamPort > 65535)
                throw new ConfigurationException("Bridge ports must be between 1 and 65535.");
            if (Bridge.HttpTimeoutMs < 1 || Bridge.HandshakeTimeoutMs < 1)
                throw new ConfigurationException("Bridge timeouts must be positive.");
            if (!Finite(Output.RateHz) || Output.RateHz <= 0 || Output.RateHz > 25)
                throw new ConfigurationException("output.rate_hz must be greater than zero and at most 25.");
            if (!Finite(Output.KeepaliveHz) || Output.KeepaliveHz <= 0 || Output.KeepaliveHz > Output.RateHz)
                throw new ConfigurationException("output.keepalive_hz must be positive and at most rate_hz.");
            if (!Finite(Output.Brightness) || Output.Brightness < 0 || Output.Brightness > 1)
                throw new ConfigurationException("output.brightness must be between 0 and 1.");
            if (!Finite(Output.Sigma) || Output.Sigma <= 0)
                throw new ConfigurationException("output.sigma must be positive.");
            if (Output.Fit != ZoneMap.FitAbsolute && Output.Fit != ZoneMap.FitStretch)
                throw new ConfigurationException("output.fit must be absolute or stretch.");
            if (!Finite(Output.IdleAfterSeconds) || Output.IdleAfterSeconds <= 0
                || !Finite(Output.IdleFadeMs) || Output.IdleFadeMs < 0
                || !Finite(Output.ReleaseAfterIdleSeconds) || Output.ReleaseAfterIdleSeconds < 0
                || !Finite(Output.StatsIntervalSeconds) || Output.StatsIntervalSeconds <= 0)
                throw new ConfigurationException("Invalid idle, fade, release, or statistics interval.");
        }

        internal static bool Finite(double v) { return !double.IsNaN(v) && !double.IsInfinity(v); }
        internal static bool IsHex(string text, int length)
        {
            return text != null && text.Length == length && text.All(c =>
                (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'));
        }
    }

    public sealed class TvSettings
    {
        [JsonProperty("strip_calibration", NullValueHandling = NullValueHandling.Ignore)]
        public StripCalibration StripCalibration { get; set; }
        [JsonProperty("response_mode")] public string ResponseMode { get; set; } = ResponseModes.Default;
        [JsonProperty("colour_mode")] public string ColourMode { get; set; } = ColourModes.Average;
        private string _brightness = BrightnessLevels.Default;
        /// <summary>
        /// A BrightnessLevels name, chosen in the TV menu. Separate from
        /// output.brightness, the Python service's 0..1 master scale, which
        /// still applies on top and cannot brighten.
        ///
        /// Unlike the other choices here, a name this version does not know
        /// reads as the default instead of failing validation. The levels are
        /// expected to be retuned, and a name saved by another version must
        /// not leave a TV with a pairing it can neither load nor reset.
        /// </summary>
        [JsonProperty("brightness")]
        public string Brightness
        {
            get { return _brightness; }
            set { _brightness = BrightnessLevels.IsValid(value) ? value : BrightnessLevels.Default; }
        }
        [JsonProperty("alternative_video_capture")] public bool AlternativeVideoCapture { get; set; }
        [JsonProperty("area_selected_on_tv")] public bool AreaSelectedOnTv { get; set; }
        /// <summary>
        /// The lights are always released when the TV's screen turns off. With
        /// this on, sync starts again by itself when the screen comes back;
        /// off, it waits until the Overscan menu is opened.
        /// </summary>
        [JsonProperty("resume_on_wake")] public bool ResumeOnWake { get; set; }
        private string _afterSync = RestoreMode.Automatic;
        [JsonProperty("after_sync")]
        public string AfterSync
        {
            get { return _afterSync; }
            set { _afterSync = RestoreMode.IsValid(value) ? value : RestoreMode.Automatic; }
        }
        private string _artModePolicy = ArtMode.KeepSyncing;
        [JsonProperty("art_mode_policy")]
        public string ArtModePolicy
        {
            get { return _artModePolicy; }
            set { _artModePolicy = ArtMode.IsValid(value) ? value : ArtMode.KeepSyncing; }
        }

        // AreaSelectedOnTv belongs to the bridge and is handled separately.
        internal void CopyPreferencesFrom(TvSettings source)
        {
            ColourMode = source.ColourMode;
            ResponseMode = source.ResponseMode;
            Brightness = source.Brightness;
            AlternativeVideoCapture = source.AlternativeVideoCapture;
            ResumeOnWake = source.ResumeOnWake;
            ArtModePolicy = source.ArtModePolicy;
            AfterSync = source.AfterSync;
        }
    }

    public sealed class BridgeSettings
    {
        [JsonProperty("ip")] public string Ip { get; set; }
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("username")] public string Username { get; set; }
        [JsonProperty("clientkey")] public string ClientKey { get; set; }
        [JsonProperty("cert_sha256")] public string CertificateSha256 { get; set; }
        [JsonProperty("https_port")] public int HttpsPort { get; set; } = 443;
        [JsonProperty("stream_port")] public int StreamPort { get; set; } = 2100;
        [JsonProperty("http_timeout_ms")] public int HttpTimeoutMs { get; set; } = 6000;
        [JsonProperty("handshake_timeout_ms")] public int HandshakeTimeoutMs { get; set; } = 10000;
    }

    public sealed class AreaSettings
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
    }

    public sealed class InputSettings
    {
        [JsonProperty("repair_unwritten_zones")] public bool RepairUnwrittenZones { get; set; } = true;
    }

    public sealed class OutputSettings
    {
        [JsonProperty("enabled")] public bool Enabled { get; set; } = true;
        [JsonProperty("rate_hz")] public double RateHz { get; set; } = 25;
        [JsonProperty("send_on_arrival")] public bool SendOnArrival { get; set; } = true;
        [JsonProperty("keepalive_hz")] public double KeepaliveHz { get; set; } = 5;
        [JsonProperty("brightness")] public double Brightness { get; set; } = 1;
        [JsonProperty("sigma")] public double Sigma { get; set; } = ZoneMap.DefaultSigma;
        [JsonProperty("blend_in_linear")] public bool BlendInLinear { get; set; } = true;
        [JsonProperty("fit")] public string Fit { get; set; } = ZoneMap.FitAbsolute;
        [JsonProperty("idle_after_s")] public double IdleAfterSeconds { get; set; } = 3;
        [JsonProperty("idle_fade_ms")] public double IdleFadeMs { get; set; } = 1000;
        [JsonProperty("release_after_idle_s")] public double ReleaseAfterIdleSeconds { get; set; } = 60;
        [JsonProperty("stats_interval_s")] public double StatsIntervalSeconds { get; set; } = 30;
    }
}

using System;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TizenHueSync.Core;

namespace HueSyncProbe
{
    /// <summary>Responses sent only after Digest authentication.</summary>
    sealed class ApiReply
    {
        public readonly string Status, Json;
        public ApiReply(JObject body, string status = "200 OK")
        { Status = status; Json = body.ToString(Formatting.None); }

        public static ApiReply Error(string message, string status = "409 Conflict")
        { return new ApiReply(new JObject { ["error"] = message }, status); }
    }

    /// <summary>
    /// Paired clients use the same validated controls and restoration path
    /// as the TV. Never serialize the configuration, bridge messages, device
    /// credentials, channel layout or light IDs into an API response.
    /// </summary>
    static class ApiSettings
    {
        public static ApiReply Handle(NativeSyncService sync, CancellationToken token, string path)
        {
            if (sync == null || token.IsCancellationRequested)
                return ApiReply.Error("open Overscan on the TV to finish setup");
            if (path == "/v1/settings") return Read(sync, token);

            // Digest qop=auth covers method and request target. The entire
            // change is in that target, with no unsigned body to interpret.
            string[] parts = path.Split('/');
            if (parts.Length == 4 && parts[2] == "art-mode")
            {
                string state = parts[3];
                if (state != "on" && state != "off" && state != "unknown") return Invalid();
                if (!sync.ObserveArtMode(ArtMode.External, state == "unknown" ? (bool?)null : state == "on"))
                    return ApiReply.Error("the TV must be awake with Pause via API selected in Art Mode");
                return new ApiReply(new JObject { ["art_mode"] = state, ["art_paused"] = sync.ArtPaused });
            }
            if (parts.Length != 5 || parts[2] != "settings") return Invalid();
            string field = parts[3], value = parts[4];
            switch (field)
            {
                case "brightness":
                    if (!BrightnessLevels.IsValid(value)) return Invalid();
                    sync.SetBrightness(value);
                    break;
                case "colour_mode":
                    if (!ColourModes.IsValid(value)) return Invalid();
                    sync.SetColourMode(value);
                    break;
                case "response_mode":
                    if (!ResponseModes.IsValid(value)) return Invalid();
                    sync.SetResponseMode(value);
                    break;
                case "area_id":
                    if (value.Length != 36 || !Guid.TryParseExact(value, "D", out _)) return Invalid();
                    sync.RequestAreas(token);
                    if (sync.AreasLoading && sync.Areas.Count == 0)
                        return ApiReply.Error("loading rooms. Retry after GET /v1/settings shows ready");
                    if (sync.AreasError != "") return ApiReply.Error("rooms unavailable. Check the Hue Bridge and refresh Room on the TV");
                    try { sync.SelectArea(value); }
                    catch (ConfigurationException ex) { return ApiReply.Error(ex.Message); }
                    value = sync.AreaId;
                    break;
                default: return Invalid();
            }
            return new ApiReply(new JObject { [field] = value, ["saved"] = field == "area_id" || sync.SettingsWarning == "" });
        }

        private static ApiReply Invalid()
        { return ApiReply.Error("invalid setting or value. See GET /v1/settings", "400 Bad Request"); }

        private static ApiReply Read(NativeSyncService sync, CancellationToken token)
        {
            sync.RequestAreas(token);
            bool loading = sync.AreasLoading;
            var areas = new JArray();
            foreach (var area in sync.Areas)
                areas.Add(new JObject { ["id"] = area.Id, ["name"] = area.Name });
            return new ApiReply(new JObject
            {
                ["brightness"] = sync.Control.Brightness,
                ["colour_mode"] = sync.Control.ColourMode,
                ["response_mode"] = sync.Control.ResponseMode,
                ["area_id"] = sync.AreaId,
                ["areas"] = areas,
                ["areas_state"] = areas.Count > 0 ? "ready" : loading ? "loading" : "unavailable",
                ["choices"] = new JObject
                {
                    ["brightness"] = new JArray(BrightnessLevels.All),
                    ["colour_mode"] = new JArray(ColourModes.Average, ColourModes.Dominant),
                    ["response_mode"] = new JArray(ResponseModes.Current, ResponseModes.Direct, ResponseModes.OutputClocked, ResponseModes.Fast)
                },
                ["resume_on_wake"] = sync.ResumeOnWake,
                ["screen"] = ScreenState.Current(),
                ["art_mode_policy"] = sync.ArtModePolicy,
                ["art_mode"] = sync.ArtStatus,
                ["art_seen"] = sync.ArtSeen,
                ["art_paused"] = sync.ArtPaused
            });
        }
    }
}

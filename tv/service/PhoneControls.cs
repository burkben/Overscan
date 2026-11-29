using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using TizenHueSync.Core;

namespace HueSyncProbe
{
    /// <summary>Phone settings share the native controls and the local API's authentication.</summary>
    internal static class PhoneControls
    {
        public static bool IsSetting(string path)
        {
            return path == "/brightness" || path == "/intensity" || path == "/colour-mode"
                || path == "/response-mode" || path == "/area";
        }

        public static void Apply(NativeSyncService sync, string path, string body)
        {
            string field = path == "/brightness" ? "brightness" : path == "/intensity" ? "intensity"
                : path == "/colour-mode" ? "colour_mode" : path == "/response-mode" ? "response_mode"
                : path == "/area" ? "area_id" : null;
            if (field == null) throw new ConfigurationException("Unknown setting.");
            const string space = "[ \\t\\r\\n]*";
            string literal = field == "intensity" ? "(?<value>0|[1-9][0-9]*)"
                : field == "area_id" ? "\"(?<value>[0-9a-fA-F-]+)\"" : "\"(?<value>[a-z-]+)\"";
            // The bounded, single-field grammar rejects duplicate fields and JSON extensions.
            Match match = Regex.Match(body, "\\A" + space + "\\{" + space + "\"" + field + "\"" + space
                + ":" + space + literal + space + "\\}" + space + "\\z", RegexOptions.CultureInvariant);
            if (!match.Success) throw new ConfigurationException("Send one supported control field.");
            string value = match.Groups["value"].Value;
            switch (field)
            {
                case "intensity":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int intensity)
                        || intensity < BrightnessLevels.MinIntensity || intensity > BrightnessLevels.MaxIntensity)
                        throw new ConfigurationException("Choose an intensity from 0 to 100.");
                    sync.SetBrightness(BrightnessLevels.FromIntensity(intensity));
                    break;
                case "brightness":
                    if (!BrightnessLevels.All.Contains(value)) throw new ConfigurationException("Choose one of the listed brightness presets.");
                    sync.SetBrightness(value);
                    break;
                case "colour_mode":
                    if (!ColourModes.IsValid(value)) throw new ConfigurationException("Choose a listed color style.");
                    sync.SetColourMode(value);
                    break;
                case "response_mode":
                    if (!ResponseModes.IsValid(value)) throw new ConfigurationException("Choose a listed response mode.");
                    sync.SetResponseMode(value);
                    break;
                case "area_id":
                    if (!Guid.TryParseExact(value, "D", out _)) throw new ConfigurationException("Choose an entertainment area from the list.");
                    sync.SelectArea(value);
                    break;
            }
        }

        public static JObject Snapshot(NativeSyncService sync, bool available, string message)
        {
            string brightness = sync?.Control.Brightness;
            return JObject.FromObject(new
            {
                available, brightness, message, warning = sync?.SettingsWarning ?? "",
                colour_mode = sync?.Control.ColourMode ?? ColourModes.Average,
                response_mode = sync?.Control.ResponseMode ?? ResponseModes.Default,
                intensity = brightness == null ? (int?)null : BrightnessLevels.Intensity(brightness),
                intensity_min = BrightnessLevels.MinIntensity, intensity_max = BrightnessLevels.MaxIntensity, intensity_step = 1,
                area_id = sync?.AreaId, areas_error = sync?.AreasError ?? "",
                areas = (sync?.Areas ?? new EntertainmentArea[0]).Select(a => new { value = a.Id, label = a.Name }).ToArray(),
                levels = BrightnessLevels.All.Select(value => new { value, label = BrightnessLevels.Label(value), intensity = BrightnessLevels.Intensity(value) }).ToArray(),
                colour_modes = new[] { new { value = ColourModes.Average, label = "Average" },
                    new { value = ColourModes.Dominant, label = "Dominant (experimental)" } },
                response_modes = new[] { ResponseModes.Current, ResponseModes.Direct, ResponseModes.OutputClocked, ResponseModes.Fast }
                    .Select(value => new { value, label = ResponseModes.Label(value) }).ToArray()
            });
        }
    }
}

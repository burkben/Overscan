using System;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace TizenHueSync.Core
{
    /// <summary>One final, bridge-reported result per lamp. No identifiers leave the session.</summary>
    public sealed class LightRestoreResult
    {
        public int Confirmed { get; private set; }
        private string _white = "";
        private bool _retried;
        private int _priority;

        internal void Record(JObject saved, JObject actual, bool matched, bool retried)
        {
            if (matched) Confirmed++;
            _retried |= retried;
            // Show one white lamp in the limited space on the TV. A mismatch
            // takes priority over an example that succeeded.
            int priority = !matched ? 3 : retried ? 2 : 1;
            if (priority <= _priority || (bool?)saved["on"] != true) return;
            string before = White(saved), after = White(actual);
            if (before == null && after == null) return;
            _white = ", saved " + (before ?? "color") + ", read " + (after ?? Reading(actual));
            _priority = priority;
        }

        private static string White(JObject state)
        {
            if (state == null || (bool?)state["on"] != true || (bool?)state["streaming"] == true
                || state["gradient"] is JObject || state["mirek"]?.Type != JTokenType.Integer) return null;
            double mirek = (double)state["mirek"];
            return mirek >= 40 && mirek <= 1000
                ? Math.Round(1000000 / mirek).ToString(CultureInfo.InvariantCulture) + " K" : null;
        }

        private static string Reading(JObject actual)
        {
            if (actual == null) return "unknown";
            if ((bool?)actual["streaming"] == true) return "in use";
            if ((bool?)actual["on"] == false) return "off";
            return actual["xy"] is JObject || actual["gradient"] is JObject ? "color" : "unknown";
        }

        public string Report(int count)
        {
            return "Last restore: bridge confirmed " + Confirmed + " of " + count
                + (count == 1 ? " light" : " lights") + _white + (_retried ? " (retried)" : "");
        }
    }

    /// <summary>
    /// The writable part of a Hue gradient and the comparison used after
    /// hand-off. Keep capability fields and bridge metadata out of PUTs.
    /// </summary>
    internal static class LightRestoration
    {
        internal static JObject Gradient(JObject resource)
        {
            if (!(resource?["points"] is JArray points) || points.Count < 2) return null;
            var saved = new JArray();
            foreach (var item in points)
            {
                var xy = ((item as JObject)?["color"] as JObject)?["xy"] as JObject;
                double x = Number(xy?["x"]), y = Number(xy?["y"]);
                if (!(x >= 0 && y > 0 && x + y <= 1.0001)) return null;
                saved.Add(new JObject { ["color"] = new JObject { ["xy"] = new JObject { ["x"] = x, ["y"] = y } } });
            }
            var gradient = new JObject { ["points"] = saved };
            if (resource["mode"]?.Type == JTokenType.String)
            {
                string mode = (string)resource["mode"];
                if (mode == "interpolated_palette" || mode == "interpolated_palette_mirrored"
                    || mode == "random_pixelated" || mode == "segmented_palette")
                    gradient["mode"] = mode;
            }
            return gradient;
        }

        private static double Number(JToken value)
        {
            return value?.Type == JTokenType.Float || value?.Type == JTokenType.Integer ? (double)value : double.NaN;
        }

        private static bool Near(JToken a, JToken b, double tolerance)
        { return Math.Abs(Number(a) - Number(b)) <= tolerance; }

        private static bool SameColour(JToken a, JToken b)
        {
            return a is JObject && b is JObject && Near(a["x"], b["x"], .004) && Near(a["y"], b["y"], .004);
        }

        internal static bool Matches(JObject saved, JObject actual)
        {
            if (actual == null || (bool?)actual["streaming"] == true || (string)saved["id"] != (string)actual["id"]
                || (bool?)saved["on"] != (bool?)actual["on"]) return false;
            // An off light should stay off regardless of its stored on-color.
            if ((bool?)saved["on"] != true) return true;
            if (saved["brightness"] != null && saved["brightness"].Type != JTokenType.Null
                && !Near(saved["brightness"], actual["brightness"], 1)) return false;
            if (saved["gradient"] is JObject gradient)
            {
                if (!(actual["gradient"] is JObject other) || !(gradient["points"] is JArray points)
                    || !(other["points"] is JArray observed) || observed.Count != points.Count
                    || (gradient["mode"] != null && (string)gradient["mode"] != (string)other["mode"])) return false;
                for (int i = 0; i < points.Count; i++)
                    if (!SameColour(points[i]["color"]["xy"], observed[i]["color"]["xy"])) return false;
                return true;
            }
            if (actual["gradient"] is JObject) return false;
            if (saved["mirek"] != null && saved["mirek"].Type != JTokenType.Null)
                return Near(saved["mirek"], actual["mirek"], 2);
            return !(saved["xy"] is JObject) || SameColour(saved["xy"], actual["xy"]);
        }
    }
}

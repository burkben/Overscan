using System;
using Newtonsoft.Json.Linq;

namespace TizenHueSync.Core
{
    /// <summary>Who returns the lights when an Entertainment stream ends.</summary>
    public static class RestoreMode
    {
        public const string Automatic = "auto", Hue = "hue", Overscan = "overscan";

        public static bool IsValid(string value)
        { return value == Automatic || value == Hue || value == Overscan; }

        public static string Label(string value)
        { return value == Hue ? "Hue app" : value == Overscan ? "Overscan" : "Automatic"; }
    }

    public enum HueStopAction { None, Unavailable, LastState, Scene, Off, Hold, UserChoice }

    internal static class HueStopBehavior
    {
        // The Hue "Light state after streaming" script. Its ID, unlike the
        // instance's name, does not depend on localization or user edits.
        private const string Script = "7719b841-6b3d-448d-a0e7-601ae9edb6a2";

        internal static HueStopAction Find(JArray instances, string areaId)
        {
            if (!Guid.TryParseExact(areaId, "D", out var area)) return HueStopAction.None;
            foreach (var item in instances)
            {
                if (!(item is JObject instance)
                    || instance["script_id"]?.Type != JTokenType.String
                    || !string.Equals((string)instance["script_id"], Script, StringComparison.OrdinalIgnoreCase)
                    || instance["enabled"]?.Type != JTokenType.Boolean || !(bool)instance["enabled"]
                    || (instance["status"] != null && (instance["status"].Type != JTokenType.String
                        || (string)instance["status"] != "running"))
                    || !(instance["configuration"] is JObject config)
                    || config["end_state"]?.Type != JTokenType.String || !(config["where"] is JArray locations))
                    continue;
                foreach (var entry in locations)
                {
                    if (!((entry as JObject)?["group"] is JObject group)
                        || group["rtype"]?.Type != JTokenType.String || (string)group["rtype"] != "entertainment_configuration"
                        || group["rid"]?.Type != JTokenType.String
                        || !Guid.TryParseExact((string)group["rid"], "D", out var id) || id != area) continue;
                    switch ((string)config["end_state"])
                    {
                        case "last_state": return HueStopAction.LastState;
                        case "scene": return HueStopAction.Scene;
                        case "off": case "turn_off": return HueStopAction.Off;
                        case "do_nothing": return HueStopAction.Hold;
                    }
                }
            }
            return HueStopAction.None;
        }

        internal static string Label(HueStopAction action)
        {
            switch (action)
            {
                case HueStopAction.LastState: return "Hue app (Last on)";
                case HueStopAction.Scene: return "Hue app (scene)";
                case HueStopAction.Off: return "Hue app (off)";
                case HueStopAction.Hold: return "Hue app (last color)";
                default: return "Hue app";
            }
        }
    }
}

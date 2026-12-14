using System;

namespace TizenHueSync.Panel
{
    // Shared source in the two Tizen apps and the laptop tests. No Tizen types:
    // the wire contract can be checked without loading native libraries.
    internal static class PanelProtocol
    {
        public const string Version = "1.2.10";

        public static void WriteSetup(Action<string, string> add, TizenHueSync.Core.PairingStatus status)
        {
            add("setup_context", status.Context);
            add("setup_stage", status.Stage);
            add("setup_busy", status.Busy ? "true" : "false");
            add("setup_bridges", status.BridgesJson);
            add("setup_areas", status.AreasJson);
            Optional(add, "setup_message", status.Message);
            Optional(add, "setup_bridge_ip", status.BridgeIp);
            Optional(add, "setup_request", status.RequestId);
        }

        public static void WriteStatus(Action<string, string> add, bool enabled,
            bool receiving, string state, string area, string stats, string warning, string error,
            string startup = null, string shutdown = null, string colourMode = null,
            string areaId = null, string areas = null, string areasError = null, bool areasLoading = false, string responseMode = null,
            string capture = null, string lightColours = null, string captureProblem = null, string brightness = null,
            string updateVersion = null, string resumeOnWake = null,
            string artModePolicy = null, string artStatus = null, bool artPaused = false, bool artSeen = false,
            string powerReport = null, string afterSync = null)
        {
            add("version", Version);
            add("enabled", enabled ? "true" : "false");
            add("sending", receiving ? "true" : "false");
            add("state", string.IsNullOrEmpty(state) ? "error" : state);
            Optional(add, "area", area);
            Optional(add, "stats", stats);
            Optional(add, "warning", warning);
            Optional(add, "error", error);
            Optional(add, "startup", startup);
            Optional(add, "shutdown", shutdown);
            Optional(add, "colour_mode", colourMode);
            Optional(add, "response_mode", responseMode);
            Optional(add, "brightness", brightness);
            // "true" or "false" once sync is set up; see TvSettings.ResumeOnWake.
            Optional(add, "resume_on_wake", resumeOnWake);
            Optional(add, "art_mode_policy", artModePolicy);
            Optional(add, "after_sync", afterSync);
            Optional(add, "art_mode", artStatus);
            if (artPaused) add("art_paused", "true");
            if (artSeen) add("art_seen", "true");
            Optional(add, "power_report", powerReport);
            Optional(add, "area_id", areaId);
            Optional(add, "areas", areas);
            Optional(add, "areas_error", areasError);
            if (areasLoading) add("areas_loading", "true");
            // Present only in a capture-measurement diagnostic build.
            Optional(add, "capture", capture);
            Optional(add, "light_colours", lightColours);
            // Absent while capture is healthy, paused or not yet known.
            Optional(add, "capture_problem", captureProblem);
            // Present only when a newer release than this one is ready to install.
            Optional(add, "update_version", updateVersion);
        }

        /// <summary>
        /// External access. The code is present only while the menu's page holds
        /// it open; the address is this TV's, for the registration URL.
        /// </summary>
        public static void WriteApi(Action<string, string> add, string code, string address, int port,
            string lastRegistered, int clients, string[] names = null)
        {
            add("api_port", port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            add("api_clients", clients.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (string.IsNullOrEmpty(code)) return;
            add("api_code", code);
            Optional(add, "api_address", address);
            Optional(add, "api_registered", lastRegistered);
            // Names are printable ASCII and cannot contain a line break.
            if (names != null) Optional(add, "api_names", string.Join("\n", names));
        }

        private static void Optional(Action<string, string> add, string key, string value)
        {
            // Tizen 5 ExtraDataCollection.Add throws ArgumentNullException for
            // an empty value. In 7.0.0 the empty startup stats/error prevented
            // EVERY reply, including the attempt to report that failure.
            // Absence means empty; the panel already reads missing keys as "".
            if (!string.IsNullOrEmpty(value)) add(key, value);
        }
    }
}

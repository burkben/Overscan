using System;

namespace TizenHueSync.Panel
{
    internal static class PanelCloseRequest
    {
        // Start and hold release travel together; never enable the service and
        // depend on a later repaint/BACK to release the menu's colour hold.
        public static void WriteClose(Action<string, string> add, int power,
            PanelAreaChoice area, PanelColourChoice colour, PanelResponseChoice response = null,
            PanelBrightnessChoice brightness = null)
        {
            add("hold_seconds", "0");
            if (power >= 0) add("enabled", power == 1 ? "true" : "false");
            area.WriteRequest(add);
            colour.WriteRequest(add);
            response?.WriteRequest(add);
            brightness?.WriteRequest(add);
        }

        public static bool StartWasAccepted(string version, string enabled, string state, string warning,
            string requestedArea, string reportedArea, string requestedColour, string reportedColour,
            string requestedResponse = null, string reportedResponse = null,
            string requestedBrightness = null, string reportedBrightness = null)
        {
            return version == PanelProtocol.Version && enabled == "true" && !string.IsNullOrEmpty(state) && state != "error"
                && string.IsNullOrEmpty(warning) && (requestedArea == null || requestedArea == reportedArea)
                && (requestedColour == null || requestedColour == reportedColour)
                && (requestedResponse == null || requestedResponse == reportedResponse)
                && (requestedBrightness == null || requestedBrightness == reportedBrightness);
        }

    }
}

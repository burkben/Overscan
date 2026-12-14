using System;

namespace TizenHueSync.Panel
{
    internal static class PanelCloseRequest
    {
        // A confirmed menu command must never be sent again on BACK, pause
        // or exit. A remote client may have changed sync in the meantime.
        // Keep unconfirmed commands and choices made after this request.
        public static bool PowerConfirmed(int sent, int latest, int pending, string reported)
        {
            return pending < 0 && sent >= 0 && sent == latest
                && reported == (sent == 1 ? "true" : "false");
        }

        // Start and hold release travel together; never enable the service and
        // depend on a later repaint/BACK to release the menu's colour hold.
        public static void WriteClose(Action<string, string> add, int power,
            PanelAreaChoice area, PanelColourChoice colour, PanelResponseChoice response = null,
            PanelBrightnessChoice brightness = null, PanelWakeChoice wake = null, PanelArtChoice art = null,
            PanelAfterSyncChoice afterSync = null)
        {
            add("hold_seconds", "0");
            if (power >= 0) add("enabled", power == 1 ? "true" : "false");
            area.WriteRequest(add);
            colour.WriteRequest(add);
            response?.WriteRequest(add);
            brightness?.WriteRequest(add);
            wake?.WriteRequest(add);
            art?.WriteRequest(add);
            afterSync?.WriteRequest(add);
        }

        public static bool StartWasAccepted(string version, string enabled, string state, string warning,
            string requestedArea, string reportedArea, string requestedColour, string reportedColour,
            string requestedResponse = null, string reportedResponse = null,
            string requestedBrightness = null, string reportedBrightness = null)
        {
            return version == PanelProtocol.Version && enabled == "true" && !string.IsNullOrEmpty(state) && state != "error"
                && string.IsNullOrEmpty(warning) && requestedArea == reportedArea && requestedColour == reportedColour
                && requestedResponse == reportedResponse && requestedBrightness == reportedBrightness;
        }

    }
}

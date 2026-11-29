using System;
using TizenHueSync.Core;

namespace TizenHueSync.Panel
{
    internal sealed partial class PanelScene
    {
        private void Calibration(PanelNavigation nav, PanelViewState state)
        {
            PageKey = "Calibration";
            Rect("calibration-background", 0, 0, 1280, 720, Background);
            StripCalibration draft = state.Calibration.Draft;
            if (draft == null)
            {
                T("calibration-unavailable", "Choose a room with a gradient strip first.", 180, 280, 920, 80, 32);
                T("calibration-back", "BACK · Return to Overscan", 180, 390, 920, 48, 22, Muted);
                return;
            }
            // Merge adjacent samples into solid spans so the native scene stays small.
            int[] lengths = { 1280, 720, 1280, 720 };
            double hZones = draft.HorizontalZones, vZones = draft.VerticalZones;
            double perimeter = 2 * (hZones + vZones);
            double[] boundaries = { 0, hZones / perimeter, (hZones + vZones) / perimeter,
                (2 * hZones + vZones) / perimeter, 1 };
            for (int edge = 0; edge < 4; edge++)
            {
                int first = 0, length = lengths[edge];
                while (first < length)
                {
                    double start = boundaries[edge], span = boundaries[edge + 1] - start;
                    int nearest = NearestSection(draft, start + (first + .5) / length * span), end = first + 1;
                    while (end < length && NearestSection(draft, start + (end + .5) / length * span) == nearest) end++;
                    int x, y, w, height;
                    if (edge == 0) { x = first; y = 0; w = end - first; height = 54; }
                    else if (edge == 1) { x = 1226; y = first; w = 54; height = end - first; }
                    else if (edge == 2) { x = 1280 - end; y = 666; w = end - first; height = 54; }
                    else { x = 0; y = 720 - end; w = 54; height = end - first; }
                    Rect("calibration-edge-" + edge + "-" + first, x, y, w, height, StripCalibration.ColourHex(nearest));
                    first = end;
                }
            }
            for (int i = 0; i < draft.Positions.Length; i++)
            {
                double[] point = StripCalibration.Position(draft.Positions[i], draft.HorizontalZones, draft.VerticalZones);
                int x = (int)Math.Round(27 + (point[0] + 1) * 613);
                int y = (int)Math.Round(27 + (1 - point[1]) * 333);
                Rect("calibration-marker-" + i, x - 15, y - 17, 30, 34, Background);
                T("calibration-number-" + i, (i + 1).ToString(), x - 8, y - 17, 24, 34, 24,
                    nav.CalibrationSection == i ? Ink : StripCalibration.ColourHex(i), weight: 600);
            }
            T("calibration-title", "Strip calibration", 170, 88, 940, 52, 36, font: PanelFont.Display, weight: 600);
            T("calibration-intro", "Match each screen color to the same glow behind the TV.", 170, 147, 940, 36, 23, Muted);
            T("calibration-explain", "Rotate the whole pattern first. Then fine-tune sections near the bottom bends.",
                170, 186, 940, 42, 20, Muted);
            string section = nav.CalibrationSection < 0 ? "Whole strip" : "Section " + (nav.CalibrationSection + 1)
                + " · " + new[] { "Red", "Orange", "Yellow", "Green", "Cyan", "Blue", "Violet" }[nav.CalibrationSection];
            string[] rows = { "Adjust     ‹  " + section + "  ›", "Move     ← counterclockwise     clockwise →",
                "Reverse direction     OK", state.Calibration.Saving ? "Saving alignment…" : "Save alignment     OK" };
            for (int i = 0; i < rows.Length; i++)
            {
                bool focused = nav.CalibrationFocus == i;
                Rect("calibration-row-" + i, 170, 244 + i * 66, 940, 56, focused ? Focus : Card);
                if (focused) Rect("calibration-focus-" + i, 170, 244 + i * 66, 4, 56, Accent);
                T("calibration-row-label-" + i, rows[i], 194, 249 + i * 66, 892, 46, 23, focused ? Accent : Ink);
            }
            string error = state.ConnectionError.Length > 0 ? state.ConnectionError : state.Error.Length > 0 ? state.Error : state.Warning;
            string status = error.Length > 0 ? error.Replace('\n', ' ') : !state.Calibration.Active ? "Preparing the strip colors…"
                : state.ServiceState == "streaming" ? "Strip colors are on. Numbers mark the center of each section."
                : "Connecting to the strip…";
            T("calibration-status", status, 170, 521, 940, 64, 19, error.Length > 0 ? Amber : Muted, single: false);
            T("calibration-keys", "↑ ↓ Choose control     ← → Adjust     OK Select     BACK Cancel", 170, 595, 940, 40, 20, Muted);
        }

        internal static int NearestSection(StripCalibration profile, double fraction)
        {
            int nearest = 0;
            double best = double.MaxValue;
            for (int i = 0; i < profile.Positions.Length; i++)
            {
                double distance = Math.Abs(StripCalibration.Wrap(fraction) - profile.Positions[i]);
                distance = Math.Min(distance, 1 - distance);
                if (distance < best) { best = distance; nearest = i; }
            }
            return nearest;
        }
    }
}

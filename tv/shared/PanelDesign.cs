using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TizenHueSync.Core;

namespace TizenHueSync.Panel
{
    internal sealed partial class PanelScene
    {
        public const string Background = "0B0A10", Ink = "F5F1EA", Muted = "A8A1B3", Accent = "FFC978";
        private const string Card = "15131C", Focus = "1E1B27", Amber = "FF8A65", Seam = "2E2A38", Dim = "6E6879", Wick = "2B1B06", Daylight = "A9CEFF";
        private static readonly string[] Spectrum = { "FF4F9A", "3FB8FF", "8B6CFF", "FFB547", "33E0B8", "FF6B5A" };
        public string PageKey;

        private void T(string id, string text, int x, int y, int w, int h, int px = 18,
            string color = Ink, PanelFont font = PanelFont.Body, int weight = 400, bool right = false, bool single = true)
        { Text(id, text, x, y, w, h, px * .75f, color, right, single, font, weight); }
        private void Glyph(string id, string page, int index, int x, int y, int w, int h)
        { Image(id, "design-" + page + "-" + index + ".png", x, y, w, h); }
        private void Motion(PanelMotion motion, int delay = 0)
        { Elements[Elements.Count - 1].Motion = motion; Elements[Elements.Count - 1].MotionDelay = delay; }
        private void Dot(string id, int x, int y, int diameter, string color, float opacity = 1)
        { Image(id, "light-dot.png", x, y, diameter, diameter, color, opacity); }
        private void Surface(string id, int x, int y, int w, int h, int radius = 24, bool focused = false, string style = "rest")
        {
            int edge = radius + 8;
            if (focused)
            {
                string focusedStyle = style == "rest" ? "focus" : style + "-focus";
                Image(id + "-halo", "surface-" + radius + "-" + focusedStyle + ".png", x - 40, y - 40, w + 80, h + 80,
                    border: new PanelImageBorder(edge + 40, edge + 40, edge + 40, edge + 40));
            }
            Image(id + "-border", "surface-" + radius + "-" + (focused && style == "rest" ? "shade" : style) + ".png",
                x, y, w, h, border: new PanelImageBorder(edge, edge, edge, edge));
        }
        private void Notice(string id, string text, int x, int y, int w, int h = 60)
        {
            Surface(id, x, y, w, h, 18, style: "notice");
            T(id + "-icon", "!", x + 16, y + 2, 22, h - 4, 22, Amber, weight: 600);
            T(id + "-text", text, x + 48, y + 8, w - 66, h - 16, 18, single: false);
        }
        private void Chip(string id, string label, int x, int y, int width = 106, string color = Accent)
        {
            Surface(id, x, y, width, 30, 16);
            Dot(id + "-dot", x + 12, y + 12, 7, color);
            T(id + "-text", label, x + 26, y + 2, width - 34, 26, 15, color, weight: 600);
        }
        private void Shell(PanelNavigation nav, PanelViewState state)
        {
            PageKey = nav.Page + ":" + state.Setup.Stage;
            bool setup = nav.Page == PanelPage.Setup || nav.Page == PanelPage.ManualIp;
            bool trouble = !state.Reached || state.ServiceState == "error" || state.ServiceState == "retrying";
            string[] preset = trouble ? new[] { "3A3542", "2E2A38", "3A3542", "2E2A38" }
                : setup || !state.Enabled || state.ServiceState == "restoring" ? new[] { "FFB25C", "FFCF8A", "FF9E4A", "FFD9A8" }
                : new[] { "FF4F9A", "FFB547", "8B6CFF", "FF6B5A" };
            float factor = nav.Page == PanelPage.Home ? 1 : nav.Page == PanelPage.Details ? .65f : setup ? .9f : .8f;
            float[] alpha = { .40f, .34f, .36f, .32f };
            var area = state.Areas.Areas.FirstOrDefault(a => a.Id == state.Areas.Selected);
            int[] slots = SpillSlots(area, state.LightColours.Length);
            for (int i = 0; i < 4; i++)
            {
                string color = state.LightColours.Length > 0 ? state.LightColours[slots[i]] : preset[i];
                Image("spill-" + i, "spill-" + i + ".png", 0, 0, 1280, 720, color, alpha[i] * factor);
                if (state.Starting) Motion(PanelMotion.Breathe, i * 400);
                else if (state.Setup.Stage == "resetting") Motion(PanelMotion.Dim);
            }
            Glyph("brand-mark", "home-syncoff", 0, 72, 45, 38, 30);
            T("brand", "Overscan", 124, 38, 420, 46, 24, font: PanelFont.Display, weight: 600);
            int pillWidth = state.Reached ? 222 : 282, pillX = 1208 - pillWidth;
            Surface("connection-pill", pillX, 41, pillWidth, 38, 18, style: state.Reached ? "rest" : "notice");
            Dot("connection-dot", pillX + 16, 56, 8, state.Reached ? Daylight : Amber);
            bool waiting = !state.Reached && state.ConnectionError.Length == 0;
            if (waiting) Motion(PanelMotion.Blink);
            string label = state.Reached ? "TV service connected" : waiting ? "Connecting to TV service…"
                : state.ConnectionError == PanelConnection.Mismatch ? "TV restart needed" : "TV service unavailable";
            T("connection", label, pillX + 34, 44, pillWidth - 46, 32, 16, state.Reached ? Muted : Ink);
        }
        private static int[] SpillSlots(EntertainmentArea area, int count)
        {
            if (count == 0) return new[] { 0, 0, 0, 0 };
            if (area?.Layout == null || area.Layout.Length != count) return Enumerable.Range(0, 4).Select(i => i % count).ToArray();
            // Mapping.Frontness increases with +Y: +Y is toward the TV.
            double[,] corners = { { -1, 1 }, { 1, 0 }, { 0, -1 }, { -1, 0 } };
            return Enumerable.Range(0, 4).Select(slot => Enumerable.Range(0, count).OrderBy(i =>
                Math.Pow(area.Layout[i][0] - corners[slot, 0], 2) + Math.Pow(area.Layout[i][1] - corners[slot, 1], 2)).First()).ToArray();
        }
        private void KeyHint(string id, string key, string label, int x, ref int next)
        {
            int width = key == "BACK" ? 58 : key == "0–9" ? 48 : 38;
            Surface(id, x, 646, width, 28, 8);
            T(id + "-key", key, x + 9, 646, width - 12, 28, 13, font: PanelFont.Mono, weight: 600);
            int labelWidth = (int)(label.Length * 8.7) + 10;
            T(id + "-label", label, x + width + 10, 642, labelWidth, 36, 16, Muted);
            next = x + width + 10 + labelWidth + 24;
        }
        private void FooterHints(string direction, string action, string back, string right = "")
        {
            Rect("footer-line", 72, 627, 1136, 1, Seam);
            int x = 72;
            if (direction.Length > 0)
            {
                bool horizontal = direction == "horizontal" || direction == "report";
                Glyph("footer-pad", horizontal ? "colour" : direction == "all" ? "help" : "home-syncoff",
                    horizontal ? 3 : direction == "all" ? 9 : 8, x, 646, 28, 28);
                T("footer-move", direction == "report" ? "Change report" : "Move", x + 38, 642, direction == "report" ? 120 : 58, 36, 16, Muted);
                x += direction == "report" ? 190 : 112;
            }
            if (action.Length > 0) KeyHint("footer-ok", "OK", action, x, ref x);
            KeyHint("footer", "BACK", back, x, ref x);
            if (right.Length > 0) T("footer-note", right, 700, 642, 508, 36, 16, Muted, right: true);
        }
        private void LightMap(string id, EntertainmentArea area, string[] colors, int x, int y, int w, int h, bool mini = false)
        {
            Surface(id, x, y, w, h, mini ? 12 : 22);
            int inset = mini ? 12 : 28;
            if (!mini)
                for (int i = 1; i < 4; i++)
                { Rect(id + "-gx" + i, x + i * w / 4, y + 16, 1, h - 32, Card); Rect(id + "-gy" + i, x + 16, y + i * h / 4, w - 32, 1, Card); }
            Rect(id + "-tv", x + w / 2 - (mini ? 22 : 55), y + inset, mini ? 44 : 110, mini ? 4 : 8, Ink);
            Rect(id + "-sofa", x + w / 2 - (mini ? 24 : 52), y + h - inset - 9, mini ? 48 : 104, 9, "4A4456");
            double[][] layout = area?.Layout;
            bool known = layout != null;
            if (!known) layout = new[] { new[] { -.7, .6 }, new[] { .7, .6 }, new[] { -.7, -.4 }, new[] { .7, -.4 }, new[] { 0.0, -.7 } };
            var positions = new List<int[]>();
            for (int i = 0; i < layout.Length; i++)
            {
                int px = x + inset + (int)((layout[i][0] + 1) * .5 * (w - inset * 2));
                int py = y + inset + (int)((1 - layout[i][1]) * .5 * (h - inset * 2));
                if (positions.Any(p => Math.Abs(p[0] - px) < 10 && Math.Abs(p[1] - py) < 10)) px = Math.Min(x + w - inset, px + 10);
                positions.Add(new[] { px, py });
                string color = !known ? "4A4456" : colors.Length == layout.Length ? colors[i] : Spectrum[i % Spectrum.Length];
                int radius = mini ? 11 : 30;
                Image(id + "-glow-" + i, "light-falloff.png", px - radius, py - radius, radius * 2, radius * 2, color, .6f);
                Dot(id + "-light-" + i, px - (mini ? 3 : 6), py - (mini ? 3 : 6), mini ? 6 : 12, color);
            }
        }
    }
}

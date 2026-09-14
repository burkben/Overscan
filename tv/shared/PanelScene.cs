using System;
using System.Collections.Generic;
using TizenHueSync.Core;

namespace TizenHueSync.Panel
{
    // One 1280 x 720 layout for the native renderer and the offline preview.
    // Explicit bounds also avoid the blank auto-sized labels on Tizen 5.0.
    internal sealed class PanelElement
    {
        public string Id, Text, Colour;
        public int X, Y, Width, Height, Radius;
        public float PointSize;
        public bool Right, SingleLine;
        public string ShapeFileName { get { return Colour + "-" + Width + "x" + Height + "-r" + Radius + ".png"; } }
        public bool SameAs(PanelElement other)
        {
            return other != null && Id == other.Id && Text == other.Text && Colour == other.Colour
                && X == other.X && Y == other.Y && Width == other.Width && Height == other.Height
                && PointSize == other.PointSize && Right == other.Right && SingleLine == other.SingleLine && Radius == other.Radius;
        }
    }

    internal sealed partial class PanelScene
    {
        public const string Background = "121714", Ink = "F1F4EB", Muted = "A9B5A9", Accent = "D2ED8C";
        private const string Card = "222D24", Focus = "354037", Amber = "FFD18C";
        public readonly List<PanelElement> Elements = new List<PanelElement>();

        public static PanelScene Create(PanelNavigation nav, PanelViewState state)
        {
            nav.UpdateSetup(state);
            var scene = new PanelScene();
            scene.Rect("brand-bar-1", 72, 52, 6, 20, Accent);
            scene.Rect("brand-bar-2", 83, 45, 6, 34, Accent);
            scene.Rect("brand-bar-3", 94, 52, 6, 20, Accent);
            scene.Text("brand", "Overscan", 116, 38, 600, 46, 24, Ink);
            scene.Text("connection", state.Reached ? "TV service connected" : "Connecting to TV service…",
                760, 44, 448, 36, 15, Muted, true);
            if (nav.Page == PanelPage.Home) scene.Home(nav, state);
            else if (nav.Page == PanelPage.Areas) scene.Areas(nav, state);
            else if (nav.Page == PanelPage.Colours) scene.Colours(nav, state);
            else if (nav.Page == PanelPage.Help) scene.Help(nav, state);
            else if (nav.Page == PanelPage.Setup || nav.Page == PanelPage.ManualIp || nav.Page == PanelPage.Reset)
                scene.Setup(nav, state);
            else scene.Details(nav, state);
            return scene;
        }

        private void Home(PanelNavigation nav, PanelViewState state)
        {
            string eyebrow = state.Enabled ? "SYNC PAUSED" : "SYNC OFF";
            string title = state.Enabled ? "Back to your\nprogramme." : "Ready when\nyou are.";
            string body = state.Enabled ? "Colours stay still while you choose." : "Your lights, in time with your TV.";
            string colour = Muted;
            if (state.Starting)
            {
                eyebrow = "STARTING SYNC"; title = "Starting your\nlights…";
                body = "Returning to your programme when confirmed.";
            }
            else if (!state.Reached)
            {
                eyebrow = "TV CONNECTION";
                title = state.ConnectionError.Length == 0 ? "Getting ready…" : "Can't reach the\nTV service.";
                body = state.ConnectionError.Length == 0 ? "Starting the app. You can browse Help." : "Use Retry connection or open Help & details.";
                colour = Amber;
            }
            else if (state.ServiceState == "error")
            {
                eyebrow = "SETUP NEEDED"; title = "Let's get you\nconnected.";
                body = "Open Help & details for setup and the error report."; colour = Amber;
            }
            else if (state.ServiceState == "restoring" || (!state.Enabled && state.PowerPending))
            {
                eyebrow = state.Enabled ? "CHANGING ROOMS" : "STOPPING SYNC";
                title = "Returning your\nlights.";
                body = state.Enabled ? "Restoring the previous room's lights." : "Restoring their previous settings.";
            }
            else if (string.IsNullOrEmpty(state.Areas.Selected))
            {
                eyebrow = "CHOOSE A ROOM"; title = "Which lights\nshall we use?";
                body = "Open Room to choose this TV's lights.";
            }
            else if (state.Enabled && state.ServiceState == "retrying")
            {
                bool busy = state.Error.IndexOf("in use", StringComparison.OrdinalIgnoreCase) >= 0;
                eyebrow = busy ? "BRIDGE BUSY" : "BRIDGE CONNECTION";
                title = busy ? "Lights are\nin use." : "Reconnecting\nto your bridge.";
                body = busy ? "Stop sync on the other device first." : "Check the bridge and network. We'll keep trying.";
                colour = Amber;
            }
            if (state.Warning.Length > 0) body = "A setting wasn't saved. Open Help & details.";
            Text("status-label", eyebrow, 74, 172, 546, 30, 15, colour);
            Heading("status-title", title, 72, 207, 558, 168, 42);
            Text("status-body", body, 74, 375, 532, 75, 18, Muted);
            int focus = nav.FocusedHomeItem(state);
            Button("start", state.Starting ? "Starting…" : state.Enabled ? "Resume & watch" : "Start sync & watch",
                72, 469, 544, 82, focus == PanelNavigation.Start, true, state.CanStart);
            if (nav.ShowsStop(state))
                Button("stop", state.ShowStop ? "Stop sync" : "Sync stopped", 72, 573, 208, 50,
                    focus == PanelNavigation.Stop, enabled: state.ShowStop);
            if (nav.ShowsRetry(state))
                Button("retry", state.Reached ? "Connected" : "Retry connection", nav.ShowsStop(state) ? 306 : 72,
                    573, 310, 50, focus == PanelNavigation.Retry, enabled: !state.Reached);
            Setting("room", "Room" + (state.Areas.Pending ? " · Saving…" : ""),
                state.AreasError.Length > 0 ? "Open to retry" : state.AreasLoading && !state.Areas.HasAreas ? "Loading…"
                : string.IsNullOrEmpty(state.Areas.Selected) ? "Choose a room" : Short(state.Areas.SelectedName, 28),
                249, focus == PanelNavigation.Room);
            Setting("colour", "Colour" + (state.Colours.Pending ? " · Saving…" : ""),
                state.Colours.Selected == ColourModes.Dominant ? "Dominant" : "Average", 414, focus == PanelNavigation.Colour);
            Footer("UP / DOWN  Move     OK  Choose     BACK  TV", 770);
            Button("help", "Help & details" + (state.Warning.Length > 0 ? " !" : ""),
                934, 650, 274, 38, focus == PanelNavigation.Help);
        }

        private void Setting(string id, string label, string value, int y, bool focused)
        {
            Border(id, 702, y - 13, 506, 122, focused ? Accent : Background);
            Text(id + "-label", label, 722, y, 418, 32, 16, Muted);
            Text(id + "-value", value, 722, y + 39, 418, 52, 27, Ink);
            Text(id + "-arrow", "›", 1156, y + 32, 30, 54, 27, focused ? Accent : Ink, true);
            Rect(id + "-line", 704, y + 110, 502, 1, Focus);
        }

        private void Button(string id, string label, int x, int y, int width, int height,
            bool focused, bool primary = false, bool enabled = true)
        {
            Border(id, x - 6, y - 6, width + 12, height + 12, focused ? Accent : Background);
            Rect(id + "-fill", x, y, width, height, primary && enabled ? Accent : Background, 12);
            Text(id + "-text", label, x + 20, y + 4, width - (primary ? 74 : 40), height - 8,
                primary ? 24 : 17, primary && enabled ? "1D3114" : enabled ? Ink : Muted);
            if (primary) Text(id + "-arrow", "›", x + width - 52, y + 4, 32, height - 8, 26, enabled ? "1D3114" : Muted);
        }

        private void Border(string id, int x, int y, int width, int height, string colour)
        {
            Rect(id + "-border", x, y, width, height, colour, 16);
            Rect(id + "-inner", x + 2, y + 2, width - 4, height - 4, Background, 14);
        }

        private void Areas(PanelNavigation nav, PanelViewState state)
        {
            PageHeading("Choose your room", "Entertainment areas from your Hue Bridge.");
            string notice = !state.Reached ? "Waiting for the TV service. BACK returns to Retry connection."
                : state.AreasLoading ? "Refreshing the list from your Hue Bridge…"
                : state.AreasError.Length > 0 ? "Couldn't load areas. Check the bridge connection, then select Refresh rooms."
                : !state.CanConfigure ? "Finish setup before choosing an area. See Help & details."
                : !state.Areas.HasAreas ? "No usable areas found. Create an Entertainment area in the Hue app, then refresh."
                : "Saved for this TV.";
            Text("notice", notice, 74, 206, 1130, 45, 16, Muted);
            int count = state.Areas.Areas.Count;
            int focus = PanelNavigation.FindArea(state, nav.AreaFocus);
            if (focus < 0) focus = count;
            int start = Math.Max(0, Math.Min(focus - 2, count - 4));
            for (int slot = 0; slot < 5 && start + slot <= count; slot++)
            {
                int index = start + slot;
                bool refresh = index == count;
                var area = refresh ? null : state.Areas.Areas[index];
                Row(slot, 265 + slot * 64, refresh ? "Refresh rooms" : Short(area.Name, 64),
                    "", refresh ? (state.AreasLoading ? "Loading…" : "Refresh")
                        : area.Id == state.Areas.Selected ? (state.Areas.Pending ? "Saving…" : "Current") : "", index == focus, 58);
            }
            if (count > 4) Text("list-position", (focus + 1) + " / " + (count + 1) + "  ·  Scroll for more",
                72, 594, 1136, 28, 14, Muted, true);
            Footer("UP / DOWN  Move     OK  Confirm     BACK  Cancel");
        }

        private void Colours(PanelNavigation nav, PanelViewState state)
        {
            PageHeading("Choose your colour style", "Saved for this TV.");
            Row(0, 268, "Average", "Blends nearby colours for a softer look.",
                state.Colours.Selected == ColourModes.Average ? (state.Colours.Pending ? "Saving…" : "Current") : "",
                nav.ColourFocus == 0, 106);
            Row(1, 406, "Dominant", "Picks a stronger local colour. Experimental.",
                state.Colours.Selected == ColourModes.Dominant ? (state.Colours.Pending ? "Saving…" : "Current") : "",
                nav.ColourFocus == 1, 106);
            if (!state.CanConfigure) Text("colour-note", "Finish setup to apply a style. Open Help & details.", 74, 554, 1130, 38, 17, Muted);
            Footer("UP / DOWN  Move     OK  Save     BACK  Cancel");
        }

        private void Help(PanelNavigation nav, PanelViewState state)
        {
            PageHeading("Help & details", "Overscan v" + PanelProtocol.Version + " · Free & open source");
            bool setup = !state.CanConfigure;
            Text("help-title-1", setup ? "Getting started" : "Lights aren't following?", 74, 248, 532, 36, 21, Ink);
            Text("help-body-1", setup
                ? "Create an Entertainment area in the Hue app. Use Change bridge to run pairing on this TV."
                : "Choose " + (state.Enabled ? "Resume & watch" : "Start sync & watch") + " to leave the menu. Check the selected room.",
                74, 295, 532, 105, 18, Muted);
            Text("help-title-2", "Sharing a Hue Bridge?", 74, 422, 532, 36, 21, Ink);
            Text("help-body-2", "Stop sync on the other TV first. Only one TV can sync at a time.", 74, 469, 532, 74, 18, Muted);
            Text("help-title-3", "After an update", 704, 248, 504, 36, 21, Ink);
            Text("help-body-3", "If the service won't start, fully restart the TV. Standby may leave the old service running.",
                704, 295, 504, 105, 18, Muted);
            Text("help-title-4", "New or reset bridge?", 704, 422, 504, 36, 21, Ink);
            Text("help-body-4", "Change bridge forgets this TV's pairing and opens setup again.", 704, 469, 504, 74, 18, Muted);
            Button("technical", "Technical details", 72, 565, 544, 50, nav.HelpFocus == 0);
            Button("change-bridge", "Change bridge", 664, 565, 544, 50, nav.HelpFocus == 1);
            Footer("ARROWS  Move     OK  Choose     BACK  Main menu");
        }

        private void Details(PanelNavigation nav, PanelViewState state)
        {
            PageHeading("Technical details", "These reports can help when opening an issue on GitHub.");
            string[] tabs = { "Connection", "Timings", "Messages" };
            for (int i = 0; i < tabs.Length; i++)
            {
                Rect("tab-bg-" + i, 72 + i * 380, 222, 366, 52, i == nav.DetailFocus ? Focus : Card);
                Text("tab-" + i, tabs[i], 92 + i * 380, 227, 326, 42, 18, i == nav.DetailFocus ? Accent : Muted);
            }
            string body;
            if (nav.DetailFocus == 0)
                body = "TV service: " + (state.Reached ? "Connected" : "Not connected")
                    + "\nSession: " + state.ServiceState + "\nSync requested: " + (state.Enabled ? "On" : "Off")
                    + "\nEntertainment area: " + state.Areas.SelectedName
                    + "\nColour style: " + state.Colours.Selected + "\n\n" + (state.Stats.Length > 0 ? state.Stats : "No streaming report yet.");
            else if (nav.DetailFocus == 1)
                body = "Startup\n" + (state.Startup.Length > 0 ? state.Startup : "No startup report yet.")
                    + "\n\nShutdown\n" + (state.Shutdown.Length > 0 ? state.Shutdown : "No shutdown report yet.");
            else
            {
                var messages = new List<string>();
                foreach (string message in new[] { state.ConnectionError, state.Error, state.AreasError, state.Warning })
                    if (!string.IsNullOrWhiteSpace(message) && !messages.Contains(message)) messages.Add(message);
                body = messages.Count > 0 ? string.Join("\n\n", messages) : "No problems reported.";
            }
            Rect("details-bg", 72, 291, 1136, 324, Card);
            Text("details-body", Wrap(body, 92, 12), 98, 306, 1084, 294, 16, Ink);
            Footer("LEFT / RIGHT  Change report     BACK  Help & details");
        }

        private void PageHeading(string title, string subtitle)
        {
            Text("page-title", title, 72, 125, 1136, 48, 28, Ink, singleLine: true);
            Text("page-subtitle", subtitle, 74, 178, 1130, 30, 16, Muted);
        }
        private void Heading(string id, string text, int x, int y, int width, int height, float size)
        {
            // On the 2019 TV, a large multiline label elides the first line
            // and loses the second even though the desktop preview fits.
            // Give each authored line its own single-line native label and
            // generous font-metric headroom. Keep this geometry in the preview.
            string[] lines = text.Split('\n');
            int lineHeight = height / lines.Length;
            for (int i = 0; i < lines.Length; i++)
                Text(id + "-" + i, lines[i], x, y + i * lineHeight, width, lineHeight, size, Ink, singleLine: true);
        }
        private void Row(int index, int y, string title, string hint, string value, bool focused, int height = 74)
        {
            string id = "row-" + index;
            Border(id, 72, y, 1136, height, focused ? Accent : Focus);
            Text(id + "-title", title, 98, y + (hint.Length == 0 ? 4 : 10), 850,
                hint.Length == 0 ? height - 8 : 40, 23, Ink);
            if (hint.Length > 0) Text(id + "-hint", hint, 100, y + 57, 888, height - 63, 18, Muted);
            Text(id + "-value", value, 1006, y + 6, 174, height - 12, 17, Accent, true);
        }
        private void Footer(string text, int width = 1130)
        {
            Rect("footer-line", 72, 636, 1136, 1, Focus);
            Text("footer", text, 74, 650, width, 36, 15, Muted);
        }
        private void Rect(string id, int x, int y, int w, int h, string colour, int radius = 0)
        { Elements.Add(new PanelElement { Id = id, X = x, Y = y, Width = w, Height = h, Colour = colour, Radius = radius }); }
        private void Text(string id, string text, int x, int y, int w, int h, float size, string colour, bool right = false, bool singleLine = false)
        { Elements.Add(new PanelElement { Id = id, Text = text, X = x, Y = y, Width = w, Height = h, PointSize = size, Colour = colour, Right = right, SingleLine = singleLine }); }
        private static string Short(string value, int limit)
        {
            string clean = (value ?? "").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
            if (clean.Length <= limit) return clean;
            int end = limit - 1;
            if (char.IsHighSurrogate(clean[end - 1])) end--;
            return clean.Substring(0, end) + "…";
        }
        // Bound diagnostic prose to the screen. The underlying service logs
        // remain the source for complete reports, rather than shrinking type.
        private static string Wrap(string text, int columns, int lines)
        {
            var output = new List<string>();
            foreach (string paragraph in text.Replace("\r", "").Split('\n'))
            {
                string rest = paragraph;
                while (rest.Length > columns)
                {
                    int split = rest.LastIndexOf(' ', columns);
                    if (split < columns / 2) split = columns;
                    output.Add(rest.Substring(0, split));
                    rest = rest.Substring(split).TrimStart();
                }
                output.Add(rest);
            }
            if (output.Count > lines)
            {
                output.RemoveRange(lines - 1, output.Count - lines + 1);
                output.Add("More detail is available in the service log.");
            }
            return string.Join("\n", output);
        }
    }
}

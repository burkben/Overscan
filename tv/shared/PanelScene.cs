using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TizenHueSync.Core;

namespace TizenHueSync.Panel
{
    internal enum PanelElementKind { Rect, Text, Image }
    internal enum PanelFont { System, Display, Body, Mono }
    internal enum PanelMotion { None, Breathe, Blink, Spin, Ripple, Ignite, Dim, Sway, Restore, Press, Led, Sweep, Pulse, Caret, RippleFast }

    // Durations in milliseconds from the approved motion contract. The preview
    // keeps the base state; only the native renderer consumes these timings.
    internal static class PanelMotionTiming
    {
        public static int Duration(PanelMotion motion)
        {
            switch (motion)
            {
                case PanelMotion.Breathe: case PanelMotion.Sweep: return 3200;
                case PanelMotion.Ignite: case PanelMotion.Led: return 1800;
                case PanelMotion.Restore: case PanelMotion.Dim: return 4000;
                case PanelMotion.Ripple: case PanelMotion.Press: case PanelMotion.Pulse: return 2400;
                case PanelMotion.Spin: return 1000;
                case PanelMotion.Blink: case PanelMotion.RippleFast: return 1600;
                case PanelMotion.Caret: return 1400;
                case PanelMotion.Sway: return 6000;
                default: return 0;
            }
        }
    }

    // Source-image pixels, in the same order as API 5's ImageView.Border.
    internal struct PanelImageBorder
    {
        public int Left, Right, Bottom, Top;
        public PanelImageBorder(int left, int right, int bottom, int top)
        { Left = left; Right = right; Bottom = bottom; Top = top; }
        public bool SameAs(PanelImageBorder other)
        { return Left == other.Left && Right == other.Right && Bottom == other.Bottom && Top == other.Top; }
    }

    internal struct PanelColour
    {
        public byte Red, Green, Blue, Alpha;

        public static PanelColour Parse(string hex)
        {
            uint value;
            if (hex == null || (hex.Length != 6 && hex.Length != 8)
                || !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value))
                throw new FormatException("Panel colors must be RRGGBB or RRGGBBAA.");
            if (hex.Length == 6) value = (value << 8) | 255;
            return new PanelColour { Red = (byte)(value >> 24), Green = (byte)(value >> 16),
                Blue = (byte)(value >> 8), Alpha = (byte)value };
        }

        public static string WithAlpha(string hex, float alpha)
        {
            if (float.IsNaN(alpha) || alpha < 0 || alpha > 1) throw new ArgumentOutOfRangeException(nameof(alpha));
            var colour = Parse(hex);
            return alpha == 1 ? hex : hex.Substring(0, 6)
                + ((byte)Math.Round(colour.Alpha * alpha)).ToString("X2", CultureInfo.InvariantCulture);
        }
    }

    // One 1280 x 720 layout for the native renderer and the offline preview.
    // Explicit bounds also avoid the blank auto-sized labels on Tizen 5.0.
    internal sealed class PanelElement
    {
        public string Id, Text, Colour;
        public int X, Y, Width, Height, Radius;
        public float PointSize;
        public bool Right, SingleLine;
        private PanelElementKind? _kind;
        // Existing scene authors only set Text; preserve that contract.
        public PanelElementKind Kind
        {
            get { return _kind ?? (Text != null ? PanelElementKind.Text : PanelElementKind.Rect); }
            set { _kind = value; }
        }
        public float Opacity = 1;
        public string Asset, Tint;
        public PanelImageBorder Border;
        public PanelFont Font = PanelFont.System;
        public int Weight = 400;
        public PanelMotion Motion = PanelMotion.None;
        public int MotionDelay;
        public static string AssetFileName(string asset)
        {
            if (string.IsNullOrWhiteSpace(asset) || asset.IndexOfAny(new[] { '/', '\\', ':' }) >= 0
                || asset == "." || asset == "..") throw new ArgumentException("Panel assets must be file names.", nameof(asset));
            return asset;
        }
        public string ShapeFileName { get { return Colour + "-" + Width + "x" + Height + "-r" + Radius + ".png"; } }
        public bool SameAs(PanelElement other)
        {
            return other != null && Id == other.Id && Text == other.Text && Colour == other.Colour
                && X == other.X && Y == other.Y && Width == other.Width && Height == other.Height
                && PointSize == other.PointSize && Right == other.Right && SingleLine == other.SingleLine && Radius == other.Radius
                && Kind == other.Kind && Opacity == other.Opacity && Asset == other.Asset && Tint == other.Tint
                && Border.SameAs(other.Border) && Font == other.Font && Weight == other.Weight && Motion == other.Motion && MotionDelay == other.MotionDelay;
        }
    }

    internal sealed partial class PanelScene
    {
        public readonly List<PanelElement> Elements = new List<PanelElement>();

        public static PanelScene Create(PanelNavigation nav, PanelViewState state)
        {
            nav.UpdateSetup(state);
            var scene = new PanelScene();
            if (nav.Page == PanelPage.Calibration)
            {
                scene.Calibration(nav, state);
                return scene;
            }
            scene.Shell(nav, state);
            if (nav.Page == PanelPage.Home) scene.Home(nav, state);
            else if (nav.Page == PanelPage.Areas) scene.Areas(nav, state);
            else if (nav.Page == PanelPage.Colours) scene.Colours(nav, state);
            else if (nav.Page == PanelPage.Help) scene.Help(nav, state);
            else if (nav.Page == PanelPage.Response) scene.Response(nav, state);
            else if (nav.Page == PanelPage.Brightness) scene.Brightness(nav, state);
            else if (nav.Page == PanelPage.Api) scene.Api(nav, state);
            else if (nav.Page == PanelPage.Settings) scene.Settings(nav, state);
            else if (nav.Page == PanelPage.Art) scene.Art(nav, state);
            else if (nav.Page == PanelPage.AfterSync) scene.AfterSync(nav, state);
            else if (nav.Page == PanelPage.Setup || nav.Page == PanelPage.ManualIp || nav.Page == PanelPage.Reset)
                scene.Setup(nav, state);
            else scene.Details(nav, state);
            return scene;
        }

        private void Home(PanelNavigation nav, PanelViewState state)
        {
            string eyebrow = state.Enabled ? "SYNC PAUSED" : "SYNC OFF";
            string title = state.Enabled ? "Back to your\nprogram." : "Ready when\nyou are.";
            string body = state.Enabled ? "Colors stay still while you choose." : "Your lights, in time with your TV.";
            string color = state.Enabled ? Accent : Muted;
            int titleY = state.Enabled ? 157 : 217, bodyY = state.Enabled ? 304 : 365, buttonY = state.Enabled ? 428 : 448;
            bool restore = state.Reached && (state.ServiceState == "restoring" || (!state.Enabled && state.PowerPending));
            bool busy = state.Reached && state.Enabled && state.ServiceState == "retrying" && state.Error.IndexOf("in use", StringComparison.OrdinalIgnoreCase) >= 0;
            if (state.Starting)
            { eyebrow = "STARTING SYNC"; title = "Starting your\nlights…"; body = "Returning to your program when confirmed."; titleY = 196; bodyY = 344; buttonY = 467; }
            else if (!state.Reached)
            {
                eyebrow = "TV CONNECTION";
                title = state.ConnectionError.Length == 0 ? "Getting ready…"
                    : state.ConnectionError == PanelConnection.Mismatch ? "Restart your TV." : "Can't reach the\nTV service.";
                body = state.ConnectionError.Length == 0 ? "Starting the app. You can browse Help."
                    : state.ConnectionError.Split('\n').Any(line => line.Length > 43)
                        ? "Retry or open Help → Technical details\nfor the service error." : state.ConnectionError;
                color = Amber; titleY = 181; bodyY = 323; buttonY = 402;
            }
            else if (state.ServiceState == "error")
            { eyebrow = "SETUP NEEDED"; title = "Let's get you\nconnected."; body = "Open Help for setup and the error report."; color = Amber; }
            else if (restore)
            { eyebrow = state.Enabled ? "CHANGING ROOMS" : "STOPPING SYNC"; title = "Returning your\nlights."; body = state.Enabled ? "Restoring the previous room's lights." : "Restoring their previous settings."; titleY = 199; bodyY = 347; buttonY = 466; }
            else if (state.ArtPaused)
            {
                eyebrow = state.Enabled ? "SYNC PAUSED" : "SYNC OFF";
                title = state.ArtStatus == "on" ? "Art Mode\nis on." : "Waiting for\nArt Mode status.";
                body = state.ArtStatus == "on" && state.Enabled ? "Sync will resume when you return to TV." : "Change this in Settings → Art Mode.";
            }
            else if (string.IsNullOrEmpty(state.Areas.Selected))
            { eyebrow = "CHOOSE A ROOM"; title = "Which lights\nshall we use?"; body = "Open Room to choose this TV's lights."; color = Accent; }
            else if (state.CaptureUnavailable)
            { eyebrow = "CAPTURE UNAVAILABLE"; title = "This TV can't\nbe captured."; body = "Its software doesn't let Overscan read the screen. See Help."; color = Amber; }
            else if (state.Enabled && state.ServiceState == "retrying")
            {
                eyebrow = busy ? "BRIDGE BUSY" : "BRIDGE CONNECTION";
                title = busy ? "Lights are\nin use." : "Reconnecting\nto your bridge.";
                body = busy ? "Stop sync on the other device first." : "Check the bridge and network. We'll keep trying.";
                color = Amber; titleY = 155; bodyY = 303; buttonY = 430;
            }
            else if (state.Enabled && state.CaptureProblem.Length > 0)
            { eyebrow = "NO PICTURE"; title = "Can't read\nthis picture."; body = "This app or input isn't sharing its picture. Try another one."; color = Amber; }
            int orbY = titleY - 42;
            Dot("state-orb", 72, orbY, 38, Focus);
            if (state.Starting || restore)
            { Image("state-spinner", "spinner.png", 75, orbY + 3, 32, 32); Motion(PanelMotion.Spin); }
            else if (state.Enabled && color != Amber)
            { Image("state-ring", "light-ring.png", 72, orbY, 38, 38, Accent); Image("state-symbol", "icon-pause.png", 82, orbY + 10, 18, 18, Accent); }
            else if (color == Amber) T("state-symbol", "!", 86, orbY, 20, 38, 22, Amber, weight: 600);
            else Glyph("state-symbol", "home-syncoff", 1, 82, orbY + 10, 18, 18);
            T("status-label", eyebrow, 124, orbY + 2, 480, 34, 15, color, weight: 600);
            Heading("status-title", title, 72, titleY, 532, 140, !state.Reached ? 40.5f : 43.5f);
            if (state.Reached && state.Warning.Length > 0) Notice("save-warning", "A setting wasn't saved. Open Help.", 72, bodyY, 532, 60);
            else T("status-body", body, 72, bodyY, 532, 56, state.Reached ? 21 : 18, Muted, single: false);
            if (state.Reached && state.Enabled && !state.ArtPaused && !state.Starting && !restore && !busy && state.LightColours.Length > 0)
            {
                Surface("held", 72, 368, 310, 36, 18);
                for (int i = 0; i < Math.Min(4, state.LightColours.Length); i++) Dot("held-" + i, 81 + i * 24, 377, 18, state.LightColours[i]);
                T("held-label", "Holding the last scene", 184, 370, 190, 32, 16, Muted);
            }
            if (state.Starting || restore)
            {
                Rect("ignite-wire", 84, 421, 276, 1, Seam);
                for (int i = 0; i < 5; i++)
                {
                    string sceneColor = state.LightColours.Length > 0 ? state.LightColours[i % state.LightColours.Length] : Spectrum[i];
                    if (restore) Dot("restore-base-" + i, 75 + i * 65, 410, 22, Accent);
                    Dot("ignite-" + i, (restore ? 75 : 78) + i * 65, restore ? 410 : 413, restore ? 22 : 16, sceneColor);
                    Motion(restore ? PanelMotion.Restore : PanelMotion.Ignite, i * (restore ? 300 : 200));
                }
                if (restore) T("restore-caption", "Scene colors fade back", 385, 407, 218, 32, 16, Muted);
            }
            if (busy)
            {
                T("busy-tv", "This TV", 76, 365, 94, 34, 16, Muted);
                T("busy-cross", "×", 174, 363, 32, 38, 24, Amber);
                Image("busy-bridge", "bridge.png", 216, 350, 56, 56);
                Rect("busy-link", 288, 382, 42, 2, Daylight);
                Chip("busy-other", "Another device", 350, 365, 176, Daylight);
            }
            int focus = nav.FocusedHomeItem(state);
            bool artSettings = !state.Starting && state.ArtPaused && state.CanConfigure;
            Button("start", artSettings ? "Art Mode settings" : state.Starting ? "Starting…" : state.Enabled ? "Resume & watch" : "Start sync & watch",
                72, buttonY, 532, 88, focus == PanelNavigation.Start, true,
                artSettings || state.CanStart || state.Starting, artSettings ? "settings" : "play", state.Starting);
            int secondaryY = Math.Min(554, buttonY + 110);
            if (nav.ShowsStop(state)) Button("stop", state.ShowStop ? "Stop sync" : "Sync stopped", 72, secondaryY, 194, 56,
                focus == PanelNavigation.Stop, enabled: state.ShowStop, glyph: "stop");
            if (nav.ShowsRetry(state)) Button("retry", state.Reached ? "Connected" : "Retry connection", nav.ShowsStop(state) ? 288 : 72,
                secondaryY, 264, 56, focus == PanelNavigation.Retry, enabled: !state.Reached, glyph: "retry");
            var selected = state.Areas.Areas.FirstOrDefault(a => a.Id == state.Areas.Selected);
            Setting("room", "ROOM" + (state.Areas.Pending ? " · SAVING…" : ""), state.AreasError.Length > 0 ? "Open to retry"
                : state.AreasLoading && !state.Areas.HasAreas ? "Loading…" : string.IsNullOrEmpty(state.Areas.Selected) ? "Choose a room" : state.Areas.SelectedName,
                !state.Reached ? "Waiting for the TV service" : (selected?.Lights != null ? selected.Lights + " lights · " : "") + "Entertainment area", TileY, focus == PanelNavigation.Room);
            LightMap("room-map-mini", selected, state.LightColours, 1023, TileY + 26, 120, 84, true);
            bool dominant = state.Colours.Selected == ColourModes.Dominant;
            Setting("colour", "COLOR" + (state.Colours.Pending ? " · SAVING…" : ""), dominant ? "Dominant" : "Average",
                dominant ? "Stronger local color" : "Softer, blended light", TileY + TilePitch, focus == PanelNavigation.Colour);
            Glyph("color-illustration", dominant ? "colour" : "home-syncoff", dominant ? 2 : 6, 1023, TileY + TilePitch + 26, 120, 84);
            string level = state.Brightness.Selected;
            Setting("brightness", "BRIGHTNESS" + (state.Brightness.Pending ? " · SAVING…" : ""), BrightnessLevels.Label(level),
                BrightnessHint(level), TileY + 2 * TilePitch, focus == PanelNavigation.Brightness);
            BrightnessMeter("brightness-meter", level, 1023, TileY + 2 * TilePitch + 26);
            int chipY = TileY + 3 * TilePitch;
            Surface("experiment", 682, chipY, 116, 28, 8);
            T("experiment-label", "EXPERIMENT", 692, chipY, 100, 28, 12, Accent, weight: 600);
            T("response-badge", "Response · " + ResponseModes.Label(state.Response.Selected) + (state.Response.Pending ? " · Saving…" : ""), 810, chipY - 2, 398, 34, 16, Muted);
            FooterHints("vertical", "Choose", state.Enabled && !state.ArtPaused ? "TV · keeps syncing" : "TV");
            Surface("settings", 940, 638, 140, 44, 22, focus == PanelNavigation.Settings);
            Glyph("settings-icon", "home-syncoff", 10, 956, 650, 20, 20);
            T("settings-text", "Settings", 986, 641, 86, 38, 17, weight: focus == PanelNavigation.Settings ? 600 : 500);
            Surface("help", 1096, 638, 112, 44, 22, focus == PanelNavigation.Help);
            Glyph("help-icon", "home-syncoff", 9, 1112, 650, 20, 20);
            T("help-text", "Help", 1142, 641, 58, 38, 17, weight: focus == PanelNavigation.Help ? 600 : 500);
            if (state.Warning.Length > 0) Dot("help-warning", 1192, 645, 8, Amber);
            // The details, and how to install it, are under Help.
            if (state.Reached && state.UpdateVersion.Length > 0) Chip("update", "Update available", 752, 645, 172, Daylight);
        }

        // Three 136 px tiles 18 px apart, then the experiment chip, centred as
        // one column between the header and the footer line.
        internal const int TileY = 111, TilePitch = 154;

        private void Setting(string id, string label, string value, string hint, int y, bool focused)
        {
            Surface(id, 676, y, 532, 136, 28, focused);
            T(id + "-label", label, 705, y + 16, 306, 32, 15, focused ? Accent : Muted, weight: 600);
            T(id + "-value", value, 705, y + 42, 306, 50, 30, font: PanelFont.Display, weight: focused ? 600 : 500);
            T(id + "-hint", hint, 705, y + 88, 306, 34, 16, Muted);
            T(id + "-arrow", "›", 1161, y + 42, 26, 50, 32, focused ? Accent : Muted);
        }
        private void Button(string id, string label, int x, int y, int width, int height,
            bool focused, bool primary = false, bool enabled = true, string glyph = "", bool busy = false)
        {
            Surface(id, x, y, width, height, primary ? 22 : 18, focused,
                !enabled ? "disabled" : primary ? "primary" : id == "reset-confirm" || id == "api-forget-confirm" ? "danger" : "rest");
            if (primary && busy && focused)
            {
                var halo = Elements.FirstOrDefault(element => element.Id == id + "-halo");
                if (halo != null) halo.Motion = PanelMotion.Pulse;
            }
            string ink = !enabled ? Dim : primary ? Wick : Ink;
            int lead = primary ? 86 : glyph.Length > 0 ? 48 : 22;
            if (primary)
            {
                Dot(id + "-disc", x + 22, y + (height - 46) / 2, 46, enabled ? Wick : Focus);
                if (busy) { Image(id + "-busy", "spinner.png", x + 34, y + (height - 22) / 2, 22, 22); Motion(PanelMotion.Spin); }
                else if (glyph == "find") Glyph(id + "-glyph", "setup-welcome", 1, x + 35, y + (height - 20) / 2, 20, 20);
                else if (glyph == "pair") Glyph(id + "-glyph", "setup-pressbutton", 1, x + 35, y + (height - 20) / 2, 20, 20);
                else if (glyph == "check") Glyph(id + "-glyph", "reset-confirm", 3, x + 36, y + (height - 18) / 2, 18, 18);
                else if (glyph == "settings") Glyph(id + "-glyph", "home-syncoff", 10, x + 35, y + (height - 20) / 2, 20, 20);
                else Glyph(id + "-glyph", "home-syncoff", 2, x + 36, y + (height - 18) / 2, 18, 18);
            }
            else if (glyph == "stop") Rect(id + "-glyph", x + 20, y + (height - 14) / 2, 14, 14, focused ? Accent : Muted);
            else if (glyph == "retry") Image(id + "-glyph", "icon-retry.png", x + 18, y + (height - 22) / 2, 22, 22, focused ? Accent : Muted);
            else if (glyph.Length > 0) T(id + "-glyph", "‹", x + 18, y + 4, 26, height - 8, 24, focused ? Accent : Muted);
            T(id + "-text", label, x + lead, y + 4, width - lead - (primary ? 62 : 18), height - 8,
                primary ? (height == 80 ? 25 : 27) : 19, ink, primary ? PanelFont.Display : PanelFont.Body, primary || focused ? 600 : 500);
            if (primary && enabled && !busy) T(id + "-arrow", "›", x + width - 52, y + 4, 30, height - 8, 32, Wick);
        }
        private void Areas(PanelNavigation nav, PanelViewState state)
        {
            string notice = !state.Reached ? "Waiting for the TV service. BACK returns to Retry connection."
                : state.AreasLoading ? "Refreshing the list from your Hue Bridge…"
                : state.AreasError.Length > 0 ? "Couldn't load areas. Check the bridge connection, then select Refresh rooms."
                : !state.CanConfigure ? "Finish setup before choosing an area. See Help."
                : !state.Areas.HasAreas ? "No usable areas found. Create an Entertainment area in the Hue app, then refresh." : "";
            PageHeading("Choose your room", notice.Length == 0 ? "Entertainment areas from your Hue Bridge · Saved for this TV." : "");
            if (notice.Length > 0) Notice("notice", notice, 72, 164, 1136, 46);
            int count = state.Areas.Areas.Count, focus = PanelNavigation.FindArea(state, nav.AreaFocus);
            if (focus < 0) focus = count;
            EntertainmentArea area = focus < count ? state.Areas.Areas[focus] : null;
            bool map = area?.Layout != null;
            int start = Math.Max(0, Math.Min(focus - 2, count - 4));
            for (int slot = 0; slot < 5 && start + slot <= count; slot++)
            {
                int index = start + slot; bool refresh = index == count;
                var item = refresh ? null : state.Areas.Areas[index];
                ListRow("row-" + slot, refresh ? "Refresh rooms" : item.Name,
                    refresh ? (state.AreasLoading ? "Loading…" : "") : item.Id == state.Areas.Selected ? (state.Areas.Pending ? "Saving…" : "Current")
                    : item.Lights.HasValue ? item.Lights + " lights" : "", 72, 212 + slot * 74, map ? 676 : 1136, 64, index == focus, refresh);
            }
            if (map)
            {
                T("map-label", "LIGHT MAP", 792, 218, 394, 30, 15, Muted, weight: 600);
                T("map-title", area.Name, 792, 250, 394, 44, 26, font: PanelFont.Display, weight: 500);
                LightMap("area-map", area, area.Id == state.Areas.Selected ? state.LightColours : new string[0], 792, 305, 372, 250);
                if (area.Lights.HasValue) T("map-caption", area.Lights + " lights around the TV", 792, 560, 394, 32, 16, Muted);
            }
            if (count > 4) T("list-position", (focus + 1) + " / " + (count + 1), 72, 590, 1136, 32, 14, Muted, PanelFont.Mono, right: true);
            FooterHints("vertical", "Confirm", "Cancel", "Browsing changes nothing until you press OK");
        }
        private void Colours(PanelNavigation nav, PanelViewState state)
        {
            PageHeading("Choose your color style", "How each light picks its color from the edge of the picture · Saved for this TV.");
            for (int i = 0; i < 2; i++)
            {
                int x = 72 + i * 584; string id = "row-" + i;
                Surface(id, x, 214, 552, 346, 28, nav.ColourFocus == i);
                Glyph(id + "-illustration", "colour", i + 1, x + 23, 237, 506, 206);
                T(id + "-title", i == 0 ? "Average" : "Dominant", x + 23, 453, 260, 48, 28, font: PanelFont.Display, weight: nav.ColourFocus == i ? 600 : 500);
                string mode = i == 0 ? ColourModes.Average : ColourModes.Dominant;
                if (state.Colours.Selected == mode) Chip(id + "-value", state.Colours.Pending ? "Saving…" : "Current", x + 412, 462, 116);
                else if (i == 1) Chip(id + "-experiment", "Experimental", x + 374, 462, 154, Daylight);
                T(id + "-hint", i == 0 ? "Blends nearby colors for a softer look." : "Picks a stronger local color.", x + 23, 504, 506, 38, 19, Muted);
            }
            if (!state.CanConfigure) Notice("colour-note", "Finish setup to apply a style. Open Help.", 72, 572, 1136, 44);
            FooterHints("horizontal", "Save", "Cancel", "Browsing changes nothing until you press OK");
        }
        // Sub-line of the Home tile: what the level does, in a few words.
        internal static string BrightnessHint(string level)
        {
            return level == BrightnessLevels.Dim ? "Half the light"
                : level == BrightnessLevels.Bright ? "Lifts darker scenes"
                : level == BrightnessLevels.Brighter ? "A stronger lift"
                : level == BrightnessLevels.Brightest ? "Bright even in dark scenes" : "Matches the picture";
        }
        // One line for the focused card. The factor comes from the level itself,
        // so retuning BrightnessLevels cannot leave the menu describing old values.
        internal static string BrightnessDetail(string level)
        {
            string lift = "up to " + BrightnessLevels.Lift(level).ToString("0.#", CultureInfo.InvariantCulture) + "×";
            return level == BrightnessLevels.Dim ? "Half as much light as Standard, for a dark room."
                : level == BrightnessLevels.Bright ? "Lifts darker scenes " + lift + ". Bright scenes barely change."
                : level == BrightnessLevels.Brighter ? "Lifts darker scenes " + lift + ", so dim scenes stay lively."
                : level == BrightnessLevels.Brightest ? "Lifts darker scenes " + lift + ". The lights stay bright; dark scenes may flicker more."
                : "The light matches the picture, as in earlier versions. The default.";
        }
        // A dark, a medium and a bright scene, as the strongest linear-light
        // component of a light's colour. Bars are drawn in display (sRGB) terms,
        // which is closer to how bright each looks than linear light would be.
        internal static readonly double[] BrightnessScenes = { .01, .1, .5 };
        internal const int BrightnessBar = 120;
        internal static int BrightnessBarHeight(double linear)
        { return Math.Max(2, (int)Math.Round(Colour.LinearToSrgb(linear) * BrightnessBar)); }

        internal static string BrightnessPreviewNote(PanelViewState state)
        {
            return state.Enabled && state.ServiceState == "streaming"
                ? "Your lights show the highlighted level · OK saves it" : "Start sync to see each level on your lights";
        }
        // Five rising steps, lit up to the chosen level: its place on the scale.
        private void BrightnessMeter(string id, string level, int x, int y)
        {
            Surface(id, x, y, 120, 84, 12);
            int chosen = Math.Max(0, Array.IndexOf(PanelNavigation.BrightnessChoices, level));
            for (int i = 0; i < PanelNavigation.BrightnessChoices.Length; i++)
            {
                int height = 14 + i * 12;
                Rect(id + "-step-" + i, x + 14 + i * 20, y + 72 - height, 12, height, i <= chosen ? Accent : "4A4456");
            }
        }
        private void Brightness(PanelNavigation nav, PanelViewState state)
        {
            PageHeading("Choose your brightness", "How strongly the lights follow the picture · Saved for this TV.");
            string[] levels = PanelNavigation.BrightnessChoices;
            for (int i = 0; i < levels.Length; i++)
            {
                int x = 72 + i * 231; string id = "row-" + i, level = levels[i];
                bool focused = nav.BrightnessFocus == i;
                Surface(id, x, 212, 212, 268, 24, focused);
                double scale = BrightnessLevels.Scale(level), lift = BrightnessLevels.Lift(level);
                for (int scene = 0; scene < BrightnessScenes.Length; scene++)
                {
                    double picture = BrightnessScenes[scene];
                    int left = x + 16 + scene * 68;
                    int before = BrightnessBarHeight(picture), after = BrightnessBarHeight(BrightnessLevels.Curve(picture, lift) * scale);
                    Rect(id + "-picture-" + scene, left, 364 - before, 18, before, "4A4456");
                    Rect(id + "-light-" + scene, left + 26, 364 - after, 18, after, Accent);
                }
                Rect(id + "-base", x + 16, 364, 180, 1, Seam);
                T(id + "-title", BrightnessLevels.Label(level), x + 16, 378, 180, 40, 24, font: PanelFont.Display, weight: focused ? 600 : 500);
                if (state.Brightness.Selected == level) Chip(id + "-value", state.Brightness.Pending ? "Saving…" : "Current", x + 16, 426, 116);
            }
            T("brightness-detail", BrightnessDetail(levels[nav.BrightnessFocus]), 72, 498, 1136, 40, 19, Muted);
            if (!state.CanConfigure) Notice("brightness-note", "Finish setup to change the brightness. Open Help.", 72, 572, 1136, 44);
            else
            {
                Rect("legend-picture", 74, 586, 18, 12, "4A4456"); T("legend-picture-label", "The picture", 104, 575, 130, 36, 16, Muted);
                Rect("legend-light", 252, 586, 18, 12, Accent); T("legend-light-label", "Your lights", 282, 575, 130, 36, 16, Muted);
                T("legend-scenes", "Each card: a dark, a medium and a bright scene", 700, 575, 508, 36, 16, Muted, right: true);
            }
            // While sync runs, the scene the menu holds is shown at the highlighted level.
            FooterHints("horizontal", "Save", "Cancel", BrightnessPreviewNote(state));
        }
        private void Response(PanelNavigation nav, PanelViewState state)
        {
            PageHeading("Response experiment", "Compare with Average color and the same test sequence. Saved for this TV.");
            // The integrated Fast profile adds a fourth choice. Preserve the
            // approved 3-card geometry with a sliding window, never tiny text.
            string[] hints = { "The earlier default: capture-rate smoothing and sending.", "No temporal smoothing; sends fresh captures.",
                "Default. One linear-light response stage, rendered at 25 Hz.", "Quicker fades and small changes; may show more dark-scene noise." };
            int start = Math.Max(0, nav.ResponseFocus - 2);
            for (int slot = 0; slot < 3 && start + slot < PanelNavigation.Responses.Length; slot++)
            {
                int i = start + slot, x = 72 + slot * 387; string id = "row-" + i, mode = PanelNavigation.Responses[i];
                Surface(id, x, 212, 362, 346, 24, nav.ResponseFocus == i);
                if (i == 3) Image(id + "-graph", "response-fast.png", x + 21, 233, 320, 150);
                else Glyph(id + "-graph", "response", i == 0 ? 1 : i == 1 ? 2 : 4, x + 21, 233, 320, 150);
                T(id + "-title", i == 3 ? "Fast" : ResponseModes.Label(mode), x + 21, 397, 320, 44, 26, font: PanelFont.Display, weight: nav.ResponseFocus == i ? 600 : 500);
                if (state.Response.Selected == mode) Chip(id + "-value", state.Response.Pending ? "Saving…" : "Selected", x + 21, 445, 116);
                else if (i == 3) Chip(id + "-experiment", "Experimental", x + 21, 445, 154, Daylight);
                T(id + "-hint", hints[i], x + 21, 482, 320, 64, 18, Muted, single: false);
            }
            T("response-position", (nav.ResponseFocus + 1) + " / " + PanelNavigation.Responses.Length, 1100, 580, 108, 32, 14, Muted, PanelFont.Mono, right: true);
            Rect("legend-picture", 74, 592, 28, 2, "4A4456"); T("legend-picture-label", "The picture changes", 114, 575, 200, 36, 16, Muted);
            Rect("legend-light", 332, 592, 28, 2, Accent); T("legend-light-label", "How the light follows", 372, 575, 240, 36, 16, Muted);
            FooterHints("horizontal", "Save", "Cancel");
        }
        private void Help(PanelNavigation nav, PanelViewState state)
        {
            bool update = state.UpdateVersion.Length > 0;
            PageHeading("Help", "Overscan v" + PanelProtocol.Version + (update
                ? " · v" + state.UpdateVersion + " is available: reinstall Overscan for Hue with Apps2Samsung. Settings are kept."
                : " · Free & open source"), update ? Daylight : Muted);
            string[] titles = { !state.CanConfigure ? "Getting started" : "Lights aren't following?", "Sharing a Hue Bridge?", "After an update", "New or reset bridge?" };
            string[] bodies = { !state.CanConfigure ? "Create an Entertainment area in the Hue app. Use Change bridge to run pairing on this TV."
                : "Choose " + (state.Enabled ? "Resume & watch" : "Start sync & watch") + " to leave the menu. Check the selected room.",
                "Stop sync on the other TV first. Only one TV can sync at a time.",
                "If the service won't start, fully restart the TV. Standby may leave the old service running.",
                "Change bridge forgets this TV's pairing and opens setup again." };
            for (int i = 0; i < 4; i++)
            {
                int x = 72 + i % 2 * 576, y = 210 + i / 2 * 139;
                Surface("help-card-" + i, x, y, 560, 124);
                Dot("help-orb-" + i, x + 22, y + 24, 48, Spectrum[i], .14f);
                Glyph("help-glyph-" + i, "help", i + 1, x + 35, y + 37, 22, 22);
                T("help-title-" + (i + 1), titles[i], x + 90, y + 12, 438, 38, 21, font: PanelFont.Display, weight: 600);
                T("help-body-" + (i + 1), bodies[i], x + 90, y + 50, 438, 66, 17, Muted, single: false);
            }
            Button("technical", "Technical details", 72, 497, 362, 62, nav.HelpFocus == PanelNavigation.HelpDetails);
            Button("change-bridge", "Change bridge", 459, 497, 362, 62, nav.HelpFocus == PanelNavigation.HelpChangeBridge);
            Button("calibration", state.Calibration.Saved ? "Alignment saved" : "Strip calibration", 846, 497, 362, 62,
                nav.HelpFocus == PanelNavigation.HelpCalibration, enabled: state.CanConfigure && state.Calibration.Available);
            FooterHints("horizontal", "Choose", "Main menu");
        }
        private void Settings(PanelNavigation nav, PanelViewState state)
        {
            PageHeading("Settings", "Saved on this TV. Press OK to open a page or change a switch.");
            int focus = nav.SettingsFocus;
            int rows = state.CaptureChoiceAvailable ? 6 : 5;
            string response = state.Response.Selected;
            SettingsRow("response", "Response experiment", "How closely the lights follow the picture. Compare with Average color.",
                state.Response.Pending ? "Saving…" : response == ResponseModes.Fast ? "Fast" : ResponseModes.Label(response),
                0, focus == PanelNavigation.SettingsResponse, true, rows: rows);
            SettingsRow("external-access", "External access", "Pair Home Assistant or another local client to control sync and settings.",
                !state.Reached ? "" : state.ApiClients == 0 ? "No devices" : state.ApiClients + (state.ApiClients == 1 ? " device" : " devices"),
                1, focus == PanelNavigation.SettingsApi, true, rows: rows);
            SettingsRow("wake", "Resume on wake", state.Wake.Selected
                ? "Resume sync on wake. After a restart you may need to open Overscan."
                : "Release lights in standby. Resume sync when you open Overscan.",
                state.Wake.Pending ? "Saving…" : state.Wake.Selected ? "On" : "Off",
                2, focus == PanelNavigation.SettingsWake, false, state.CanConfigure, rows);
            SettingsRow("art", "Art Mode", "Choose what happens to the lights while The Frame shows artwork.",
                state.Art.Pending ? "Saving…" : ArtMode.Label(state.Art.Selected),
                3, focus == PanelNavigation.SettingsArt, true, state.CanConfigure, rows);
            SettingsRow("after-sync", "When sync stops", "Choose who sets the lights after a stop, standby or Art Mode pause.",
                state.AfterSync.Pending ? "Saving…" : RestoreMode.Label(state.AfterSync.Selected),
                4, focus == PanelNavigation.SettingsAfterSync, true, state.CanConfigure, rows);
            // Offered only where standard screen capture did not load; elsewhere it would do nothing.
            if (state.CaptureChoiceAvailable)
                SettingsRow("alternative-capture", "Alternative video capture",
                    "Reads video frames when standard screen capture is unavailable.",
                    state.AlternativeCapture ? "On" : "Off",
                    5, focus == PanelNavigation.SettingsCapture, false, state.CanConfigure, rows);
            FooterHints("vertical", "Choose", "Main menu");
        }

        private void AfterSync(PanelNavigation nav, PanelViewState state)
        {
            PageHeading("When sync stops", "This applies when you stop sync, the TV goes to sleep or artwork pauses sync.");
            string[] hints = {
                "Follow the Hue area's stop setting if detected. Otherwise use Overscan.",
                "Let Hue decide. Overscan releases the lights and leaves them alone.",
                "Restore the settings saved before sync, even if Hue recalls a scene."
            };
            for (int i = 0; i < PanelNavigation.AfterSyncChoices.Length; i++)
            {
                string choice = PanelNavigation.AfterSyncChoices[i];
                string value = choice != state.AfterSync.Selected ? null : state.AfterSync.Pending ? "Saving…" : "Selected";
                SettingsRow("after-" + choice, RestoreMode.Label(choice), hints[i], value, i, nav.AfterSyncFocus == i,
                    false, state.CanConfigure);
            }
            T("after-tip", "To return to your previous light settings, choose Last on for this Entertainment area in the Hue app.",
                76, 542, 1128, 48, 18, Muted);
            FooterHints("vertical", "Choose", "Settings");
        }

        private void Art(PanelNavigation nav, PanelViewState state)
        {
            PageHeading("Art Mode", "Pausing releases your lights. Returning to TV resumes sync only if you left it on.");
            string[] hints = {
                "Let your lights follow artwork as they do during normal viewing.",
                "Pause during artwork and fade back into sync when the TV reports its return.",
                state.ApiClients == 0 ? "Pair a device in External access first." :
                    "Wait for a paired automation to report whether Art Mode is on after each wake."
            };
            for (int i = 0; i < PanelNavigation.ArtChoices.Length; i++)
            {
                string choice = PanelNavigation.ArtChoices[i];
                string value = choice != state.Art.Selected ? null : state.Art.Pending ? "Saving…" : "Selected";
                SettingsRow("art-" + choice, ArtMode.Label(choice), hints[i], value, i, nav.ArtFocus == i, false,
                    state.CanConfigure && (choice != ArtMode.External || state.ApiClients > 0));
            }
            string status = state.Art.Selected == ArtMode.KeepSyncing ? "Art Mode detection is off."
                : state.ArtStatus == "on" ? "Art Mode is on."
                : state.ArtSeen && state.ArtStatus == "off" ? "Art Mode was detected during this session. It is off now."
                : state.ArtPaused && state.ArtSeen ? "Sync is paused while waiting for a new Art Mode signal."
                : state.Art.Selected == ArtMode.Tv ? "No artwork detected yet. Switch to Art Mode, then return here to check."
                : state.ArtStatus == "off" ? "Art Mode is off."
                : state.Art.Selected == ArtMode.External ? "Waiting for a paired device to report Art Mode."
                : "Art Mode status is unknown.";
            T("art-status", status, 76, 542, 1128, 48, 18, Muted);
            FooterHints("vertical", "Choose", "Settings");
        }

        /// <summary>One Settings row: a page shows its value and ›, a switch shows On or Off.</summary>
        private void SettingsRow(string id, string title, string hint, string value, int row, bool focused, bool page, bool enabled = true, int rows = 3)
        {
            int stride = rows == 6 ? 69 : rows == 5 ? 82 : 104;
            int y = 212 + row * stride, height = stride - (rows >= 5 ? 6 : 12);
            Surface(id, 72, y, 1136, height, 20, focused, enabled ? "rest" : "disabled");
            int center = y + height / 2;
            int top = rows == 6 ? 30 : 34;
            T(id + "-title", title, 100, center - top, 780, top + 3, 22, enabled ? Ink : Dim, PanelFont.Display, focused ? 600 : 500);
            T(id + "-hint", hint, 100, center + 3, 780, top - 3, 16, Muted);
            if (page)
            {
                T(id + "-value", value, 900, y, 230, height, 18, Muted, right: true);
                T(id + "-arrow", "›", 1150, center - 22, 30, 60, 32, focused ? Accent : Muted);
            }
            else if (value != null) Chip(id + "-value", value, 1076, center - 15, 104, value == "Off" ? Muted : Accent);
        }
        private void Api(PanelNavigation nav, PanelViewState state)
        {
            PageHeading("External access", "Pair trusted devices on your home network to control sync, brightness, color, response and room.");
            bool code = state.ApiCode.Length > 0;
            Surface("api-code-card", 72, 214, 552, 340);
            T("api-code-label", "PAIRING CODE", 100, 236, 496, 32, 15, Muted, weight: 600);
            if (code) T("api-code", string.Join(" ", state.ApiCode.ToCharArray()), 100, 282, 496, 96, 64, Accent, PanelFont.Mono, 600);
            else T("api-code", !state.Reached ? "Waiting for the TV service…" : "Getting a code…", 100, 306, 496, 48, 24, Muted);
            T("api-code-hint", "Works only while this screen is open, and only once.", 100, 392, 496, 34, 17, Muted);
            Rect("api-seam", 100, 446, 496, 1, Seam);
            bool registered = state.ApiRegistered.Length > 0;
            Dot("api-status-dot", 102, 474, 10, registered ? Daylight : Accent);
            if (!registered) Motion(PanelMotion.Blink);
            T("api-status", registered ? "Registered " + Short(state.ApiRegistered, 40) : "Waiting for a device…", 124, 462, 472, 36, 19,
                weight: registered ? 600 : 500);
            T("api-clients", state.ApiClients == 0 ? "No devices can control sync yet."
                : state.ApiClients + (state.ApiClients == 1 ? " device can" : " devices can") + " control sync.", 124, 500, 472, 34, 17, Muted);

            Surface("api-steps-card", 656, 214, 552, 340);
            T("api-steps-title", "On your device", 680, 230, 504, 38, 21, font: PanelFont.Display, weight: 600);
            string url = "http://" + (state.ApiAddress.Length > 0 ? state.ApiAddress : "<this TV>") + ":" + state.ApiPort;
            T("api-step-1", "1. Send the code and a name to", 680, 278, 504, 30, 17, Muted);
            T("api-register", "POST " + url + "/v1/register", 680, 308, 504, 30, 16, Ink, PanelFont.Mono);
            T("api-register-body", "{\"code\": \"…\", \"name\": \"Home Assistant\"}", 680, 338, 504, 30, 16, Ink, PanelFont.Mono);
            T("api-step-2", "2. Keep the username and API key it returns.", 680, 384, 504, 30, 17, Muted);
            T("api-step-3", "3. Use Digest authentication to control sync.", 680, 430, 504, 30, 17, Muted);
            T("api-control", "POST /v1/start · POST /v1/stop", 680, 460, 504, 30, 16, Ink, PanelFont.Mono);
            T("api-auth", "user = name, password = API key", 680, 490, 504, 30, 16, Ink, PanelFont.Mono);
            string target = nav.ApiForgetTarget;
            bool canForget = state.Reached && state.ApiClients > 0 && (target == null || Array.IndexOf(state.ApiNames, target) >= 0);
            if (nav.ApiForgetConfirm)
            {
                if (target != null)
                    T("api-forget-question", "Forget “" + target + "”?", 72, 574, 666, 40, target.Length > 44 ? 14 : 19, font: PanelFont.Mono);
                else
                    T("api-forget-question", "Forget " + (state.ApiClients == 1 ? "the registered device" : "all " + state.ApiClients + " devices")
                        + "? Each must register again.", 72, 574, 640, 40, 19, weight: 600);
                Button("api-forget-cancel", target == null ? "Keep devices" : "Keep device", 760, 568, 210, 52, nav.ApiForgetFocus == 0);
                Button("api-forget-confirm", target == null ? "Forget all" : "Forget device", 998, 568, 210, 52, nav.ApiForgetFocus == 1, enabled: canForget);
                FooterHints("horizontal", "Confirm", "Cancel");
            }
            else
            {
                Button("api-forget", target == null ? "Forget devices" : "Forget device", 72, 568, 266, 52, canForget, enabled: canForget);
                if (state.ApiNames.Length > 0)
                    T("api-device", target == null ? "‹  All devices  ›" : "‹  “" + target + "”  ›", 370, 574, 838, 40, 17, Muted, PanelFont.Mono);
                FooterHints(state.ApiNames.Length > 0 ? "horizontal" : "", canForget ? "Review" : "", "Settings", "Use a trusted network. Pairing sends the key over HTTP.");
            }
        }
        private void Details(PanelNavigation nav, PanelViewState state)
        {
            PageHeading("Technical details", "These reports can help when opening an issue on GitHub.");
            var tabs = new List<string> { "Connection", "Timings", "Messages" };
            if (state.PowerReport.Length > 0) tabs.Add("Power & API");
            if (state.Capture.Length > 0) tabs.Add("Capture test");
            int focus = Math.Min(nav.DetailFocus, tabs.Count - 1), width = state.DetailTabs >= 4 ? 140 : 148;
            int left = 1208 - tabs.Count * (width + 6);
            // Tabs above the report leave the longer diagnostic subtitle room.
            for (int i = 0; i < tabs.Count; i++)
            {
                Surface("tab-bg-" + i, left + i * (width + 6), 204, width, 44, 22, style: focus == i ? "primary" : "rest");
                T("tab-" + i, tabs[i], left + i * (width + 6) + 16, 208, width - 28, 36, 17, focus == i ? Wick : Muted, weight: focus == i ? 600 : 500);
            }
            if (focus == 0)
            {
                Surface("connection-report", 72, 267, 552, 340);
                string[] keys = { "TV service", "Session", "Sync requested", "Entertainment area", "Color", "Brightness", "Response" };
                string[] values = { state.Reached ? "Connected" : "Not connected", state.ServiceState, state.Enabled ? "On" : "Off",
                    state.Areas.SelectedName, state.Colours.Selected, state.Brightness.Selected, ResponseModes.Label(state.Response.Selected) };
                // Seven rows share the height the six had at a 50 px pitch.
                for (int i = 0; i < keys.Length; i++)
                {
                    T("connection-key-" + i, keys[i], 94, 277 + i * 46, 200, 40, 17, Muted, PanelFont.Mono);
                    T("connection-value-" + i, values[i], 302, 277 + i * 46, 300, 40, 17, Ink, PanelFont.Mono);
                    if (i < keys.Length - 1) Rect("connection-seam-" + i, 94, 320 + i * 46, 508, 1, Seam);
                }
                Surface("streaming-report", 656, 267, 552, 340);
                T("streaming-title", "Streaming report", 680, 282, 390, 38, 21, font: PanelFont.Display, weight: 600);
                if (state.LightColours.Length > 0)
                {
                    int count = state.LightColours.Length, pitch = Math.Min(80, 496 / count);
                    for (int i = 0; i < count; i++)
                    {
                        var c = PanelColour.Parse(state.LightColours[i]);
                        double luma = .2126 * Colour.SrgbToLinear(c.Red / 255.0) + .7152 * Colour.SrgbToLinear(c.Green / 255.0) + .0722 * Colour.SrgbToLinear(c.Blue / 255.0);
                        int h = 20 + (int)(luma * 80), x = 684 + i * pitch;
                        Rect("channel-" + i, x, 444 - h, Math.Max(8, pitch - 12), h, state.LightColours[i]);
                        if (count <= 10) T("channel-label-" + i, "ch " + (i + 1), x, 446, pitch, 28, 13, Muted, PanelFont.Mono);
                    }
                    if (state.Sending) { Dot("streaming-live", 1118, 295, 8, Spectrum[0]); T("live-label", "Live", 1136, 282, 60, 38, 16, Muted); }
                }
                string[] wanted = { "sent", "publication_age_mean" };
                var tokens = (state.Stats ?? "").Split(' ').Select(t => t.Split('=')).Where(t => t.Length == 2).ToArray();
                bool parsed = wanted.All(key => tokens.Any(t => t[0] == key));
                if (parsed)
                    for (int i = 0; i < wanted.Length; i++)
                    { T("stats-label-" + i, i == 0 ? "SEND RATE" : "PUBLICATION AGE", 684 + i * 254, 500, 242, 28, 13, Muted, PanelFont.Mono); T("stats-value-" + i, tokens.First(t => t[0] == wanted[i])[1], 684 + i * 254, 532, 242, 42, 24, font: PanelFont.Mono, weight: 500); }
                else
                {
                    bool hasBars = state.LightColours.Length > 0;
                    T("details-body", Wrap(state.Stats.Length > 0 ? state.Stats : "No streaming report yet.", 48, hasBars ? 3 : 6),
                        680, hasBars ? 500 : 330, 504, hasBars ? 92 : 256, 17, Muted, PanelFont.Mono, single: false);
                }
            }
            else
            {
                string body;
                if (focus == 3 && state.PowerReport.Length > 0) body = state.PowerReport;
                else if (focus >= 3) body = state.Capture;
                else if (focus == 1) body = "Startup\n" + (state.Startup.Length > 0 ? state.Startup : "No startup report yet.") + "\n\nShutdown\n" + (state.Shutdown.Length > 0 ? state.Shutdown : "No shutdown report yet.");
                else
                {
                    var messages = new List<string>();
                    foreach (string message in new[] { state.ConnectionError, state.Error, state.AreasError, state.Warning, CaptureHealth.Describe(state.CaptureProblem) })
                        if (!string.IsNullOrWhiteSpace(message) && !messages.Contains(message)) messages.Add(message);
                    body = messages.Count > 0 ? string.Join("\n\n", messages) : "No problems reported.";
                }
                Surface("details-bg-surface", 72, 267, 1136, 340);
                // Stable ID for the panel report bounds checks.
                Elements[Elements.Count - 1].Id = "details-bg";
                T("details-body", Wrap(body, 92, 12), 96, 279, 1088, 316, 16, Ink, PanelFont.Mono, single: false);
            }
            FooterHints("report", "", "Help", "v" + PanelProtocol.Version);
        }
        private void ListRow(string id, string title, string value, int x, int y, int w, int h, bool focused, bool action = false)
        {
            Surface(id, x, y, w, h, 20, focused, action ? "action" : "rest");
            int meta = value.Length > 0 ? 170 : 42;
            T(id + "-title", title, x + 22, y + 8, w - meta - 44, h - 16, action ? 19 : 22, action ? Muted : Ink,
                action ? PanelFont.Body : PanelFont.Display, focused ? 600 : 500);
            if (value == "Current" || value == "Saving…") Chip(id + "-value", value, x + w - 150, y + (h - 30) / 2, 116);
            else T(id + "-value", value, x + w - meta - 18, y + 8, meta, h - 16, 16, Muted, right: true);
            if (focused) T(id + "-arrow", "›", x + w - 31, y + 8, 22, h - 16, 26, Accent);
        }
        private void PageHeading(string title, string subtitle, string colour = Muted)
        {
            T("page-title", title, 72, 96, 1136, 70, 40, font: PanelFont.Display, weight: 600);
            T("page-subtitle", subtitle, 72, 155, 1136, 40, 18, colour);
        }
        private void Heading(string id, string text, int x, int y, int width, int height, float size)
        {
            // Each authored line remains a separate single-line native label:
            // the 2019 device clips large multi-line labels despite preview fit.
            string[] lines = text.Split('\n');
            int lineHeight = height / Math.Max(1, lines.Length);
            for (int i = 0; i < lines.Length; i++)
                Text(id + "-" + i, lines[i], x, y + i * 60 + 14, width, Math.Max(84, lineHeight), size, Ink, singleLine: true, font: PanelFont.Display, weight: 600);
        }
        internal void Rect(string id, int x, int y, int w, int h, string colour, int radius = 0, float alpha = 1)
        { Elements.Add(new PanelElement { Id = id, X = x, Y = y, Width = w, Height = h, Colour = PanelColour.WithAlpha(colour, alpha), Radius = radius }); }
        internal void Circle(string id, int x, int y, int diameter, string colour, float alpha = 1)
        { Rect(id, x, y, diameter, diameter, colour, diameter / 2, alpha); }
        internal void Image(string id, string asset, int x, int y, int w, int h, string tint = null, float opacity = 1,
            PanelImageBorder border = default(PanelImageBorder))
        { Elements.Add(new PanelElement { Id = id, Kind = PanelElementKind.Image, Asset = PanelElement.AssetFileName(asset), X = x, Y = y,
            Width = w, Height = h, Tint = tint, Opacity = opacity, Border = border }); }
        internal void Text(string id, string text, int x, int y, int w, int h, float size, string colour,
            bool right = false, bool singleLine = false, PanelFont font = PanelFont.System, int weight = 400)
        { Elements.Add(new PanelElement { Id = id, Text = text, X = x, Y = y, Width = w, Height = h, PointSize = size,
            Colour = colour, Right = right, SingleLine = singleLine, Font = font, Weight = weight }); }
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

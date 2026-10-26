using System;
using System.Linq;

namespace TizenHueSync.Panel
{
    internal sealed partial class PanelScene
    {
        private void Setup(PanelNavigation nav, PanelViewState state)
        {
            var setup = state.Setup;
            if (nav.Page == PanelPage.Reset)
            {
                PageHeading("Change your bridge?", "Reset pairing on this TV.");
                T("reset-title", "A fresh connection.", 72, 205, 532, 58, 32, font: PanelFont.Display, weight: 600);
                T("reset-body", "Stop syncing and return control to Hue. Then forget this TV's pairing so you can connect to this bridge or a new one.",
                    72, 269, 532, 100, 21, Muted, single: false);
                Glyph("reset-shield", "reset-confirm", 1, 72, 387, 20, 20);
                T("reset-note", "Your Hue rooms and other TVs' pairings stay as they are.", 106, 374, 498, 48, 18, Daylight, single: false);
                Surface("handoff", 676, 210, 532, 210, 28);
                for (int i = 0; i < 3; i++)
                {
                    Dot("handoff-scene-" + i, 714 + i * 42, 269, 24, state.LightColours.Length > i ? state.LightColours[i] : Spectrum[i]);
                    Dot("handoff-hue-" + i, 1010 + i * 42, 269, 24, Accent);
                }
                Glyph("handoff-arrow", "reset-confirm", 2, 922, 269, 40, 24);
                T("handoff-before", "Overscan sync", 702, 322, 210, 38, 18, Muted);
                T("handoff-after", "Back to Hue", 1000, 322, 190, 38, 18, Muted);
                Button("reset-cancel", "Keep current pairing", 72, 444, 532, 80, nav.ResetFocus == 0, true, !setup.Busy, "check");
                Button("reset-confirm", "Stop & reset pairing", 676, 444, 532, 80, nav.ResetFocus == 1, enabled: !setup.Busy, glyph: "retry");
                FooterHints("all", "Confirm", "Cancel"); return;
            }
            if (nav.Page == PanelPage.ManualIp)
            {
                PageHeading("Enter your bridge's IP", "Find it in the Hue phone app's bridge settings.");
                Glyph("ip-horizontal", "colour", 3, 72, 224, 28, 28); T("ip-choose", "Choose a box", 110, 220, 190, 36, 18, Muted);
                Glyph("ip-vertical", "home-syncoff", 8, 330, 224, 28, 28); T("ip-change", "Change its number", 368, 220, 220, 36, 18, Muted);
                Surface("ip-numbers", 650, 224, 48, 28, 8); T("ip-key", "0–9", 659, 224, 40, 28, 13, font: PanelFont.Mono, weight: 600);
                T("ip-number-hint", "Number keys work too", 708, 220, 360, 36, 18, Muted);
                for (int i = 0; i < 4; i++)
                {
                    int x = 72 + i * 302;
                    Surface("octet-" + i, x, 298, 230, 108, 24, nav.IpFocus == i);
                    T("octet-number-" + i, nav.IpOctets[i].ToString(), x + 30, 311, 174, 82, 52, nav.IpFocus == i ? "FFF1DA" : Ink,
                        PanelFont.Mono, nav.IpFocus == i ? 600 : 500);
                    if (i < 3) T("ip-dot-" + i, ".", x + 252, 310, 40, 82, 52, Dim, PanelFont.Mono);
                    if (nav.IpFocus == i)
                    { Image("ip-up", "icon-up.png", x + 104, 266, 22, 14, Accent); Motion(PanelMotion.Caret); Image("ip-down", "icon-down.png", x + 104, 418, 22, 14, Accent); Motion(PanelMotion.Caret, 700); }
                }
                int buttonY = setup.Message.Length > 0 ? 534 : 458;
                if (setup.Message.Length > 0) Notice("ip-message", setup.Message, 72, 452, 1136, 60);
                Button("ip-connect", setup.Busy ? "Checking bridge…" : "Find this bridge", 72, buttonY, 532, 80,
                    nav.IpFocus == 4, true, true, "find", setup.Busy);
                FooterHints("", "Next / Find bridge", "Cancel"); return;
            }
            if (setup.Stage == "resetting")
            {
                PageHeading("Returning control to Hue…", "Stopping sync before forgetting this TV's pairing.");
                Heading("reset-progress", "Setup will reopen\nwhen sync has stopped.", 72, 211, 1050, 140, 39);
                string[] titles = { "Stop sync", "Restore lights", "Forget pairing" };
                string[] notes = { "", "Returning previous settings", "Waiting" };
                Rect("reset-wire", 172, 431, 780, 2, Seam);
                for (int i = 0; i < 3; i++)
                {
                    int x = 152 + i * 380;
                    Dot("reset-step-" + i, x, 402, 62, Focus);
                    if (i == 1) { Image("reset-spinner", "spinner.png", x + 3, 405, 56, 56); Motion(PanelMotion.Spin); }
                    T("reset-step-title-" + i, titles[i], x - 80, 480, 300, 42, 24, i == 1 ? Accent : Muted, PanelFont.Display, 500);
                    T("reset-step-note-" + i, notes[i], x - 80, 524, 350, 36, 17, Muted);
                }
                // No fabricated completed substeps: the service does not publish them.
                FooterHints("", "", "Return to TV", "Reset will finish in the background"); return;
            }
            if (setup.Stage == "reset_failed")
            {
                PageHeading("Reset couldn't finish", "Your pairing is still saved on this TV.");
                Notice("reset-failure", setup.Message, 72, 260, 1136, 130);
                Button("reset-retry", "Try reset again", 72, 450, 532, 88, true, true, !setup.Busy, "find");
                FooterHints("", "Retry reset", "TV"); return;
            }
            if (setup.Stage == "welcome" || setup.Stage == "button")
            {
                bool button = setup.Stage == "button";
                if (button) Steps(72, 125, 1);
                else T("setup-step", "WELCOME · Overscan v" + PanelProtocol.Version, 72, 128, 532, 38, 15, Accent, weight: 600);
                Heading("setup-title", button ? "Press the\nbridge button." : "Meet your\nHue Bridge.", 72, button ? 158 : 174, 532, 140, 43.5f);
                T("setup-body", button ? (setup.Busy ? "Your TV will continue automatically." : "Give it one quick press,\nthen choose " + (setup.Message.Length == 0 ? "Pair this TV." : "Try pairing again."))
                    : "Pair once. This TV remembers your bridge.", 72, button ? 306 : 322, 532, button ? 74 : 54, 21, Muted, single: false);
                Button("setup-primary", setup.Busy ? (button ? "Waiting for button…" : "Finding bridges…")
                    : button ? (setup.Message.Length == 0 ? "Pair this TV" : "Try pairing again") : "Find my bridge",
                    72, button ? 416 : 401, 532, 88, nav.SetupFocus == (button ? "pair" : "discover"), true, true, button ? "pair" : "find", setup.Busy);
                Button("setup-secondary", button ? "Choose another bridge" : "Enter bridge IP manually", 72, button ? 524 : 509, 370, 52,
                    nav.SetupFocus == (button ? "discover" : "manual"), enabled: !setup.Busy, glyph: "back");
                if (button)
                {
                    Image("bridge-under-glow", "light-falloff.png", 720, 370, 444, 200, Daylight, .35f);
                    Image("bridge-body", "bridge.png", 774, 180, 336, 336);
                    Dot("bridge-button", 898, 322, 88, "FAF8F4"); Motion(PanelMotion.Press);
                    for (int i = 0; i < 3; i++) { Dot("bridge-led-" + i, 854 + i * 48, 264, 12, Daylight); Motion(PanelMotion.Led, i * 300); }
                    for (int i = 0; i < 2; i++) { Image("bridge-ripple-" + i, "light-ring.png", 884, 306, 120, 120, Accent, .9f); Motion(setup.Busy ? PanelMotion.RippleFast : PanelMotion.Ripple, i * (setup.Busy ? 800 : 1200)); }
                    T("bridge-caption", "Hue Bridge", 774, 510, 336, 34, 18, Muted);
                    T("bridge-address", setup.BridgeIp, 774, 544, 336, 36, 18, font: PanelFont.Mono);
                    if (setup.Message.Length > 0) Notice("bridge-wait", setup.Message, 676, 570, 532, 48);
                    else if (setup.Busy) T("bridge-wait", "This can take up to 30 seconds.", 774, 580, 420, 34, 16, Muted);
                }
                else
                {
                    Surface("welcome-checklist", 676, 180, 532, 370, 28);
                    T("setup-checklist-title", "Before you start", 704, 202, 476, 50, 26, font: PanelFont.Display, weight: 600);
                    if (setup.Message.Length > 0) Notice("setup-message", setup.Message, 704, 268, 476, 108);
                    else
                    {
                        Glyph("welcome-network", "setup-welcome", 4, 704, 274, 20, 20);
                        T("setup-network", "TV and bridge on the same network", 740, 261, 438, 48, 18, Muted, single: false);
                        Glyph("welcome-bulb", "setup-welcome", 5, 704, 332, 20, 20);
                        T("setup-lights", "Lights and an Entertainment area\nset up in the Hue phone app", 740, 315, 438, 68, 18, Muted, single: false);
                    }
                    Rect("welcome-divider", 704, 396, 476, 1, Seam);
                    T("welcome-steps", "Three quick steps", 704, 410, 476, 34, 16, Muted);
                    Glyph("welcome-string", "setup-welcome", 6, 704, 438, 460, 112); Motion(PanelMotion.Sway);
                }
                FooterHints(setup.Busy ? "" : "vertical", setup.Busy ? "" : "Choose", setup.Busy ? "Cancel" : button ? "Bridges" : "TV",
                    button ? "Pairing waits up to 30 seconds" : ""); return;
            }
            bool rooms = setup.Stage == "areas";
            PageHeading(rooms ? "Choose your room" : "Choose your bridge", rooms ? "Entertainment areas from your paired bridge."
                : "Hue Bridges on your network. Select the one connected to your lights.");
            Steps(860, 116, rooms ? 2 : 0);
            var items = nav.SetupItems(state);
            int focus = Array.IndexOf(items, nav.SetupFocus), start = Math.Max(0, Math.Min(focus - 1, items.Length - 4));
            var selected = rooms && nav.SetupFocus != null && nav.SetupFocus.StartsWith("a:", StringComparison.Ordinal)
                ? setup.Areas.FirstOrDefault(a => a.Id == nav.SetupFocus.Substring(2)) : null;
            bool illustration = !rooms || selected?.Layout != null;
            string notice = !state.Reached ? "The TV service isn't replying. Press BACK to close and try reopening the app."
                : setup.Busy ? (rooms ? "Loading rooms…" : "Finding bridges…") : setup.Message;
            if (notice.Length > 0) Notice("setup-notice", notice, 72, 204, illustration ? 696 : 1136, 64);
            int top = notice.Length > 0 ? 280 : 210;
            for (int slot = 0; slot < 4 && start + slot < items.Length; slot++)
            {
                string item = items[start + slot], title = "", value = "";
                bool action = true;
                if (item.StartsWith("b:", StringComparison.Ordinal))
                { var bridge = setup.Bridges.First(b => b.Id == item.Substring(2)); title = bridge.Name; value = bridge.Ip; action = false; }
                else if (item.StartsWith("a:", StringComparison.Ordinal))
                { var area = setup.Areas.First(a => a.Id == item.Substring(2)); title = area.Name; value = area.Lights.HasValue ? area.Lights + " lights" : ""; action = false; }
                else if (item == "discover") title = "Search again";
                else if (item == "manual") title = "Enter bridge IP manually";
                else if (item == "areas") title = "Refresh rooms";
                else if (item == "reset") title = "Change bridge";
                ListRow("row-" + slot, title, value, 72, top + slot * 78, illustration ? 696 : 1136, 68, item == nav.SetupFocus && !setup.Busy, action);
            }
            if (!rooms)
            {
                Image("radar", "radar.png", 858, 230, 260, 260);
                Image("radar-sweep", "radar-sweep.png", 858, 230, 260, 260); Motion(PanelMotion.Sweep);
                for (int i = 0; i < setup.Bridges.Length; i++)
                {
                    var bridge = setup.Bridges[i]; uint hash = 2166136261;
                    foreach (char c in bridge.Id) { hash ^= c; hash *= 16777619; }
                    double angle = hash % 360 * Math.PI / 180, radius = 40 + hash % 65;
                    int x = 988 + (int)(Math.Cos(angle) * radius), y = 360 + (int)(Math.Sin(angle) * radius);
                    Dot("radar-blip-" + i, x - 5, y - 5, 10, nav.SetupFocus == "b:" + bridge.Id ? Accent : Muted);
                }
                T("radar-title", setup.Busy && setup.Bridges.Length == 0 ? "Searching…" : setup.Bridges.Length + " bridges found", 808, 505, 400, 40, 22, font: PanelFont.Display, weight: 500);
                T("radar-caption", "Searching this network and Hue discovery", 808, 545, 400, 42, 16, Muted, single: false);
            }
            else if (selected?.Layout != null)
            {
                T("setup-map-name", selected.Name, 808, 212, 400, 44, 24, font: PanelFont.Display, weight: 500);
                LightMap("setup-map", selected, new string[0], 812, 280, 372, 250);
            }
            if (items.Length > 4) T("setup-list-position", (Math.Max(0, focus) + 1) + " / " + items.Length, 72, 590, 1136, 32, 14, Muted, PanelFont.Mono, right: true);
            FooterHints(setup.Busy ? "" : "vertical", setup.Busy ? "" : "Choose", setup.Busy ? "Cancel" : "TV");
        }
        private void Steps(int x, int y, int current)
        {
            for (int i = 0; i < 3; i++)
            {
                Dot("step-dot-" + i, x + i * 42, y + 10, 14, i <= current ? Accent : Dim, i < current ? .55f : 1);
                if (i < 2) Rect("step-line-" + i, x + i * 42 + 16, y + 16, 26, 2, i < current ? Accent : Seam);
            }
            T("step-caption", (current + 1) + " / 3 · " + (current == 0 ? "FIND" : current == 1 ? "PAIR YOUR TV" : "ROOM"), x + 132, y, 216, 36, 15, Accent, weight: 600);
        }
    }
}

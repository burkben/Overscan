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
                Text("reset-title", "A fresh connection.", 74, 268, 1100, 64, 32, Ink);
                Text("reset-body", "Stop syncing and return control to Hue. Then forget this TV's pairing so you can connect to this bridge or a new one.",
                    74, 350, 1070, 95, 22, Muted);
                Text("reset-note", "Your Hue rooms and other TVs' pairings stay as they are.", 74, 458, 1100, 48, 18, Muted);
                Button("reset-cancel", "Keep current pairing", 72, 543, 544, 70, nav.ResetFocus == 0, true, !setup.Busy);
                Button("reset-confirm", "Stop & reset pairing", 664, 543, 544, 70, nav.ResetFocus == 1, enabled: !setup.Busy);
                Footer("ARROWS  Move     OK  Confirm     BACK  Cancel");
                return;
            }
            if (nav.Page == PanelPage.ManualIp)
            {
                PageHeading("Enter your bridge's IP", "Find it in the Hue phone app's bridge settings.");
                Text("ip-instructions", "LEFT / RIGHT chooses a box. UP / DOWN changes its number.\nYou can also use your remote's number keys.",
                    74, 244, 1110, 92, 21, Muted);
                for (int i = 0; i < 4; i++)
                {
                    Border("octet-" + i, 72 + i * 280, 367, 242, 94, nav.IpFocus == i ? Accent : Focus);
                    Text("octet-number-" + i, nav.IpOctets[i].ToString(), 94 + i * 280, 382, 198, 64, 34, Ink);
                    if (i < 3) Text("ip-dot-" + i, ".", 330 + i * 280, 382, 30, 64, 34, Muted);
                }
                Text("ip-message", Short(setup.Message, 110), 74, 478, 1130, 56, 17, Amber);
                Button("ip-connect", setup.Busy ? "Checking bridge…" : "Find this bridge", 72, 548, 544, 68,
                    nav.IpFocus == 4, true, !setup.Busy);
                Footer("OK  Next / Find bridge     BACK  Cancel");
                return;
            }
            if (setup.Stage == "resetting")
            {
                PageHeading("Returning control to Hue…", "Stopping sync before forgetting this TV's pairing.");
                Heading("reset-progress", "Setup will reopen\nwhen sync has stopped.", 72, 288, 1110, 170, 36);
                Footer("BACK  Return to TV · Reset will finish in the background");
                return;
            }
            if (setup.Stage == "reset_failed")
            {
                PageHeading("Reset couldn't finish", "Your pairing is still saved on this TV.");
                Text("reset-failure", setup.Message, 74, 290, 1110, 154, 26, Ink);
                Button("reset-retry", "Try reset again", 72, 528, 544, 78, true, true, !setup.Busy);
                Footer("OK  Retry reset     BACK  TV");
                return;
            }
            if (setup.Stage == "welcome" || setup.Stage == "button")
            {
                bool button = setup.Stage == "button";
                Text("setup-step", button ? "2 / 3  ·  PAIR YOUR TV" : "WELCOME  ·  Overscan v" + PanelProtocol.Version,
                    74, 166, 550, 34, 16, Accent);
                Heading("setup-title", button ? "Press the\nbridge button." : "Meet your\nHue Bridge.", 72, 207, 572, 168, 42);
                Text("setup-body", button ? (setup.Busy ? "Your TV will continue automatically."
                    : "Give it one quick press,\nthen choose " + (setup.Message.Length == 0 ? "Pair this TV." : "Try pairing again."))
                    : "Pair once. This TV remembers your bridge.", 74, 383, 552, 80, 19, Muted);
                Button("setup-primary", setup.Busy ? (button ? "Waiting for button…" : "Finding bridges…")
                    : button ? (setup.Message.Length == 0 ? "Pair this TV" : "Try pairing again") : "Find my bridge",
                    72, 480, 544, 78, nav.SetupFocus == (button ? "pair" : "discover"), true, !setup.Busy);
                Button("setup-secondary", button ? "Choose another bridge" : "Enter bridge IP manually", 72, 580, 544, 40,
                    nav.SetupFocus == (button ? "discover" : "manual"), enabled: !setup.Busy);
                if (button)
                {
                    Rect("bridge-body", 790, 224, 336, 234, "E1E5DE", 32);
                    Rect("bridge-button-ring", 908, 316, 100, 100, "ADB8A8", 50);
                    Rect("bridge-button", 916, 324, 84, 84, "F1F4EB", 42);
                    for (int i = 0; i < 3; i++) Rect("bridge-light-" + i, 900 + i * 50, 268, 12, 12, "68A1D1", 6);
                    Text("bridge-address", setup.BridgeIp, 704, 480, 504, 36, 18, Ink, true);
                    if (setup.Message.Length > 0 || setup.Busy)
                        Text("bridge-wait", setup.Message.Length > 0 ? setup.Message : "This can take up to 30 seconds.",
                            704, 526, 504, 94, setup.Message.Length > 0 ? 16 : 18, setup.Message.Length > 0 ? Amber : Muted);
                }
                else
                {
                    Text("setup-checklist-title", "Before you start", 722, 232, 480, 50, 26, Ink);
                    Text("setup-checklist", setup.Message.Length > 0 ? setup.Message
                        : "TV and bridge on the same network\n\nLights and an Entertainment area\nset up in the Hue phone app",
                        722, 316, 480, 252, 20, setup.Message.Length > 0 ? Amber : Muted);
                }
                Footer(setup.Busy ? "BACK  Cancel" : "UP / DOWN  Move     OK  Choose     BACK  " + (button ? "Bridges" : "TV"));
                return;
            }

            bool rooms = setup.Stage == "areas";
            PageHeading(rooms ? "Choose your room" : "Choose your bridge", rooms
                ? "3 / 3  ·  Entertainment areas from your paired bridge." : "1 / 3  ·  Hue Bridges on your network.");
            string notice = !state.Reached ? "The TV service isn't replying. Press BACK to close and try reopening the app."
                : setup.Busy ? (rooms ? "Loading rooms…" : "Finding bridges…")
                : setup.Message.Length != 0 ? setup.Message
                : rooms ? "Choose the lights for this TV. Sync starts when you're ready."
                : "Select the bridge connected to your lights.";
            Text("setup-notice", notice, 74, 214, 1128, 78, 18, setup.Message.Length > 0 ? Amber : Muted);
            var items = nav.SetupItems(state);
            int focus = Array.IndexOf(items, nav.SetupFocus);
            int start = Math.Max(0, Math.Min(focus - 1, items.Length - 4));
            for (int slot = 0; slot < 4 && start + slot < items.Length; slot++)
            {
                string item = items[start + slot], title = "", value = "";
                if (item.StartsWith("b:", StringComparison.Ordinal))
                {
                    var bridge = setup.Bridges.First(b => b.Id == item.Substring(2));
                    title = Short(bridge.Name, 48); value = bridge.Ip;
                }
                else if (item.StartsWith("a:", StringComparison.Ordinal)) title = Short(setup.Areas.First(a => a.Id == item.Substring(2)).Name, 64);
                else if (item == "discover") title = "Search again";
                else if (item == "manual") title = "Enter bridge IP manually";
                else if (item == "areas") title = "Refresh rooms";
                else if (item == "reset") title = "Change bridge";
                Row(slot, 302 + slot * 72, title, "", value, item == nav.SetupFocus && !setup.Busy, 64);
            }
            if (items.Length > 4) Text("setup-list-position", (Math.Max(0, focus) + 1) + " / " + items.Length + " · Scroll for more",
                72, 599, 1136, 28, 14, Muted, true);
            Footer(setup.Busy ? "BACK  Cancel" : "UP / DOWN  Move     OK  Choose     BACK  TV");
        }
    }
}

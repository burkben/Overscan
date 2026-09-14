using System;
using System.Collections.Generic;
using System.Linq;

namespace TizenHueSync.Panel
{
    internal sealed partial class PanelNavigation
    {
        public string SetupFocus { get; private set; }
        public int ResetFocus { get; private set; }
        public int IpFocus { get; private set; }
        public int[] IpOctets { get; } = new[] { 192, 168, 1, 1 };
        private string _setupStage;
        private bool _setupMoved, _ipEditing;

        public void UpdateSetup(PanelViewState state)
        {
            if (!state.Reached) return;
            string stage = state.Setup.Stage;
            if (stage != "ready")
            {
                if ((Page != PanelPage.ManualIp || (stage != "welcome" && stage != "bridges"))
                    && (Page != PanelPage.Reset || stage == "resetting" || _setupStage != stage))
                    Page = PanelPage.Setup;
                if (_setupStage != stage) { _setupMoved = false; SetupFocus = null; }
                var items = SetupItems(state);
                if (!_setupMoved && items.Length > 0) SetupFocus = items[0];
            }
            else if (Page == PanelPage.Setup || Page == PanelPage.ManualIp)
            { Page = PanelPage.Home; HomeFocus = Start; }
            _setupStage = stage;
        }

        public string[] SetupItems(PanelViewState state)
        {
            var items = new List<string>();
            switch (state.Setup.Stage)
            {
                case "welcome": items.Add("discover"); items.Add("manual"); break;
                case "bridges":
                    items.AddRange(state.Setup.Bridges.Select(b => "b:" + b.Id));
                    items.Add("discover"); items.Add("manual"); break;
                case "button": items.Add("pair"); items.Add("discover"); break;
                case "reset_failed": items.Add("reset"); break;
                case "areas":
                    items.AddRange(state.Setup.Areas.Select(a => "a:" + a.Id));
                    items.Add("areas"); items.Add("reset"); break;
            }
            return items.ToArray();
        }

        private PanelAction HandleSetup(PanelKey key, PanelViewState state)
        {
            if (key == PanelKey.Back)
            {
                if (Page == PanelPage.ManualIp && !state.Setup.Busy)
                { Page = PanelPage.Setup; return new PanelAction(); }
                if (Page == PanelPage.Reset && !state.Setup.Busy)
                { Page = state.Setup.Stage == "ready" ? PanelPage.Help : PanelPage.Setup; return new PanelAction(); }
                if (state.Setup.Busy && state.Setup.Stage != "resetting" && state.Reached)
                    return new PanelAction(PanelActionKind.CancelSetup);
                if (state.Setup.Stage == "button" && state.Reached)
                    return new PanelAction(PanelActionKind.Setup, "discover");
                return new PanelAction(PanelActionKind.Close);
            }
            if (!state.Reached || state.Setup.Busy) return new PanelAction();
            bool arrow = key != PanelKey.Accept;
            int direction = key == PanelKey.Up || key == PanelKey.Left ? -1 : 1;
            if (Page == PanelPage.Reset)
            {
                if (arrow) ResetFocus = Clamp(ResetFocus + direction, 1);
                else if (ResetFocus == 0) Page = state.Setup.Stage == "ready" ? PanelPage.Help : PanelPage.Setup;
                else return new PanelAction(PanelActionKind.Setup, "reset");
            }
            else if (Page == PanelPage.ManualIp)
            {
                if (key == PanelKey.Left || key == PanelKey.Right)
                { IpFocus = Clamp(IpFocus + direction, 4); _ipEditing = false; }
                else if (key == PanelKey.Up || key == PanelKey.Down)
                {
                    if (IpFocus < 4) IpOctets[IpFocus] = Clamp(IpOctets[IpFocus] + (key == PanelKey.Up ? 1 : -1), 255);
                    else if (key == PanelKey.Up) IpFocus = 3;
                    _ipEditing = false;
                }
                else if (IpFocus < 4) { IpFocus++; _ipEditing = false; }
                else return new PanelAction(PanelActionKind.Setup, "manual", string.Join(".", IpOctets));
            }
            else
            {
                string[] items = SetupItems(state);
                int index = Array.IndexOf(items, SetupFocus);
                if (arrow && items.Length > 0)
                {
                    index = Clamp((index < 0 ? items.Length - 1 : index) + direction, items.Length - 1);
                    SetupFocus = items[index]; _setupMoved = true;
                }
                else if (index >= 0)
                {
                    if (SetupFocus == "manual") { Page = PanelPage.ManualIp; IpFocus = 0; _ipEditing = false; }
                    else if (SetupFocus == "reset" && state.Setup.Stage != "reset_failed") { Page = PanelPage.Reset; ResetFocus = 0; }
                    else if (SetupFocus.StartsWith("b:", StringComparison.Ordinal))
                        return new PanelAction(PanelActionKind.Setup, "choose", SetupFocus.Substring(2));
                    else if (SetupFocus.StartsWith("a:", StringComparison.Ordinal))
                        return new PanelAction(PanelActionKind.Setup, "area", SetupFocus.Substring(2));
                    else return new PanelAction(PanelActionKind.Setup, SetupFocus);
                }
            }
            return new PanelAction();
        }

        public void EnterIpDigit(int digit, PanelViewState state)
        {
            if (Page != PanelPage.ManualIp || state.Setup.Busy || IpFocus >= 4 || digit < 0 || digit > 9) return;
            int next = _ipEditing ? IpOctets[IpFocus] * 10 + digit : digit;
            IpOctets[IpFocus] = next <= 255 ? next : digit;
            _ipEditing = true;
        }
    }
}

using System;
using TizenHueSync.Core;

namespace TizenHueSync.Panel
{
    // Shared with laptop tests and the layout preview; no native UI dependency.
    internal enum PanelPage { Home, Areas, Colours, Help, Details, Setup, ManualIp, Reset, Response, Brightness, Api }
    internal enum PanelKey { Up, Down, Left, Right, Accept, Back }
    internal enum PanelActionKind { None, StartAndClose, Power, Area, Colour, RefreshAreas, Retry, Close, Setup, CancelSetup, Response, Brightness, Preview, ApiPairing, ApiForget }

    internal sealed class PanelAction
    {
        public PanelActionKind Kind { get; }
        public string Value { get; }
        public string Parameter { get; }
        public PanelAction(PanelActionKind kind = PanelActionKind.None, string value = null, string parameter = null)
        { Kind = kind; Value = value; Parameter = parameter; }
    }

    internal sealed class PanelViewState
    {
        public bool Reached, Enabled, AreasLoading = false, PowerPending = false, Starting = false;
        public string ServiceState = "waiting", Error = "", ConnectionError = "", Warning = "";
        public string AreasError = "", Startup = "", Shutdown = "", Stats = "";
        // Empty except from a capture-measurement diagnostic service.
        public string Capture = "";
        // "", or a TizenHueSync.Core.CaptureHealth status from the service.
        public string CaptureProblem = "";
        public bool CaptureUnavailable { get { return CaptureProblem == TizenHueSync.Core.CaptureHealth.Unavailable; } }
        public string[] LightColours = new string[0];
        // "", or a newer release's version that Apps2Samsung can install.
        public string UpdateVersion = "";
        public bool Sending = false;
        // Home automation: the code is "" unless the service holds one open for this page.
        public string ApiCode = "", ApiAddress = "", ApiRegistered = "";
        public int ApiPort = 8765, ApiClients = 0;
        public int DetailTabs { get { return Capture.Length > 0 ? 4 : 3; } }
        public PanelAreaChoice Areas = new PanelAreaChoice();
        public PanelColourChoice Colours = new PanelColourChoice();
        public PanelResponseChoice Response = new PanelResponseChoice();
        public PanelBrightnessChoice Brightness = new PanelBrightnessChoice();
        public PanelSetup Setup = new PanelSetup();
        public bool CanConfigure { get { return Reached && ServiceState != "error" && Setup.Ready; } }
        public bool CanStart { get { return CanConfigure && !Starting && !PowerPending && !CaptureUnavailable && !string.IsNullOrEmpty(Areas.Selected); } }
        public bool ShowStop { get { return Enabled || PowerPending || ServiceState == "restoring"; } }
    }

    internal sealed partial class PanelNavigation
    {
        public PanelPage Page { get; private set; }
        public int HomeFocus { get; private set; }
        // Identities, not positions: HomeItems gives the order. Brightness was
        // added after the others and sits between Color and Help.
        public const int Start = 0, Room = 1, Colour = 2, Help = 3, Stop = 4, Retry = 5, Brightness = 6, Phone = 7;
        public int ColourFocus { get; private set; }
        public int BrightnessFocus { get; private set; }
        /// <summary>Dimmest first, left to right: RIGHT is brighter.</summary>
        internal static readonly string[] BrightnessChoices = BrightnessLevels.All;
        /// <summary>
        /// The level the lights should show while the brightness picker is open:
        /// the highlighted preset. Null for a custom setting or any other page. Never saved.
        /// </summary>
        public string BrightnessPreview { get { return Page == PanelPage.Brightness && BrightnessFocus >= 0 ? BrightnessChoices[BrightnessFocus] : null; } }
        public int DetailFocus { get; private set; }
        public int HelpFocus { get; private set; }
        public int ResponseFocus { get; private set; }
        // Home automation: confirming Forget devices; focus 0 keeps them, 1 forgets.
        public bool ApiForgetConfirm { get; private set; }
        public int ApiForgetFocus { get; private set; }
        public int ApiFocus { get; private set; }
        public string ApiRegisteredName { get; private set; } = "";
        private PanelPage _apiCaller;
        private string _apiEntryRegistration = "";

        internal void ObserveApiState(PanelViewState state)
        {
            if (Page != PanelPage.Api) return;
            if (state.Reached && state.ApiRegistered.Length == 0)
            {
                _apiEntryRegistration = "";
                if (ApiRegisteredName.Length > 0 || state.ApiClients == 0)
                {
                    ApiRegisteredName = "";
                    ApiFocus = ApiForgetFocus = 0;
                    ApiForgetConfirm = false;
                }
            }
            if (state.ApiRegistered.Length > 0 && state.ApiRegistered != _apiEntryRegistration
                && state.ApiRegistered != ApiRegisteredName)
            {
                ApiRegisteredName = state.ApiRegistered;
                ApiFocus = 0;
                ApiForgetConfirm = false;
            }
        }
        private PanelAction OpenApi(PanelViewState state)
        {
            _apiCaller = Page;
            _apiEntryRegistration = state.ApiRegistered;
            ApiRegisteredName = "";
            ApiFocus = ApiForgetFocus = 0;
            ApiForgetConfirm = false;
            Page = PanelPage.Api;
            return new PanelAction(PanelActionKind.ApiPairing, "open");
        }
        internal bool ApiFromHome { get { return _apiCaller == PanelPage.Home; } }

        internal static readonly string[] Responses = { ResponseModes.Current, ResponseModes.Direct, ResponseModes.OutputClocked, ResponseModes.Fast };
        // Keep an ID, not an index: polling may reorder or replace the area list.
        // null is the explicit Refresh row and never means "select the first area".
        public string AreaFocus { get; private set; }

        public PanelAction Handle(PanelKey key, PanelViewState state)
        {
            UpdateSetup(state);
            ObserveApiState(state);
            if (Page == PanelPage.Setup || Page == PanelPage.ManualIp || Page == PanelPage.Reset)
                return HandleSetup(key, state);
            if (Page == PanelPage.Api) return HandleApi(key, state);
            if (key == PanelKey.Back)
            {
                if (Page == PanelPage.Home) return new PanelAction(PanelActionKind.Close);
                // Leaving the brightness picker ends its preview at once.
                bool previewing = Page == PanelPage.Brightness;
                Page = Page == PanelPage.Details || Page == PanelPage.Response ? PanelPage.Help : PanelPage.Home;
                if (previewing) return new PanelAction(PanelActionKind.Preview);
                return new PanelAction(PanelActionKind.None);
            }
            int direction = key == PanelKey.Up || key == PanelKey.Left ? -1 : 1;
            bool vertical = key == PanelKey.Up || key == PanelKey.Down;
            bool horizontal = key == PanelKey.Left || key == PanelKey.Right;
            if (Page == PanelPage.Home)
            {
                var items = HomeItems(state);
                HomeFocus = FocusedHomeItem(state);
                if (vertical || horizontal)
                {
                    int index = Array.IndexOf(items, HomeFocus);
                    HomeFocus = items[Clamp(index + direction, items.Length - 1)];
                }
                else if (HomeFocus == Start && key == PanelKey.Accept && state.CanStart)
                    return new PanelAction(PanelActionKind.StartAndClose, "true");
                else if (HomeFocus == Stop && key == PanelKey.Accept && state.ShowStop)
                    return new PanelAction(PanelActionKind.Power, "false");
                else if (HomeFocus == Retry && key == PanelKey.Accept && !state.Reached)
                    return new PanelAction(PanelActionKind.Retry);
                else if (HomeFocus == Room && key == PanelKey.Accept)
                {
                    Page = PanelPage.Areas;
                    AreaFocus = FindArea(state, state.Areas.Selected) >= 0 ? state.Areas.Selected
                        : state.Areas.HasAreas ? state.Areas.Areas[0].Id : null;
                    if (!state.Areas.HasAreas && !state.AreasLoading)
                        return new PanelAction(PanelActionKind.RefreshAreas);
                }
                else if (HomeFocus == Colour && key == PanelKey.Accept)
                {
                    Page = PanelPage.Colours;
                    ColourFocus = state.Colours.Selected == ColourModes.Dominant ? 1 : 0;
                }
                else if (HomeFocus == Brightness && key == PanelKey.Accept)
                {
                    Page = PanelPage.Brightness;
                    BrightnessFocus = Array.IndexOf(BrightnessChoices, state.Brightness.Selected);
                }
                else if (HomeFocus == Phone && key == PanelKey.Accept) return OpenApi(state);
                else if (HomeFocus == Help && key == PanelKey.Accept) { Page = PanelPage.Help; HelpFocus = 0; }
            }
            else if (Page == PanelPage.Areas)
            {
                int index = FindArea(state, AreaFocus);
                if (vertical || horizontal)
                {
                    if (index < 0) index = state.Areas.Areas.Count;
                    index = Clamp(index + direction, state.Areas.Areas.Count);
                    AreaFocus = index < state.Areas.Areas.Count ? state.Areas.Areas[index].Id : null;
                }
                else if (key == PanelKey.Accept)
                {
                    if (index < 0)
                    {
                        AreaFocus = null;
                        return new PanelAction(PanelActionKind.RefreshAreas);
                    }
                    if (index >= 0 && state.CanConfigure)
                    {
                        Page = PanelPage.Home;
                        return new PanelAction(PanelActionKind.Area, AreaFocus);
                    }
                }
            }
            else if (Page == PanelPage.Colours)
            {
                if (vertical || horizontal) ColourFocus = Clamp(ColourFocus + direction, 1);
                else if (key == PanelKey.Accept && state.CanConfigure)
                {
                    Page = PanelPage.Home;
                    return new PanelAction(PanelActionKind.Colour, ColourFocus == 0 ? ColourModes.Average : ColourModes.Dominant);
                }
            }
            else if (Page == PanelPage.Brightness)
            {
                // RIGHT and UP are brighter, LEFT and DOWN dimmer, like a volume control.
                if (vertical || horizontal)
                {
                    int before = BrightnessFocus;
                    int step = key == PanelKey.Right || key == PanelKey.Up ? 1 : -1;
                    if (BrightnessFocus < 0)
                    {
                        int intensity = BrightnessLevels.Intensity(state.Brightness.Selected);
                        if (step > 0)
                        {
                            for (int i = 0; i < BrightnessChoices.Length; i++)
                                if (BrightnessLevels.Intensity(BrightnessChoices[i]) > intensity) { BrightnessFocus = i; break; }
                        }
                        else
                        {
                            for (int i = BrightnessChoices.Length - 1; i >= 0; i--)
                                if (BrightnessLevels.Intensity(BrightnessChoices[i]) < intensity) { BrightnessFocus = i; break; }
                        }
                    }
                    else BrightnessFocus = Clamp(BrightnessFocus + step, BrightnessChoices.Length - 1);
                    // The lights show the highlighted level at once; nothing is saved.
                    if (BrightnessFocus != before) return new PanelAction(PanelActionKind.Preview);
                }
                else if (key == PanelKey.Accept && state.CanConfigure)
                {
                    Page = PanelPage.Home;
                    if (BrightnessFocus < 0) return new PanelAction(PanelActionKind.Preview);
                    return new PanelAction(PanelActionKind.Brightness, BrightnessChoices[BrightnessFocus]);
                }
            }
            else if (Page == PanelPage.Help)
            {
                if (vertical || horizontal) HelpFocus = Clamp(HelpFocus + direction, 3);
                else if (key == PanelKey.Accept && HelpFocus == 3)
                {
                    return OpenApi(state);
                }
                else if (key == PanelKey.Accept && HelpFocus == 2)
                {
                    Page = PanelPage.Response;
                    ResponseFocus = Math.Max(0, Array.IndexOf(Responses, state.Response.Selected));
                }
                else if (key == PanelKey.Accept && HelpFocus == 1)
                { Page = PanelPage.Reset; ResetFocus = 0; }
                else if (key == PanelKey.Accept)
                {
                    Page = PanelPage.Details;
                    DetailFocus = state.Error.Length + state.ConnectionError.Length + state.Warning.Length + state.AreasError.Length + state.CaptureProblem.Length > 0 ? 2 : 0;
                }
            }
            else if (Page == PanelPage.Response)
            {
                if (vertical || horizontal) ResponseFocus = Clamp(ResponseFocus + direction, Responses.Length - 1);
                else if (key == PanelKey.Accept && state.CanConfigure)
                {
                    Page = PanelPage.Home;
                    return new PanelAction(PanelActionKind.Response, Responses[ResponseFocus]);
                }
            }
            else if (Page == PanelPage.Details && horizontal)
                DetailFocus = Clamp(DetailFocus + direction, state.DetailTabs - 1);
            return new PanelAction();
        }

        private PanelAction HandleApi(PanelKey key, PanelViewState state)
        {
            if (!ApiForgetConfirm)
            {
                if (key == PanelKey.Up || key == PanelKey.Left) ApiFocus = 0;
                else if (key == PanelKey.Down || key == PanelKey.Right)
                    ApiFocus = state.Reached && state.ApiClients > 0 ? 1 : 0;
                else if (key == PanelKey.Back || key == PanelKey.Accept && ApiFocus == 0)
                {
                    if (ApiRegisteredName.Length > 0) return new PanelAction(PanelActionKind.Close);
                    Page = _apiCaller;
                    return new PanelAction(PanelActionKind.ApiPairing, "close");
                }
                else if (key == PanelKey.Accept && state.Reached && state.ApiClients > 0)
                { ApiForgetConfirm = true; ApiForgetFocus = 0; }
                return new PanelAction();
            }
            if (key == PanelKey.Left || key == PanelKey.Right || key == PanelKey.Up || key == PanelKey.Down)
                ApiForgetFocus = Clamp(ApiForgetFocus + (key == PanelKey.Left || key == PanelKey.Up ? -1 : 1), 1);
            else if (key == PanelKey.Back || key == PanelKey.Accept)
            {
                bool forget = key == PanelKey.Accept && ApiForgetFocus == 1;
                ApiForgetConfirm = false;
                if (forget) return new PanelAction(PanelActionKind.ApiForget);
            }
            return new PanelAction();
        }

        // Stable identities keep a delayed stop/status reply from moving focus
        // onto a different action when the separate Stop control disappears.
        internal bool ShowsStop(PanelViewState state) { return state.ShowStop || HomeFocus == Stop; }
        internal bool ShowsRetry(PanelViewState state) { return !state.Reached || HomeFocus == Retry; }
        internal int[] HomeItems(PanelViewState state)
        {
            var items = new System.Collections.Generic.List<int> { Start };
            if (ShowsStop(state)) items.Add(Stop);
            if (ShowsRetry(state)) items.Add(Retry);
            items.Add(Room); items.Add(Colour); items.Add(Brightness); items.Add(Phone); items.Add(Help);
            return items.ToArray();
        }
        internal int FocusedHomeItem(PanelViewState state)
        { return Array.IndexOf(HomeItems(state), HomeFocus) >= 0 ? HomeFocus : Start; }

        internal static int FindArea(PanelViewState state, string id)
        {
            if (id != null)
                for (int i = 0; i < state.Areas.Areas.Count; i++)
                    if (state.Areas.Areas[i].Id == id) return i;
            return -1;
        }
        private static int Clamp(int value, int maximum) { return Math.Max(0, Math.Min(maximum, value)); }
    }
}

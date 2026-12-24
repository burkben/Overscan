using System;
using TizenHueSync.Core;

namespace TizenHueSync.Panel
{
    // Shared with laptop tests and the layout preview; no native UI dependency.
    internal enum PanelPage { Home, Areas, Colours, Help, Details, Setup, ManualIp, Reset, Response, Brightness, Api, Settings, Art, AfterSync, Calibration }
    internal enum PanelKey { Up, Down, Left, Right, Accept, Back }
    internal enum PanelActionKind { None, StartAndClose, Power, Area, Colour, RefreshAreas, Retry, Close, Setup, CancelSetup, Response, Brightness, Preview, Wake, AlternativeCapture, ApiPairing, ApiForget, Art, AfterSync, CalibrationSave }

    internal sealed class PanelAction
    {
        public PanelActionKind Kind { get; }
        public string Value { get; }
        public string Parameter { get; }
        public PanelAction(PanelActionKind kind = PanelActionKind.None, string value = null, string parameter = null)
        { Kind = kind; Value = value; Parameter = parameter; }
    }

    internal static class PanelConnection
    {
        public const int MaxAttempts = 3;
        public const string Timeout = "No reply from the TV service.\nFully restart the TV and reopen Overscan.";
        public const string LaunchFailed = "The TV couldn't start the service.\nFully restart the TV and reopen Overscan.";
        public const string InvalidReply = "Couldn't read the TV service reply.\nRetry or open Help for details.";
        public const string Mismatch = "Menu and service versions differ.\nFully restart the TV to load v" + PanelProtocol.Version + ".";

        public static string VersionError(string value)
        {
            if (value == PanelProtocol.Version) return "";
            return Version.TryParse(value, out var version) && version.Build >= 0 && version.ToString() == value
                ? Mismatch : InvalidReply;
        }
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
        public bool AlternativeCapture = false, CaptureChoiceAvailable = false;
        public bool Sending = false;
        // External access: the code is "" unless the service holds one open for this page.
        public string ApiCode = "", ApiAddress = "", ApiRegistered = "";
        public int ApiPort = 8765, ApiClients = 0;
        public string[] ApiNames = new string[0];
        public string PowerReport = "";
        public int DetailTabs { get { return 3 + (PowerReport.Length > 0 ? 1 : 0) + (Capture.Length > 0 ? 1 : 0); } }
        public PanelAreaChoice Areas = new PanelAreaChoice();
        public PanelColourChoice Colours = new PanelColourChoice();
        public PanelResponseChoice Response = new PanelResponseChoice();
        public PanelBrightnessChoice Brightness = new PanelBrightnessChoice();
        public PanelWakeChoice Wake = new PanelWakeChoice();
        public PanelArtChoice Art = new PanelArtChoice();
        public PanelAfterSyncChoice AfterSync = new PanelAfterSyncChoice();
        public string ArtStatus = "unknown";
        public bool ArtPaused = false, ArtSeen = false;
        public PanelCalibration Calibration = new PanelCalibration();
        public PanelSetup Setup = new PanelSetup();
        public bool CanConfigure { get { return Reached && ServiceState != "error" && Setup.Ready; } }
        public bool CanStart { get { return CanConfigure && !ArtPaused && !Starting && !PowerPending && !CaptureUnavailable && !string.IsNullOrEmpty(Areas.Selected); } }
        public bool ShowStop { get { return Enabled || PowerPending || ServiceState == "restoring"; } }
    }

    internal sealed partial class PanelNavigation
    {
        public PanelPage Page { get; private set; }
        public int HomeFocus { get; private set; }
        // Identities, not positions: HomeItems gives the order. Brightness was
        // added after the others and sits between Color and Settings; Settings
        // sits before Help, as their buttons do in the footer.
        public const int Start = 0, Room = 1, Colour = 2, Help = 3, Stop = 4, Retry = 5, Brightness = 6, Settings = 7;
        public int ColourFocus { get; private set; }
        public int BrightnessFocus { get; private set; }
        /// <summary>Dimmest first, left to right: RIGHT is brighter.</summary>
        internal static readonly string[] BrightnessChoices = BrightnessLevels.All;
        /// <summary>
        /// The level the lights should show while the brightness picker is open:
        /// the highlighted one. Null on every other page. Never saved.
        /// </summary>
        public string BrightnessPreview { get { return Page == PanelPage.Brightness ? BrightnessChoices[BrightnessFocus] : null; } }
        public int DetailFocus { get; private set; }
        public int HelpFocus { get; private set; }
        // Help: Technical details, Change bridge.
        public const int HelpDetails = 0, HelpChangeBridge = 1, HelpCalibration = 2;
        public int SettingsFocus { get; private set; }
        // Settings, top to bottom. Alternative capture is shown only where the
        // service offers it, so it stays last.
        public const int SettingsResponse = 0, SettingsApi = 1, SettingsWake = 2, SettingsArt = 3, SettingsAfterSync = 4, SettingsCapture = 5;
        public int AfterSyncFocus { get; private set; }
        internal static readonly string[] AfterSyncChoices = { RestoreMode.Automatic, RestoreMode.Hue, RestoreMode.Overscan };
        public int ArtFocus { get; private set; }
        internal static readonly string[] ArtChoices = { ArtMode.KeepSyncing, ArtMode.Tv, ArtMode.External };
        public int ResponseFocus { get; private set; }
        // External access: confirming Forget devices; focus 0 keeps them, 1 forgets.
        public bool ApiForgetConfirm { get; private set; }
        public int ApiForgetFocus { get; private set; }
        public string ApiForgetTarget { get; private set; }
        internal static readonly string[] Responses = { ResponseModes.Current, ResponseModes.Direct, ResponseModes.OutputClocked, ResponseModes.Fast };
        // Keep an ID, not an index: polling may reorder or replace the area list.
        // null is the explicit Refresh row and never means "select the first area".
        public string AreaFocus { get; private set; }

        public PanelAction Handle(PanelKey key, PanelViewState state)
        {
            UpdateSetup(state);
            if (Page == PanelPage.Setup || Page == PanelPage.ManualIp || Page == PanelPage.Reset)
                return HandleSetup(key, state);
            if (Page == PanelPage.Calibration) return HandleCalibration(key, state);
            if (Page == PanelPage.Api) { var api = HandleApi(key, state); if (api != null) return api; }
            if (key == PanelKey.Back)
            {
                if (Page == PanelPage.Home) return new PanelAction(PanelActionKind.Close);
                bool api = Page == PanelPage.Api;
                // Leaving the brightness picker ends its preview at once.
                bool previewing = Page == PanelPage.Brightness;
                Page = Page == PanelPage.Response || Page == PanelPage.Art || Page == PanelPage.AfterSync || api ? PanelPage.Settings
                    : Page == PanelPage.Details ? PanelPage.Help : PanelPage.Home;
                if (api) return new PanelAction(PanelActionKind.ApiPairing, "close");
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
                else if (HomeFocus == Start && key == PanelKey.Accept && state.ArtPaused && state.CanConfigure)
                {
                    HomeFocus = Settings;
                    SettingsFocus = SettingsArt;
                    OpenArt(state);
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
                    BrightnessFocus = Math.Max(0, Array.IndexOf(BrightnessChoices, state.Brightness.Selected));
                }
                else if (HomeFocus == Help && key == PanelKey.Accept) { Page = PanelPage.Help; HelpFocus = HelpDetails; }
                else if (HomeFocus == Settings && key == PanelKey.Accept) { Page = PanelPage.Settings; SettingsFocus = SettingsResponse; }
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
                    BrightnessFocus = Clamp(BrightnessFocus + (key == PanelKey.Right || key == PanelKey.Up ? 1 : -1), BrightnessChoices.Length - 1);
                    // The lights show the highlighted level at once; nothing is saved.
                    if (BrightnessFocus != before) return new PanelAction(PanelActionKind.Preview);
                }
                else if (key == PanelKey.Accept && state.CanConfigure)
                {
                    Page = PanelPage.Home;
                    return new PanelAction(PanelActionKind.Brightness, BrightnessChoices[BrightnessFocus]);
                }
            }
            else if (Page == PanelPage.Help)
            {
                if (vertical || horizontal) HelpFocus = Clamp(HelpFocus + direction, HelpCalibration);
                else if (key == PanelKey.Accept && HelpFocus == HelpCalibration)
                {
                    if (!state.CanConfigure || !state.Calibration.Available) return new PanelAction();
                    state.Calibration.Begin();
                    Page = PanelPage.Calibration; CalibrationFocus = 0; CalibrationSection = -1;
                    return new PanelAction(PanelActionKind.Preview);
                }
                else if (key == PanelKey.Accept && HelpFocus == HelpChangeBridge)
                { Page = PanelPage.Reset; ResetFocus = 0; }
                else if (key == PanelKey.Accept)
                {
                    Page = PanelPage.Details;
                    DetailFocus = state.Error.Length + state.ConnectionError.Length + state.Warning.Length + state.AreasError.Length + state.CaptureProblem.Length > 0 ? 2 : 0;
                }
            }
            else if (Page == PanelPage.Settings)
            {
                int last = state.CaptureChoiceAvailable ? SettingsCapture : SettingsAfterSync;
                if (SettingsFocus > last) SettingsFocus = last;
                if (vertical || horizontal) SettingsFocus = Clamp(SettingsFocus + direction, last);
                else if (key == PanelKey.Accept && SettingsFocus == SettingsResponse)
                {
                    Page = PanelPage.Response;
                    ResponseFocus = Math.Max(0, Array.IndexOf(Responses, state.Response.Selected));
                }
                else if (key == PanelKey.Accept && SettingsFocus == SettingsApi)
                {
                    Page = PanelPage.Api;
                    ApiForgetConfirm = false;
                    ApiForgetTarget = null;
                    return new PanelAction(PanelActionKind.ApiPairing, "open");
                }
                // Switches, not pages: OK flips one and stays here.
                else if (key == PanelKey.Accept && SettingsFocus == SettingsWake)
                {
                    if (state.CanConfigure) return new PanelAction(PanelActionKind.Wake, state.Wake.Selected ? "false" : "true");
                }
                else if (key == PanelKey.Accept && SettingsFocus == SettingsArt && state.CanConfigure)
                    OpenArt(state);
                else if (key == PanelKey.Accept && SettingsFocus == SettingsAfterSync && state.CanConfigure)
                {
                    AfterSyncFocus = Math.Max(0, Array.IndexOf(AfterSyncChoices, state.AfterSync.Selected));
                    Page = PanelPage.AfterSync;
                }
                else if (key == PanelKey.Accept && SettingsFocus == SettingsCapture)
                {
                    if (state.CanConfigure)
                        return new PanelAction(PanelActionKind.AlternativeCapture, state.AlternativeCapture ? "false" : "true");
                }
            }
            else if (Page == PanelPage.AfterSync)
            {
                if (vertical || horizontal) AfterSyncFocus = Clamp(AfterSyncFocus + direction, AfterSyncChoices.Length - 1);
                else if (key == PanelKey.Accept && state.CanConfigure)
                {
                    Page = PanelPage.Settings;
                    return new PanelAction(PanelActionKind.AfterSync, AfterSyncChoices[AfterSyncFocus]);
                }
            }
            else if (Page == PanelPage.Art)
            {
                if (vertical || horizontal) ArtFocus = Clamp(ArtFocus + direction, ArtChoices.Length - 1);
                else if (key == PanelKey.Accept && state.CanConfigure)
                {
                    string choice = ArtChoices[ArtFocus];
                    if (choice == ArtMode.External && state.ApiClients == 0) return new PanelAction();
                    Page = PanelPage.Settings;
                    return new PanelAction(PanelActionKind.Art, choice);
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

        private void OpenArt(PanelViewState state)
        {
            Page = PanelPage.Art;
            ArtFocus = Math.Max(0, Array.IndexOf(ArtChoices, state.Art.Selected));
        }

        /// <summary>
        /// The External access page's own keys; null leaves BACK to the common
        /// handling, which closes the page and its code. While confirming, BACK
        /// only cancels, so the code stays open.
        /// </summary>
        private PanelAction HandleApi(PanelKey key, PanelViewState state)
        {
            // Select by name, never by a position that can change on the
            // next poll. A missing name must never turn into "Forget all".
            int selected = ApiForgetTarget == null ? 0 : Array.IndexOf(state.ApiNames, ApiForgetTarget) + 1;
            bool available = state.Reached && state.ApiClients > 0 && (ApiForgetTarget == null || selected > 0);
            if (!ApiForgetConfirm)
            {
                if (key == PanelKey.Left || key == PanelKey.Right)
                {
                    int count = state.ApiNames.Length + 1;
                    selected = (selected + (key == PanelKey.Left ? count - 1 : 1)) % count;
                    ApiForgetTarget = selected == 0 ? null : state.ApiNames[selected - 1];
                }
                if (key == PanelKey.Accept && available) { ApiForgetConfirm = true; ApiForgetFocus = 0; }
                return key == PanelKey.Back ? null : new PanelAction();
            }
            if (key == PanelKey.Left || key == PanelKey.Right) ApiForgetFocus = Clamp(ApiForgetFocus + (key == PanelKey.Left ? -1 : 1), 1);
            else if (key == PanelKey.Back || key == PanelKey.Accept)
            {
                bool forget = key == PanelKey.Accept && ApiForgetFocus == 1 && available;
                ApiForgetConfirm = false;
                if (forget)
                {
                    string target = ApiForgetTarget;
                    ApiForgetTarget = null;
                    return new PanelAction(PanelActionKind.ApiForget, target);
                }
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
            items.Add(Room); items.Add(Colour); items.Add(Brightness); items.Add(Settings); items.Add(Help);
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

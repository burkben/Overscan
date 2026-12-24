using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using TizenHueSync.Panel;

// Export production layout with synthetic data. This does not emulate Tizen's
// native renderer, AppControl, DPI, font fallback, or the device's behaviour.
if (args.Length != 1) throw new ArgumentException("Pass an output directory for the layout previews.");
Directory.CreateDirectory(args[0]);
var state = new PanelViewState { Reached = true, Enabled = true, ServiceState = "streaming" };
const string area1 = "00000000-0000-0000-0000-000000000001";
state.Areas.ReadStatus(area1, "Living room", "[{\"id\":\"" + area1 + "\",\"name\":\"Living room\"},"
    + "{\"id\":\"00000000-0000-0000-0000-000000000002\",\"name\":\"Downstairs TV\"}]");
var nav = new PanelNavigation();
state.Enabled = false; state.ServiceState = "off";
Save("home-off");
nav.Handle(PanelKey.Down, state); Save("home-room-focus");
nav.Handle(PanelKey.Down, state); Save("home-colour-focus");
nav.Handle(PanelKey.Down, state); Save("home-brightness-focus");
nav.Handle(PanelKey.Down, state); Save("home-settings-focus");
nav.Handle(PanelKey.Down, state); Save("home-help-focus");
nav = new PanelNavigation();
state.Enabled = true; state.ServiceState = "streaming";
Save("home-paused");
state.ServiceState = "standby"; state.ArtPaused = true;
state.ArtStatus = "unknown"; Save("home-art-wait");
state.ArtStatus = "on"; Save("home-art-paused");
state.ServiceState = "streaming"; state.ArtPaused = false; state.ArtStatus = "unknown";
state.CaptureProblem = TizenHueSync.Core.CaptureHealth.Blank; Save("home-no-picture");
state.CaptureProblem = TizenHueSync.Core.CaptureHealth.Unavailable; Save("home-capture-unavailable");
Open(PanelNavigation.Help); nav.Handle(PanelKey.Accept, state); Save("details-capture-unavailable");
state.CaptureProblem = ""; nav = new PanelNavigation();
nav.Handle(PanelKey.Down, state); Save("home-stop-focus");
Open(PanelNavigation.Room);
Save("areas");
Open(PanelNavigation.Colour);
Save("colours");
nav.Handle(PanelKey.Down, state);
Save("colours-dominant-focus");
// Brightness: every level's card, the saved-level chip and a pending choice.
Open(PanelNavigation.Brightness);
Save("brightness");
nav.Handle(PanelKey.Left, state); Save("brightness-dim-focus");
for (int i = 0; i < 2; i++) nav.Handle(PanelKey.Right, state);
Save("brightness-bright-focus");
nav.Handle(PanelKey.Right, state); Save("brightness-brighter-focus");
nav.Handle(PanelKey.Right, state); Save("brightness-brightest-focus");
state.Brightness.Select(TizenHueSync.Core.BrightnessLevels.Brightest);
Save("brightness-saving");
nav.Handle(PanelKey.Back, state); Save("home-brightness-saving");
state.Brightness.ReadStatus(TizenHueSync.Core.BrightnessLevels.Brightest); Save("home-brightness-brightest");
state.Brightness.Select(TizenHueSync.Core.BrightnessLevels.Dim);
state.Brightness.ReadStatus(TizenHueSync.Core.BrightnessLevels.Dim); Save("home-brightness-dim");
state.Brightness.Select(TizenHueSync.Core.BrightnessLevels.Standard);
state.Brightness.ReadStatus(TizenHueSync.Core.BrightnessLevels.Standard);
Open(PanelNavigation.Help);
Save("help");
Open(PanelNavigation.Settings);
Save("settings");
nav.Handle(PanelKey.Accept, state);
Save("response-clocked");
nav.Handle(PanelKey.Up, state);
Save("response-direct");
nav.Handle(PanelKey.Up, state);
Save("response-current");
nav.Handle(PanelKey.Back, state);
nav.Handle(PanelKey.Down, state);
Save("settings-external-access");
nav.Handle(PanelKey.Accept, state);
Save("api-getting-code");
state.ApiCode = "K7Q2MX"; state.ApiAddress = "192.0.2.40";
Save("api-code");
state.ApiRegistered = "Home Assistant"; state.ApiClients = 1;
state.ApiNames = new[] { "Home Assistant" };
Save("api-registered");
state.ApiClients = 2;
state.ApiNames = new[] { "Home Assistant", "HA settings" };
nav.Handle(PanelKey.Right, state); Save("api-one");
nav.Handle(PanelKey.Accept, state); Save("api-forget-one");
nav.Handle(PanelKey.Back, state); nav.Handle(PanelKey.Left, state);
nav.Handle(PanelKey.Accept, state); Save("api-forget-keep");
nav.Handle(PanelKey.Right, state); Save("api-forget-confirm");
nav.Handle(PanelKey.Back, state);
state.ApiCode = ""; state.ApiAddress = ""; state.ApiRegistered = "";
nav.Handle(PanelKey.Back, state); // leaves the page and closes the code
nav.Handle(PanelKey.Down, state);
Save("settings-wake-off");
state.Wake.Select(true); Save("settings-wake-saving");
state.Wake.ReadStatus("true"); Save("settings-wake-on");
state.Wake.Select(false); state.Wake.ReadStatus("false");
nav.Handle(PanelKey.Down, state);
nav.Handle(PanelKey.Accept, state); Save("art-mode");
nav.Handle(PanelKey.Down, state); Save("art-tv");
state.Art.ReadStatus("tv"); state.ArtStatus = "off"; state.ArtSeen = true; Save("art-observed");
state.Art.ReadStatus("sync"); state.ArtStatus = "unknown"; state.ArtSeen = false;
nav.Handle(PanelKey.Down, state); Save("art-external");
nav.Handle(PanelKey.Back, state);
nav.Handle(PanelKey.Down, state); Save("settings-after-sync");
nav.Handle(PanelKey.Accept, state); Save("after-sync-auto");
nav.Handle(PanelKey.Down, state); Save("after-sync-hue");
state.AfterSync.ReadStatus("hue"); Save("after-sync-selected");
nav.Handle(PanelKey.Down, state); Save("after-sync-overscan");
nav.Handle(PanelKey.Back, state);
state.AfterSync.ReadStatus("auto");
// Only where standard screen capture did not load.
state.CaptureChoiceAvailable = true;
nav.Handle(PanelKey.Down, state); Save("settings-capture-off");
state.AlternativeCapture = true; Save("settings-capture-on");
state.CaptureChoiceAvailable = false; state.AlternativeCapture = false; state.ApiClients = 0;
Open(PanelNavigation.Help);
nav.Handle(PanelKey.Accept, state);
state.Stats = "sent=225 rate=25.0 capture=14.1Hz";
Save("details-connection");
state.Startup = "Service load 1.2s; capture wait 0.1s\nLast start: bridge 0.7s, panel 3.0s, capture 0.0s, area read 0.1s, snapshot 0.2s, prepare 0.1s, area start 0.4s, DTLS 0.4s, first frame 0.0s"
    // A TV with both picture sources, in a room with no light along the bottom edge.
    + "\nScreen capture: bottom edge left out; no light sits along it"
    + "\nColor sampler (copy-protected picture): libvideoenhance.so cs_ve slots=2 block=16x16 full=3840x2160 delay=20ms; 11 points, 4 spots each, bottom edge not read"
    + "\nUpdate check: up to date (newest release v1.2.4)";
state.Shutdown = "Last stop: DTLS close 0.0s, area stop 1.1s, restore 0.2s";
nav.Handle(PanelKey.Right, state);
Save("details-timings");
state.PowerReport = "TV screen: on, turned off 2 times since the service started\nArt Mode: off (tv)\nResume on wake: on"
    + "\nArt Mode choice: Pause on TV (artwork detected this session)\nService uptime: 864s"
    + "\nLaunch: service started 11s after boot, first request from the menu"
    + "\nFirst menu request 85.2s after service start\nSaved sync at launch: on, now on (streaming)"
    + "\nLast restore: Hue app (Last on), 4/4 read, before 5000 K, after 5000 K\nLongest screen capture call: 164 ms"
    + "\nAPI: port 8765, 2 devices registered\nSampler guard reset: nothing to clear at service start";
nav.Handle(PanelKey.Right, state); nav.Handle(PanelKey.Right, state); Save("details-power");
nav = new PanelNavigation();
state.Starting = true;
Save("starting");
state.Starting = false;
state.ServiceState = "restoring";
state.Enabled = false;
state.PowerPending = true;
nav.Handle(PanelKey.Down, state);
Save("stopping");
state.PowerPending = false;
state.ServiceState = "off";
Save("stopped-focus");
state.ServiceState = "error";
state.Error = "Could not load on-device settings (FileLoadException).";
Save("setup-needed");
Open(PanelNavigation.Help);
Save("help-setup");
nav.Handle(PanelKey.Accept, state);
Save("details-messages");
nav = new PanelNavigation();
state.Reached = false;
state.ConnectionError = PanelConnection.Timeout;
Save("connection-timeout");
state.ConnectionError = PanelConnection.Mismatch;
Save("connection-error");
for (int i = 0; nav.HomeFocus != PanelNavigation.Retry && i < 10; i++) nav.Handle(PanelKey.Down, state);
Save("connection-retry-focus");
state.Reached = true;
Save("connection-recovered-focus");
state.Reached = false;
state.ConnectionError = PanelConnection.LaunchFailed;
nav = new PanelNavigation();
state.Enabled = true;
nav.Handle(PanelKey.Down, state);
Save("disconnected-stop");
state.Reached = true;
state.Error = "Entertainment area is in use.";
state.ServiceState = "retrying";
Save("bridge-busy");
state.Enabled = false;
state.Error = state.ConnectionError = "";
state.ServiceState = "off";
state.Warning = "The color choice could not be saved; a restart may reset it.";
Save("save-warning");
state.Warning = "";
state.Areas.ReadStatus(area1, new string('W', 64), JsonSerializer.Serialize(Enumerable.Range(1, 10).Select(i => new
{
    id = "00000000-0000-0000-0000-" + i.ToString("D12"),
    name = i == 1 ? new string('W', 64) : "Entertainment area " + i,
})));
Save("home-long-name");
Open(PanelNavigation.Room);
Save("areas-long-names");
for (int i = 0; i < 10; i++) nav.Handle(PanelKey.Down, state);
Save("areas-scrolled");
state.Areas.ReadStatus(area1, "Living room", "[]");
state.AreasError = "Example bridge connection failure.";
Save("areas-error");

// Optional 1.2.0 data, including worst-case channel count and diagnostics.
state = new PanelViewState { Reached = true, Enabled = true, ServiceState = "streaming", Sending = true };
state.Areas.ReadStatus(area1, "Living room", JsonSerializer.Serialize(new[] { new {
    id = area1, name = "Living room", lights = 5,
    layout = new[] { new[] { -.8, 1.0 }, new[] { .8, 1.0 }, new[] { 0.0, .8 }, new[] { -.8, -.8 }, new[] { .8, -.8 } }
} }));
state.LightColours = new[] { "FF4F9A", "FFB547", "8B6CFF", "33E0B8", "3FB8FF" };
nav = new PanelNavigation(); Save("home-live-colors");
Open(PanelNavigation.Room); Save("areas-light-map");
nav.Handle(PanelKey.Back, state); Open(PanelNavigation.Help); nav.Handle(PanelKey.Accept, state);
Save("details-colors-before-stats");
state.Stats = "sent=25.0Hz new_frames=450 publication_age_mean=12.4ms";
Save("details-live-colors");
state.LightColours = Enumerable.Range(0,20).Select(i => i % 2 == 0 ? "FF4F9A" : "33E0B8").ToArray(); Save("details-20-channels");
state.Capture = string.Join("\n", Enumerable.Range(0,12).Select(i => new string((char)('a'+i),92)));
for (int i=1;i<state.DetailTabs;i++) nav.Handle(PanelKey.Right,state); Save("details-capture-test");
Open(PanelNavigation.Settings); nav.Handle(PanelKey.Accept,state); nav.Handle(PanelKey.Right,state); Save("response-fast");
// 1.2.5: a newer release is ready to install.
state.UpdateVersion = "1.2.6";
nav = new PanelNavigation(); Save("home-update-available");
Open(PanelNavigation.Help); Save("help-update-available");
state.UpdateVersion = "";

// First-run and reset use the same shared navigation and geometry as the TV.
state = new PanelViewState { Reached = true, ServiceState = "setup" };
nav = new PanelNavigation();
Setup("welcome"); Save("setup-welcome");
nav.Handle(PanelKey.Down, state); Save("setup-manual-focus");
nav.Handle(PanelKey.Accept, state); Save("setup-ip");
for (int i = 0; i < 4; i++) nav.Handle(PanelKey.Accept, state);
Save("setup-ip-confirm");
Setup("welcome", true); Save("setup-ip-working");
Setup("welcome", message: "No Hue Bridge answered at that address. Check its IP in the Hue app.");
Save("setup-ip-error");
nav = new PanelNavigation(); Setup("bridges", true); Save("setup-searching");
Setup("bridges", message: "No bridges found. Check the network, search again, or enter its IP address."); Save("setup-no-bridges");
Setup("bridges", bridges: 2); Save("setup-bridges");
Setup("bridges", bridges: 12); Save("setup-bridges-many");
for (int i = 0; i < 13; i++) nav.Handle(PanelKey.Down, state);
Save("setup-bridges-scrolled");
Setup("button"); Save("setup-button");
nav.Handle(PanelKey.Down, state); Save("setup-button-other-focus");
Setup("button", true); Save("setup-button-waiting");
Setup("button", message: "Pairing wasn't completed."); Save("setup-button-timeout");
Setup("button", message: "Could not persist the bridge certificate pin."); Save("setup-button-save-error");
Setup("areas", true); Save("setup-rooms-loading");
Setup("areas", message: "Create an Entertainment area in the Hue phone app, then choose Refresh rooms."); Save("setup-no-rooms");
Setup("areas", rooms: 3); Save("setup-rooms");
Setup("areas", rooms: 9); Save("setup-rooms-many");
for (int i = 0; i < 10; i++) nav.Handle(PanelKey.Down, state);
Save("setup-rooms-scrolled");
nav.Handle(PanelKey.Accept, state); Save("setup-reset-partial");
nav.Handle(PanelKey.Back, state);
Setup("ready");
Open(PanelNavigation.Help); nav.Handle(PanelKey.Down, state); Save("help-change-bridge");
nav.Handle(PanelKey.Accept, state); Save("setup-reset-cancel");
nav.Handle(PanelKey.Right, state); Save("setup-reset-confirm");
Setup("resetting", true); Save("setup-resetting");
Setup("reset_failed", message: "Sync is still shutting down. Your pairing was kept. Wait a moment, then try again."); Save("setup-reset-failed");
Setup("welcome"); Save("setup-after-reset");
SaveScene("renderer-sandbox", PanelSandbox.Create());

// The permanent strip screen uses the same profile, remote input and scene as the TV.
state = new PanelViewState { Reached = true, Enabled = false, ServiceState = "streaming" };
state.Areas.ReadStatus(area1, "TV area", "[{\"id\":\"" + area1 + "\",\"name\":\"TV area\"}]");
var calibration = new TizenHueSync.Core.StripCalibration(area1, "00000000-0000-0000-0000-000000000010",
    Enumerable.Range(0, 7).ToArray(), new[] { .56, .42, .28, .14, 0, .86, .72 });
state.Calibration.ReadStatus(Newtonsoft.Json.JsonConvert.SerializeObject(calibration), true, area1);
Open(PanelNavigation.Help);
for (int i = 0; i < 3; i++) nav.Handle(PanelKey.Down, state);
Save("help-calibration-focus"); nav.Handle(PanelKey.Accept, state); Save("strip-calibration");
nav.Handle(PanelKey.Right, state); nav.Handle(PanelKey.Down, state);
nav.Handle(PanelKey.Right, state); Save("strip-calibration-section");
nav.Handle(PanelKey.Down, state); nav.Handle(PanelKey.Accept, state); Save("strip-calibration-reversed");
nav.Handle(PanelKey.Down, state); nav.Handle(PanelKey.Accept, state); Save("strip-calibration-saving");
state.Error = "The entertainment area is already in use."; Save("strip-calibration-error");

void Setup(string stage, bool busy = false, string message = "", int bridges = 0, int rooms = 0)
{
    var fields = new System.Collections.Generic.Dictionary<string, string>
    {
        ["setup_context"] = "00000000-0000-0000-0000-000000000099",
        ["setup_stage"] = stage, ["setup_busy"] = busy ? "true" : "false", ["setup_message"] = message,
        ["setup_bridge_ip"] = "192.0.2.25",
        ["setup_bridges"] = JsonSerializer.Serialize(Enumerable.Range(1, bridges).Select(i => new { Id = "001788fffe" + i.ToString("D6"), Ip = "192.0.2." + i, Name = i == 1 ? "Hue Bridge" : "Hue Bridge " + i })),
        ["setup_areas"] = JsonSerializer.Serialize(Enumerable.Range(1, rooms).Select(i => new { id = "00000000-0000-0000-0000-" + i.ToString("D12"), name = i == 1 ? "Living room" : "Entertainment area " + i })),
    };
    state.Setup.ReadStatus(key => fields.TryGetValue(key, out var value) ? value : "");
}

void Open(int item)
{
    nav = new PanelNavigation();
    for (int i = 0; nav.HomeFocus != item && i < 10; i++) nav.Handle(PanelKey.Down, state);
    nav.Handle(PanelKey.Accept, state);
}

void Save(string name)
{
    SaveScene(name, PanelScene.Create(nav, state));
}

void SaveScene(string name, PanelScene scene)
{
    File.WriteAllText(Path.Combine(args[0], name + ".json"), PanelPreviewJson.Serialize(scene));
    Console.WriteLine("Exported " + name);
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    /// <summary>
    /// The lights are released when the TV's screen turns off. Sync comes back
    /// when the screen does only if resume on wake is on; otherwise it waits
    /// for the menu. The saved on/off choice is never changed by the screen.
    /// </summary>
    public partial class StandbyTests
    {
        sealed class Bridge : IBridgeClient
        {
            public readonly List<string> Trace = new List<string>();
            public readonly List<IReadOnlyList<JObject>> Restored = new List<IReadOnlyList<JObject>>();
            public Func<int, IReadOnlyList<JObject>> Snapshot = _ => NativeOracle.Data["states"].Take(3).Cast<JObject>().ToArray();
            public bool FailFirstRestore;
            private void Step(string name, CancellationToken token) { token.ThrowIfCancellationRequested(); Trace.Add(name); }
            public int Count(string step) { return Trace.Count(s => s == step); }
            public void VerifyIdentity(CancellationToken token) { Step("verify", token); }
            public JArray Areas(CancellationToken token) { Step("areas", token); return new JArray(); }
            public JObject Area(string id, CancellationToken token)
            { Step("area", token); return (JObject)NativeOracle.Data["parsed"][0]["area"].DeepClone(); }
            public IReadOnlyList<string> LightIdsFor(JObject area, CancellationToken token)
            { Step("lights", token); return new[] { "off", "white", "colour" }; }
            public IReadOnlyDictionary<string, string> RendererLights(CancellationToken token)
            {
                Step("renderers", token);
                return new Dictionary<string, string>
                {
                    ["light-0000-0000-0000-0000-000000000000"] = "off",
                    ["light-0001-0000-0000-0000-000000000001"] = "colour"
                };
            }
            public IReadOnlyList<JObject> LightStates(IReadOnlyList<string> ids, CancellationToken token)
            { Step("snapshot", token); return Snapshot(Count("snapshot")); }
            public void SetTransitionTimeZero(IReadOnlyList<string> ids, CancellationToken token) { Step("transition", token); }
            public void SetStreaming(string id, bool start, CancellationToken token) { Step(start ? "start" : "stop", token); }
            public HueStopAction ActionOnStop = HueStopAction.None;
            public HueStopAction StopActionFor(string id, CancellationToken token) => ActionOnStop;
            public LightRestoreResult RestoreLightStates(IReadOnlyList<JObject> states, CancellationToken token)
            {
                Step("restore", token);
                Restored.Add(states);
                if (FailFirstRestore && Restored.Count == 1) throw new BridgeConnectionException("Test drop");
                var result = new LightRestoreResult();
                foreach (var state in states) result.Record(state, state, true, false);
                return result;
            }
            public void Dispose() { }
        }

        /// <summary>A playing TV: a fresh frame every half second until the test ends.</summary>
        sealed class Rig : IDisposable
        {
            public readonly VirtualClock Clock = new VirtualClock();
            public readonly CancellationTokenSource Stop = new CancellationTokenSource();
            public readonly FrameMailbox Mailbox = new FrameMailbox();
            public readonly Bridge Bridge = new Bridge();
            public readonly NativeSyncService Sync;
            public int Saves, Connections;
            public readonly List<RecordingDtls> Sessions = new List<RecordingDtls>();
            /// <summary>Runs after the first packet of the first session only.</summary>
            public Action OnFirstSend = () => { };

            public Rig(double endAt)
            {
                for (int i = 0; i * .5 < endAt; i++)
                {
                    double at = i * .5;
                    if (i == 0) Publish(at); else Clock.At(at, () => Publish(at));
                }
                Clock.At(endAt, Stop.Cancel);
                var cfg = NativeOracle.Config();
                cfg.Bridge.HttpsPort = 12345; // no real discovery in virtual-clock tests
                Sync = new NativeSyncService(cfg, Mailbox, _ => Saves++, clock: Clock,
                    makeBridge: (_, trust) => Bridge, connect: (_, token) =>
                    {
                        var transport = new RecordingDtls(Clock);
                        Sessions.Add(transport);
                        if (++Connections == 1)
                        {
                            bool done = false;
                            transport.AfterSend = () => { if (!done) { done = true; OnFirstSend(); } };
                        }
                        return transport;
                    });
            }
            private void Publish(double at) { Mailbox.Publish(1, 1, Enumerable.Repeat((byte)90, 12).ToArray(), at); }
            public void Run() { Sync.Run(Stop.Token); }
            public void Dispose() { Stop.Dispose(); Mailbox.Dispose(); }
        }

        [Fact]
        public void ScreenOffReleasesTheLightsAndKeepsTheSavedChoice()
        {
            using (var rig = new Rig(6))
            {
                string state = null;
                rig.OnFirstSend = () => rig.Sync.ScreenChanged(false);
                rig.Clock.At(5, () => state = rig.Sync.State);
                rig.Run();
                Assert.Equal(1, rig.Bridge.Count("start"));
                Assert.Equal(1, rig.Bridge.Count("stop"));
                Assert.Equal(1, rig.Bridge.Count("restore"));
                Assert.Equal("standby", state);
                Assert.True(rig.Sync.Standby);
                Assert.True(rig.Sync.Control.Enabled); // still "on" in the menu and in storage
                Assert.Equal(0, rig.Saves);
            }
        }

        [Fact]
        public void ByDefaultSyncWaitsForTheMenuAfterTheScreenComesBack()
        {
            using (var rig = new Rig(12))
            {
                int startsBeforeMenu = -1; bool standbyBeforeMenu = false;
                rig.OnFirstSend = () => rig.Sync.ScreenChanged(false);
                rig.Clock.At(3, () => rig.Sync.ScreenChanged(true));
                rig.Clock.At(7, () => { startsBeforeMenu = rig.Bridge.Count("start"); standbyBeforeMenu = rig.Sync.Standby; });
                rig.Clock.At(7.5, () => rig.Sync.MenuOpened());
                rig.Run();
                Assert.Equal(1, startsBeforeMenu); // four seconds of picture, and the room stays as it was
                Assert.True(standbyBeforeMenu);
                Assert.Equal(2, rig.Bridge.Count("start"));
                Assert.False(rig.Sync.Standby);
            }
        }

        [Fact]
        public void SyncLeftOnWaitsForTheMenuWhenTheServiceStarts()
        {
            using (var rig = new Rig(6))
            {
                rig.Sync.ServiceStarted();
                int startsBeforeMenu = -1; string state = null;
                rig.Clock.At(3, () => { startsBeforeMenu = rig.Bridge.Count("start"); state = rig.Sync.State; });
                rig.Clock.At(3.5, () => rig.Sync.MenuOpened());
                rig.Run();
                Assert.Equal(0, startsBeforeMenu);
                Assert.Equal("standby", state);
                Assert.Equal(1, rig.Bridge.Count("start"));
                Assert.False(rig.Sync.Standby);
                Assert.True(rig.Sync.Control.Enabled);
                Assert.Equal(0, rig.Saves);
            }
        }

        [Fact]
        public void WithResumeOnWakeSyncLeftOnStartsWithTheService()
        {
            using (var rig = new Rig(4))
            {
                rig.Sync.SetResumeOnWake(true);
                rig.Sync.ServiceStarted();
                Assert.False(rig.Sync.Standby);
                rig.Run();
                Assert.Equal(1, rig.Bridge.Count("start"));
            }
        }

        [Fact]
        public void SyncLeftOffIsNotPutOnStandbyWhenTheServiceStarts()
        {
            using (var rig = new Rig(1))
            {
                rig.Sync.SetEnabled(false);
                rig.Sync.ServiceStarted();
                Assert.False(rig.Sync.Standby);
            }
        }

        [Fact]
        public void ResumeOnWakeStartsAgainWhenTheScreenComesBack()
        {
            using (var rig = new Rig(10))
            {
                rig.Sync.SetResumeOnWake(true);
                Assert.Equal(1, rig.Saves);
                bool standbyWhileOff = false;
                rig.OnFirstSend = () => rig.Sync.ScreenChanged(false);
                rig.Clock.At(2.5, () => standbyWhileOff = rig.Sync.Standby);
                rig.Clock.At(3, () => rig.Sync.ScreenChanged(true));
                rig.Run();
                Assert.True(standbyWhileOff); // released while off, whatever the setting
                Assert.Equal(2, rig.Bridge.Count("start"));
                Assert.Equal(2, rig.Bridge.Count("restore"));
                Assert.False(rig.Sync.Standby);
                Assert.Equal(1, rig.Saves); // the screen itself never writes settings
            }
        }

        [Fact]
        public void AMenuRequestWhileTheScreenIsOffDoesNotLightTheRoom()
        {
            // The menu was open when the TV was switched off: its last
            // requests can arrive after the screen-off report.
            using (var rig = new Rig(8))
            {
                rig.OnFirstSend = () => rig.Sync.ScreenChanged(false);
                rig.Clock.At(3, () => rig.Sync.MenuOpened());
                rig.Run();
                Assert.Equal(1, rig.Bridge.Count("start"));
                Assert.True(rig.Sync.Standby);
            }
        }

        [Fact]
        public void AServiceStartedWithTheScreenOffTakesNoLights()
        {
            using (var rig = new Rig(5))
            {
                rig.Sync.ScreenChanged(false);
                rig.Run();
                Assert.Empty(rig.Bridge.Trace);
                Assert.True(rig.Sync.Control.Enabled);
            }
        }

        [Fact]
        public void RepeatedReportsAndAScreenThatWasNeverOffChangeNothing()
        {
            using (var rig = new Rig(5))
            {
                rig.OnFirstSend = () => { rig.Sync.ScreenChanged(true); rig.Sync.ScreenChanged(true); rig.Sync.MenuOpened(); };
                rig.Run();
                Assert.Equal(1, rig.Bridge.Count("start")); // one unbroken session
                Assert.Equal(1, rig.Connections);
                Assert.False(rig.Sync.Standby);
            }
        }

        [Fact]
        public void StoppingWhileTheScreenIsOffIsSavedAndReportedAsOff()
        {
            using (var rig = new Rig(6))
            {
                string state = null;
                rig.OnFirstSend = () => rig.Sync.ScreenChanged(false);
                rig.Clock.At(3, () => rig.Sync.SetEnabled(false));
                rig.Clock.At(5, () => state = rig.Sync.State);
                rig.Run();
                Assert.Equal("off", state);
                Assert.False(rig.Sync.Control.Enabled);
                Assert.Equal(1, rig.Saves);
            }
        }

        [Fact]
        public void ResumeOnWakeIsOffUnlessChosenAndSurvivesSavingAndANewProvisionedBuild()
        {
            Assert.False(NativeOracle.Config().Tv.ResumeOnWake); // settings saved before the option existed
            string stored = null;
            var store = new ConfigurationStore(() => stored, s => stored = s);
            var cfg = NativeOracle.Config();
            string Seed() => new JObject { ["provisioning_id"] = Guid.NewGuid().ToString(),
                ["configuration"] = JObject.Parse(cfg.Serialize()) }.ToString();
            var initial = store.Load(Seed());
            Assert.False(initial.Tv.ResumeOnWake);
            Assert.Equal(ArtMode.KeepSyncing, initial.Tv.ArtModePolicy);
            initial.Tv.ArtModePolicy = ArtMode.Tv;
            initial.Tv.AfterSync = RestoreMode.Hue;
            initial.Tv.ResponseMode = ResponseModes.Fast;
            initial.Tv.ResumeOnWake = true;
            store.Save(initial);
            Assert.True(new ConfigurationStore(() => stored, s => stored = s).Load().Tv.ResumeOnWake);
            var imported = store.Load(Seed());
            Assert.True(imported.Tv.ResumeOnWake);
            Assert.Equal(ArtMode.Tv, imported.Tv.ArtModePolicy);
            Assert.Equal(RestoreMode.Hue, imported.Tv.AfterSync);
            Assert.Equal(ResponseModes.Fast, imported.Tv.ResponseMode);
            Assert.True(SyncConfiguration.Parse(initial.Serialize()).Tv.ResumeOnWake);
        }

        [Fact]
        public void AFailedSaveStillAppliesTheChoiceAndWarns()
        {
            using (var mailbox = new FrameMailbox())
            {
                var cfg = NativeOracle.Config();
                var sync = new NativeSyncService(cfg, mailbox, _ => throw new InvalidOperationException(), clock: new VirtualClock());
                sync.SetResumeOnWake(true);
                Assert.True(sync.ResumeOnWake);
                Assert.Contains("resume-on-wake", sync.SettingsWarning);
            }
        }

        private static PanelViewState Ready()
        { return new PanelViewState { Reached = true, Enabled = true, ServiceState = "streaming" }; }

        private static PanelNavigation OpenHelp(PanelViewState state)
        {
            var nav = new PanelNavigation();
            for (int i = 0; nav.HomeFocus != PanelNavigation.Help && i < 10; i++) nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Help, nav.Page);
            return nav;
        }

        private static PanelNavigation OpenSettings(PanelViewState state)
        {
            var nav = new PanelNavigation();
            for (int i = 0; nav.HomeFocus != PanelNavigation.Settings && i < 10; i++) nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Settings, nav.Page);
            return nav;
        }

        [Fact]
        public void TheWakeSwitchFlipsInPlace()
        {
            var state = Ready();
            var nav = OpenSettings(state);
            for (int i = 0; i < PanelNavigation.SettingsWake; i++) nav.Handle(PanelKey.Down, state);
            Assert.Equal(PanelNavigation.SettingsWake, nav.SettingsFocus);
            var on = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelActionKind.Wake, on.Kind); Assert.Equal("true", on.Value);
            Assert.Equal(PanelPage.Settings, nav.Page);
            state.Wake.Select(true);
            var off = nav.Handle(PanelKey.Accept, state);
            Assert.Equal("false", off.Value);
            // The rows above it still open what they did.
            nav.Handle(PanelKey.Up, state); nav.Handle(PanelKey.Up, state); nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Response, nav.Page);
        }

        [Fact]
        public void TheSwitchDoesNothingBeforeSetupOrWithoutTheService()
        {
            var state = new PanelViewState { Reached = false };
            var nav = OpenSettings(state);
            for (int i = 0; i < 4; i++) nav.Handle(PanelKey.Down, state);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            Assert.Equal(PanelPage.Settings, nav.Page);
            Assert.Contains("disabled", PanelScene.Create(nav, state).Elements.Single(e => e.Id == "wake-border").Asset);
        }

        [Fact]
        public void TheSwitchShowsItsState()
        {
            var state = Ready();
            var nav = OpenSettings(state);
            string Value() => PanelScene.Create(nav, state).Elements.Single(e => e.Id == "wake-value-text").Text;
            string Hint() => PanelScene.Create(nav, state).Elements.Single(e => e.Id == "wake-hint").Text;
            Assert.Equal("Resume on wake", PanelScene.Create(nav, state).Elements.Single(e => e.Id == "wake-title").Text);
            Assert.Equal("Off", Value());
            Assert.Contains("when you open Overscan", Hint());
            state.Wake.Select(true);
            Assert.Equal("Saving…", Value());
            state.Wake.ReadStatus("true");
            Assert.Equal("On", Value());
            Assert.Contains("Resume sync on wake", Hint());
            Assert.Contains("may need to open Overscan", Hint());
        }

        [Fact]
        public void TheChoiceTravelsLikeTheOtherSettings()
        {
            var choice = new PanelWakeChoice();
            var request = new Dictionary<string, string>();
            choice.WriteRequest(request.Add);
            Assert.Empty(request); // opening the menu never overwrites the saved setting
            choice.ReadStatus("true");
            Assert.True(choice.Selected); Assert.False(choice.Pending);
            choice.ReadStatus(""); choice.ReadStatus("yes"); // an older service, or nonsense
            Assert.True(choice.Selected);
            choice.Select(false);
            Assert.True(choice.Pending);
            choice.ReadStatus("true"); // an old reply cannot undo the newer choice
            Assert.False(choice.Selected);
            choice.WriteRequest(request.Add);
            Assert.Equal("false", request["resume_on_wake"]);

            var close = new Dictionary<string, string>();
            PanelCloseRequest.WriteClose(close.Add, -1, new PanelAreaChoice(), new PanelColourChoice(),
                new PanelResponseChoice(), new PanelBrightnessChoice(), choice);
            Assert.Equal("false", close["resume_on_wake"]); // a quick BACK still saves it

            var fields = new Dictionary<string, string>();
            PanelProtocol.WriteStatus(fields.Add, true, true, "streaming", "Room", "", null, null);
            Assert.False(fields.ContainsKey("resume_on_wake"));
            fields.Clear();
            PanelProtocol.WriteStatus(fields.Add, true, true, "streaming", "Room", "", null, null, resumeOnWake: "false");
            Assert.Equal("false", fields["resume_on_wake"]);
        }
    }
}

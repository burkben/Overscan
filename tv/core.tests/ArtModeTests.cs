using System;
using System.Collections.Generic;
using System.Linq;
using HueSyncProbe;
using System.Threading;
using Tizen.Applications;
using Tizen.System;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public partial class StandbyTests
    {
        [Theory]
        [InlineData(ArtMode.Tv)]
        [InlineData(ArtMode.External)]
        public void ArtReleasesOnceAndResumesOnConfirmedViewingIndependentOfWake(string source)
        {
            using var rig = new Rig(10);
            var sync = rig.Sync;
            sync.SetArtModePolicy(source);
            Assert.True(sync.ObserveArtMode(source, false));
            rig.OnFirstSend = () => sync.ObserveArtMode(source, true);
            rig.Clock.At(2, () =>
            {
                Assert.Equal("standby", sync.State);
                Assert.True(sync.ArtPaused);
                Assert.Equal("on", sync.ArtStatus);
                Assert.True(sync.Control.Enabled);
                Assert.Equal(1, rig.Bridge.Count("restore"));
                sync.MenuOpened();
                sync.ObserveArtMode(source, true);
                sync.ObserveArtMode(source, null);
                Assert.Equal("unknown", sync.ArtStatus);
                Assert.True(sync.Standby);
            });
            rig.Clock.At(5, () =>
            {
                Assert.Equal(1, rig.Bridge.Count("start"));
                sync.ObserveArtMode(source, false);
            });
            rig.Run();
            Assert.Equal(2, rig.Bridge.Count("snapshot"));
            Assert.Equal(2, rig.Bridge.Count("start"));
            Assert.Equal(2, rig.Bridge.Count("stop"));
            Assert.Equal(2, rig.Bridge.Count("restore"));
            Assert.Equal(1, rig.Saves); // only the TV's source choice
            Assert.False(sync.Standby);
            Assert.Equal("off", sync.ArtStatus);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ManualStopWinsOverBothArtAndPower(bool stopInArt)
        {
            using var rig = new Rig(10);
            var sync = rig.Sync;
            sync.SetResumeOnWake(true);
            sync.SetArtModePolicy(ArtMode.Tv);
            rig.OnFirstSend = () =>
            {
                if (!stopInArt) sync.SetEnabled(false);
                sync.ObserveArtMode(ArtMode.Tv, true);
                if (stopInArt) sync.SetEnabled(false);
            };
            rig.Clock.At(3, () => sync.ScreenChanged(false));
            rig.Clock.At(4, () => sync.ScreenChanged(true, true));
            rig.Clock.At(5, () => sync.ObserveArtMode(ArtMode.Tv, false));
            rig.Clock.At(6, sync.MenuOpened);
            rig.Run();
            Assert.False(sync.Control.Enabled);
            Assert.False(sync.Standby);
            Assert.Equal(1, rig.Bridge.Count("start"));
            Assert.Equal(1, rig.Bridge.Count("restore"));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void WakeDirectlyIntoArtHoldsBothWorkersUntilViewingAndPowerAllowIt(bool resume)
        {
            using var rig = new Rig(10);
            var sync = rig.Sync;
            sync.SetResumeOnWake(resume);
            sync.SetArtModePolicy(ArtMode.Tv);
            sync.ScreenChanged(false);
            sync.ServiceStarted();
            Assert.False(sync.ObserveArtMode(ArtMode.Tv, false));
            rig.Clock.At(2, () => sync.ScreenChanged(true, true));
            rig.Clock.At(5, () =>
            {
                Assert.True(sync.ArtPaused);
                Assert.True(sync.Standby);
                Assert.Equal(0, rig.Bridge.Count("verify"));
                sync.ObserveArtMode(ArtMode.Tv, false);
                Assert.Equal(!resume, sync.Standby);
            });
            rig.Clock.At(7, () =>
            {
                Assert.Equal(resume ? 1 : 0, rig.Bridge.Count("start"));
                sync.MenuOpened();
            });
            rig.Run();
            Assert.Equal(1, rig.Bridge.Count("start"));
        }

        [Fact]
        public void PairedReportsRequireTheSelectedSourceAndAreForgottenOnWakeAndColdStart()
        {
            using var rig = new Rig(2);
            var sync = rig.Sync;
            Assert.False(sync.ObserveArtMode(ArtMode.KeepSyncing, true));
            Assert.False(sync.ObserveArtMode(ArtMode.External, true));
            sync.SetArtModePolicy(ArtMode.Tv);
            Assert.False(sync.ObserveArtMode(ArtMode.External, true));
            Assert.False(sync.Standby);
            sync.SetArtModePolicy(ArtMode.External);
            Assert.True(sync.ArtPaused);
            Assert.False(sync.ObserveArtMode(ArtMode.Tv, false));
            Assert.True(sync.ObserveArtMode(ArtMode.External, false));
            Assert.False(sync.Standby);
            sync.SetResumeOnWake(true);
            sync.ScreenChanged(false);
            Assert.False(sync.ObserveArtMode(ArtMode.External, false));
            sync.ScreenChanged(true, false);
            Assert.Equal("unknown", sync.ArtStatus);
            Assert.True(sync.Standby);
            sync.SetArtModePolicy(ArtMode.KeepSyncing);
            Assert.False(sync.Standby);
            var cfg = NativeOracle.Config();
            cfg.Tv.ArtModePolicy = ArtMode.External;
            cfg.Tv.ResumeOnWake = true;
            var cold = new NativeSyncService(SyncConfiguration.Parse(cfg.Serialize()), rig.Mailbox, _ => { });
            cold.ServiceStarted();
            Assert.True(cold.Standby);
            Assert.True(cold.ArtPaused);
            Assert.Equal("unknown", cold.ArtStatus);
            cfg.Tv.ArtModePolicy = "future-choice";
            Assert.Equal(ArtMode.KeepSyncing, cfg.Tv.ArtModePolicy);
            Assert.Throws<ArgumentException>(() => cold.SetArtModePolicy("typo"));
        }

        [Fact]
        public void ImmediateWakeRequiresAPictureTakenAfterThePause()
        {
            using var rig = new Rig(2);
            var sync = rig.Sync;
            sync.SetResumeOnWake(true);
            sync.SetArtModePolicy(ArtMode.Tv);
            Assert.True(sync.Receiving);
            rig.Clock.Advance(.05);
            sync.ScreenChanged(false);
            Assert.False(sync.Receiving);
            rig.Clock.Advance(.1);
            sync.ScreenChanged(true, false);
            Assert.False(sync.Receiving);
            var rgb = Enumerable.Repeat((byte)90, 12).ToArray();
            Assert.False(rig.Mailbox.Publish(1, 1, rgb, .04, captureReturnedAt: .11));
            Assert.True(rig.Mailbox.Publish(1, 1, rgb, .12));
            Assert.True(sync.Receiving);
            rig.Clock.Advance(.16);
            sync.ObserveArtMode(ArtMode.Tv, true);
            rig.Clock.Advance(.2);
            sync.ObserveArtMode(ArtMode.Tv, false);
            Assert.False(sync.Receiving);
            Assert.False(rig.Mailbox.Publish(1, 1, rgb, .15, captureReturnedAt: .22));
            Assert.True(rig.Mailbox.Publish(1, 1, rgb, .23));
            Assert.True(sync.Receiving);
        }

        [Fact]
        public void RefusedStartCannotOverwriteAManualStopOrClearAHold()
        {
            using var rig = new Rig(1);
            var sync = rig.Sync;
            sync.SetEnabled(false);
            sync.SetArtModePolicy(ArtMode.Tv, true);
            Assert.Contains("Art Mode", sync.StartIfAwake());
            Assert.False(sync.Control.Enabled);
            sync.ScreenChanged(false);
            Assert.Equal("the TV screen is off", sync.StartIfAwake());
            Assert.False(sync.Control.Enabled);
            Assert.Equal(2, rig.Saves);
            sync.ScreenChanged(true, false);
            Assert.True(sync.Standby);
            Assert.Null(sync.StartIfAwake());
            Assert.True(sync.Control.Enabled);
            Assert.False(sync.Standby);
            Assert.Equal(3, rig.Saves);
        }

        [Fact]
        public void WatcherDefersNewCapturesOnlyOnWakeOrLeavingDim()
        {
            using var rig = new Rig(10);
            var sync = rig.Sync;
            sync.SetResumeOnWake(true);
            Display.State = DisplayState.Normal;
            using var screen = new ScreenWatch(() => sync, _ => { }, rig.Clock);
            Assert.True(screen.CanCapture);
            Display.Change(DisplayState.Dim);
            screen.Check();
            Assert.False(sync.Standby);
            Assert.True(screen.CanCapture);
            Display.Change(DisplayState.Normal);
            Assert.False(screen.CanCapture);
            rig.Clock.Advance(.9);
            screen.Check(); // a repeated poll must not extend the interval
            rig.Clock.Advance(1.01);
            Assert.True(screen.CanCapture);
            Display.Change(DisplayState.Off);
            Assert.False(screen.CanCapture);
            Display.Change(DisplayState.Unknown);
            screen.Check();
            Assert.True(screen.Off);
            Assert.True(sync.Standby);
            Display.Change(DisplayState.Normal);
            screen.Check();
            Assert.False(sync.Standby);
            Assert.False(screen.CanCapture);
            rig.Clock.Advance(2.02);
            Assert.True(screen.CanCapture);
            screen.Dispose();
            Assert.False(screen.CanCapture);
        }

        [Fact]
        public void DisplayCallbackNeverWaitsForAnInProgressServiceActionAndPreservesFastOffOn()
        {
            using var rig = new Rig(10);
            var sync = rig.Sync;
            sync.SetResumeOnWake(true);
            sync.SetArtModePolicy(ArtMode.External);
            sync.ObserveArtMode(ArtMode.External, false);
            Display.State = DisplayState.Normal;
            using var block = new ManualResetEventSlim(true);
            using var entered = new ManualResetEventSlim(false);
            int timedOut = 0;
            using var screen = new ScreenWatch(() =>
            {
                entered.Set();
                if (!block.Wait(TimeSpan.FromSeconds(5))) Interlocked.Exchange(ref timedOut, 1);
                return sync;
            }, _ => { }, rig.Clock);
            entered.Reset();
            block.Reset();
            var worker = new Thread(screen.Check);
            worker.Start();
            try
            {
                Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
                Display.Change(DisplayState.Off);
                Display.Change(DisplayState.Normal);
                Assert.False(block.IsSet);
                Assert.False(screen.CanCapture);
            }
            finally { block.Set(); worker.Join(); }
            screen.Check();
            Assert.Equal(0, timedOut);
            Assert.True(sync.ArtPaused);
            Assert.True(sync.Standby);
            Assert.Equal("unknown", sync.ArtStatus);
            Assert.Contains("turned off 1 time", screen.Report);
            Assert.True(sync.ObserveArtMode(ArtMode.External, false));
            Assert.False(sync.Standby);
        }

        [Fact]
        public void DisplayChangeWinsOverStalePollAndDoesNotWaitForItsNativeRead()
        {
            using var rig = new Rig(10);
            Display.State = DisplayState.Normal;
            using var screen = new ScreenWatch(() => rig.Sync, _ => { }, rig.Clock);
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            int timedOut = 0;
            Display.OnRead = () =>
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(5))) Interlocked.Exchange(ref timedOut, 1);
            };
            var worker = new Thread(screen.Check);
            worker.Start();
            try
            {
                Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
                Display.Change(DisplayState.Off);
                Assert.True(screen.Off);
                Assert.False(screen.CanCapture);
            }
            finally { release.Set(); worker.Join(); Display.OnRead = null; }
            Assert.Equal(0, timedOut);
            Assert.True(screen.Off);
            Assert.True(rig.Sync.Standby);
        }

        [Fact]
        public void ASlowArtReadCannotBlockTheMenuOrApplyAnOldReadingAfterWake()
        {
            using var rig = new Rig(10);
            Display.State = DisplayState.Normal;
            ApplicationManager.Running = true;
            ApplicationRunningContext.Current = ApplicationRunningContext.AppState.Foreground;
            rig.Sync.SetArtModePolicy(ArtMode.Tv);
            rig.Sync.SetResumeOnWake(true);
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            using var screen = new ScreenWatch(() => rig.Sync, _ => { }, rig.Clock);
            int calls = 0, timedOut = 0;
            ApplicationManager.OnQuery = () =>
            {
                Interlocked.Increment(ref calls);
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(5))) Interlocked.Exchange(ref timedOut, 1);
            };
            var worker = new Thread(screen.Poll);
            worker.Start();
            try
            {
                Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
                screen.Check();
                screen.Poll();
                Display.Change(DisplayState.Off);
                Display.Change(DisplayState.Normal);
                screen.Check();
                rig.Clock.Advance(1.1);
                Assert.True(screen.CanCapture);
            }
            finally { release.Set(); worker.Join(); ApplicationManager.OnQuery = null; }
            Assert.Equal(0, timedOut);
            Assert.Equal(1, calls);
            Assert.Equal("unknown", rig.Sync.ArtStatus);
            Assert.True(rig.Sync.Standby);
            ApplicationRunningContext.Current = ApplicationRunningContext.AppState.Background;
            screen.Poll();
            Assert.False(rig.Sync.Standby);
        }

        [Fact]
        public void ActualScreenWatcherOnlyReadsTheSelectedArtAppAndIgnoresDimAndUnavailableSignals()
        {
            using var rig = new Rig(1);
            var sync = rig.Sync;
            Display.State = DisplayState.Normal;
            ApplicationManager.Running = null;
            ApplicationManager.LastId = null;
            using var screen = new ScreenWatch(() => sync, _ => { }, rig.Clock);
            Assert.Null(ApplicationManager.LastId);
            sync.SetArtModePolicy(ArtMode.Tv);
            screen.Check();
            Assert.Null(ApplicationManager.LastId);
            screen.Poll();
            Assert.Equal("org.tizen.art-app", ApplicationManager.LastId);
            Assert.Equal("unknown", sync.ArtStatus);
            Assert.False(sync.ArtPaused);
            Assert.False(sync.ArtSeen);
            ApplicationManager.Running = false;
            screen.Poll();
            Assert.Equal("unknown", sync.ArtStatus);
            ApplicationManager.Running = true;
            ApplicationRunningContext.Current = ApplicationRunningContext.AppState.Background;
            Display.Change(DisplayState.Dim);
            Assert.False(sync.Standby);
            ApplicationRunningContext.Current = ApplicationRunningContext.AppState.Foreground;
            screen.Poll();
            Assert.True(sync.ArtPaused);
            Assert.Contains("Art Mode: on", screen.Report);
            ApplicationManager.Running = null;
            screen.Poll();
            Assert.True(sync.ArtPaused);
            ApplicationManager.Running = false;
            screen.Poll();
            Assert.False(sync.Standby);
            Assert.True(sync.ArtSeen);
            Display.Change(DisplayState.Off);
            Assert.True(screen.Off);
            Display.Change(DisplayState.Unknown);
            screen.Check();
            Assert.True(screen.Off);
            Assert.True(sync.Standby);
            ApplicationManager.Running = true;
            Display.Change(DisplayState.Normal);
            rig.Clock.Advance(1.01);
            screen.Poll();
            Assert.True(sync.ArtPaused);
            ApplicationRunningContext.Current = ApplicationRunningContext.AppState.Background;
            screen.Poll();
            Assert.False(sync.ArtPaused);
            Assert.True(sync.Standby); // wake is off
            sync.MenuOpened();
            Assert.False(sync.Standby);
        }

        [Fact]
        public void ArtMenuShowsThreeSourcesAndRequiresAPairedClientForExternal()
        {
            var state = Ready();
            var nav = OpenSettings(state);
            for (int i = 0; i < PanelNavigation.SettingsArt; ++i) nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Art, nav.Page);
            Assert.Equal(0, nav.ArtFocus);
            var scene = PanelScene.Create(nav, state);
            Assert.Contains(scene.Elements, e => e.Id == "art-external-hint" && e.Text.Contains("Pair a device"));
            nav.Handle(PanelKey.Down, state);
            var tv = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelActionKind.Art, tv.Kind);
            Assert.Equal(ArtMode.Tv, tv.Value);
            Assert.Equal(PanelPage.Settings, nav.Page);
            state.Art.Select(tv.Value);
            var request = new Dictionary<string, string>();
            PanelCloseRequest.WriteClose(request.Add, -1, state.Areas, state.Colours, art: state.Art);
            Assert.Equal(ArtMode.Tv, request["art_mode_policy"]);
            state.Art.ReadStatus(ArtMode.Tv, request["art_mode_policy"]);
            Assert.False(state.Art.Pending);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(1, nav.ArtFocus);
            nav.Handle(PanelKey.Down, state);
            Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Accept, state).Kind);
            state.ApiClients = 1;
            Assert.Equal(ArtMode.External, nav.Handle(PanelKey.Accept, state).Value);
            nav.Handle(PanelKey.Accept, state);
            nav.Handle(PanelKey.Back, state);
            Assert.Equal(PanelPage.Settings, nav.Page);
            nav.Handle(PanelKey.Back, state);
            state.ArtPaused = true;
            state.ArtStatus = "on";
            Assert.False(state.CanStart);
            Assert.True(state.ShowStop);
            Assert.Equal("SYNC PAUSED", PanelScene.Create(nav, state).Elements.Single(e => e.Id == "status-label").Text);
            var home = new PanelNavigation();
            Assert.Contains(PanelScene.Create(home, state).Elements, e => e.Text == "Art Mode settings");
            Assert.Equal(PanelActionKind.None, home.Handle(PanelKey.Accept, state).Kind);
            Assert.Equal(PanelPage.Art, home.Page);
            home.Handle(PanelKey.Back, state);
            Assert.Equal(PanelPage.Settings, home.Page);
            Assert.Equal(PanelNavigation.SettingsArt, home.SettingsFocus);
            state.ArtSeen = true;
            state.ArtStatus = "off";
            state.ArtPaused = false;
            nav = OpenSettings(state);
            for (int i = 0; i < PanelNavigation.SettingsArt; ++i) nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Accept, state);
            Assert.Contains(PanelScene.Create(nav, state).Elements, e => e.Id == "art-status" && e.Text.Contains("detected during"));
        }
    }
}

// Stand-ins for the two read-only TV APIs used by the real ScreenWatch.
namespace Tizen.System
{
    internal enum DisplayState { Unknown, Normal, Dim, Off }
    internal sealed class DisplayStateChangedEventArgs : EventArgs { public DisplayState State; }
    internal static class Display
    {
        public static Action OnRead;
        private static DisplayState _state;
        public static DisplayState State
        {
            get { var state = _state; OnRead?.Invoke(); return state; }
            set { _state = value; }
        }
        public static event EventHandler<DisplayStateChangedEventArgs> StateChanged;
        public static void Change(DisplayState state)
        {
            State = state;
            StateChanged?.Invoke(null, new DisplayStateChangedEventArgs { State = state });
        }
    }
}

namespace Tizen.Applications
{
    internal static class ApplicationManager
    {
        public static Action OnQuery;
        public static bool? Running;
        public static string LastId;
        public static bool IsRunning(string id)
        {
            OnQuery?.Invoke();
            LastId = id;
            return Running ?? throw new InvalidOperationException();
        }
    }

    internal sealed class ApplicationRunningContext : IDisposable
    {
        public enum AppState { Foreground, Background, Terminated }
        public static AppState Current;
        public AppState State => Current;
        public ApplicationRunningContext(string id) { Assert.Equal("org.tizen.art-app", id); }
        public void Dispose() { }
    }
}

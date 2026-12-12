using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class PairingTests
    {
        const string BridgeId = "001788fffe000001", RoomId = "00000000-0000-0000-0000-000000000001";
        const string User = "synthetic-pairing-test", Key = "00112233445566778899aabbccddeeff";

        sealed class Network : IHuePairingNetwork
        {
            public PairingBridge[] Bridges = { new PairingBridge(BridgeId, "192.0.2.2", "Test bridge") };
            public EntertainmentArea[] Rooms = { new EntertainmentArea(RoomId, "Test room") };
            public int PairAttempts, IssuedKeys;
            public Action<CancellationToken> BeforePair, BeforeDiscover;
            public bool WaitForButton, FailAreas;
            public PairingBridge[] Discover(CancellationToken token) { BeforeDiscover?.Invoke(token); return Bridges; }
            public PairingBridge Probe(string ip, CancellationToken token) { return Bridges[0]; }
            public BridgeCredentials Pair(BridgeSettings bridge, Action<string> savePin, CancellationToken token)
            {
                PairAttempts++;
                new BridgeTrust(bridge.Id, bridge.CertificateSha256, savePin).Verify(NativeOracle.Certificate("bridge"));
                BeforePair?.Invoke(token);
                if (WaitForButton) throw new LinkButtonNotPressedException();
                IssuedKeys++;
                return new BridgeCredentials(User, Key);
            }
            public EntertainmentArea[] Areas(BridgeSettings bridge, CancellationToken token)
            {
                if (FailAreas) throw new BridgeConnectionException("Synthetic connection failure.");
                Assert.Equal(User, bridge.Username);
                Assert.Equal(Key, bridge.ClientKey);
                return Rooms;
            }
        }

        sealed class Harness
        {
            public string Saved;
            public bool FailWrite, CanStop = true;
            public int Starts, Stops;
            public readonly List<string> Events = new List<string>();
            public readonly Network Network = new Network();
            public PairingStore Store;
            public PairingController Controller;
            public SyncConfiguration Running;
            public Action<SyncConfiguration> SaveRunning;
            public Action StopAction;
            public Harness(TimeSpan? window = null) { Restart(window); }
            public void Restart(TimeSpan? window = null, bool startOff = false)
            {
                Store = new PairingStore(() => Saved, value =>
                {
                    if (FailWrite) throw new IOException("synthetic secret must not appear");
                    Saved = value; Events.Add("save");
                });
                Controller = new PairingController(Store, Network, (config, save) =>
                {
                    Events.Add("start"); Starts++; Running = config; SaveRunning = save;
                }, () =>
                {
                    Events.Add("stop"); Stops++; StopAction?.Invoke();
                    if (Running != null) { Running.Output.Enabled = false; try { SaveRunning(Running); } catch { } }
                    return CanStop;
                }, window, startOff);
            }
            public async Task Send(string action, string value = null)
            {
                Assert.True(Controller.Request(Guid.NewGuid().ToString(), Controller.Status.Context, action, value));
                await Controller.Work.WaitAsync(TimeSpan.FromSeconds(5));
            }
            public async Task Choose() { await Send("discover"); await Send("choose", BridgeId); }
            public async Task Pair() { await Choose(); await Send("pair"); }
            public async Task Ready() { await Pair(); await Send("area", RoomId); }
        }

        [Fact]
        public async Task DiscoveryCanBeCancelledWithoutPersistingOrPairingAnything()
        {
            var h = new Harness();
            using var entered = new ManualResetEventSlim();
            h.Network.BeforeDiscover = token => { entered.Set(); token.WaitHandle.WaitOne(2000); token.ThrowIfCancellationRequested(); };
            Assert.True(h.Controller.Request("search", h.Controller.Status.Context, "discover"));
            Assert.True(entered.Wait(2000)); h.Controller.Cancel();
            await h.Controller.Work.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Null(h.Saved); Assert.Equal(0, h.Network.PairAttempts); Assert.False(h.Controller.Status.Busy);
        }

        [Fact]
        public void FreshInstallNeedsNoConfigurationAndDoesNotStartCapture()
        {
            var h = new Harness();
            Assert.Equal("welcome", h.Controller.Status.Stage);
            Assert.Equal(0, h.Starts); Assert.Null(h.Saved);
            Assert.False(h.Store.Load().Configuration.Output.Enabled);
            Assert.False(h.Controller.AllowsControls(h.Controller.Status.Context));
        }

        [Fact]
        public async Task SyncLeftOnIsKeptAfterARestart()
        {
            var h = new Harness(); await h.Ready();
            h.Running.Output.Enabled = true; h.SaveRunning(h.Running);
            // The service ends without stopping sync, as after a crash.
            h.Restart();
            Assert.Equal(2, h.Starts);
            Assert.True(h.Running.Output.Enabled);
        }

        [Fact]
        public async Task SyncLeftOnCanBeHeldOff()
        {
            var h = new Harness(); await h.Ready();
            h.Running.Output.Enabled = true; h.Running.Tv.ColourMode = ColourModes.Dominant;
            h.SaveRunning(h.Running);
            h.Restart(startOff: true);
            Assert.Equal(2, h.Starts);
            Assert.False(h.Running.Output.Enabled);
            // Not saved: the caller may turn it back on.
            Assert.True(h.Store.Load().Configuration.Output.Enabled);
            Assert.True(h.Controller.TakeHeldOff());
            Assert.False(h.Controller.TakeHeldOff());
            // Other settings are kept.
            Assert.Equal(ColourModes.Dominant, h.Running.Tv.ColourMode);
            Assert.True(h.Controller.AllowsControls(h.Controller.Status.Context));
        }

        [Fact]
        public async Task SyncLeftOffIsNotHeld()
        {
            var h = new Harness(); await h.Ready();
            Assert.False(h.Store.Load().Configuration.Output.Enabled);
            h.Restart(startOff: true);
            Assert.False(h.Running.Output.Enabled);
            Assert.False(h.Controller.TakeHeldOff());
        }

        [Fact]
        public async Task PairingIsSavedBeforeRoomSelectionAndResumesAfterRestart()
        {
            var h = new Harness(); await h.Pair();
            Assert.Equal("areas", h.Controller.Status.Stage);
            Assert.Equal(0, h.Starts);
            Assert.True(h.Store.Load().HasCredentials); Assert.False(h.Store.Load().Ready);
            h.Restart();
            Assert.Equal("areas", h.Controller.Status.Stage); Assert.Equal(0, h.Starts);
            await h.Send("areas"); await h.Send("area", RoomId);
            Assert.Equal("ready", h.Controller.Status.Stage); Assert.Equal(1, h.Starts);
            Assert.False(h.Running.Output.Enabled); Assert.True(h.Running.Tv.AreaSelectedOnTv);
            Assert.Equal(ColourModes.Average, h.Running.Tv.ColourMode);
            Assert.Equal(ZoneMap.FitStretch, h.Running.Output.Fit);
            Assert.True(h.Controller.AllowsControls(h.Controller.Status.Context));
            h.Restart(); Assert.Equal("ready", h.Controller.Status.Stage); Assert.Equal(2, h.Starts);
        }

        [Fact]
        public async Task PinIsSavedBeforeIssuingCredentialsAndFailureDoesNotTrustIt()
        {
            var h = new Harness(); await h.Choose(); h.FailWrite = true;
            await h.Send("pair");
            Assert.Equal(0, h.Network.IssuedKeys);
            Assert.False(h.Store.Load().HasCredentials);
            Assert.Equal("button", h.Controller.Status.Stage);
            Assert.DoesNotContain("synthetic secret", h.Controller.Status.Message);
            h.FailWrite = false; await h.Send("pair");
            Assert.Equal(1, h.Network.IssuedKeys); Assert.True(h.Store.Load().HasCredentials);
        }

        [Fact]
        public async Task CancelledLatePairingReplyCannotInstallCredentialsOrStartSync()
        {
            var h = new Harness(); await h.Choose();
            var entered = new TaskCompletionSource<bool>();
            using var release = new ManualResetEventSlim();
            h.Network.BeforePair = _ => { entered.SetResult(true); release.Wait(TimeSpan.FromSeconds(3)); };
            Assert.True(h.Controller.Request("cancel-test", h.Controller.Status.Context, "pair"));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            h.Controller.Cancel(); release.Set();
            await h.Controller.Work.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(h.Store.Load().HasCredentials); Assert.Equal(0, h.Starts);
            Assert.Equal("button", h.Controller.Status.Stage);
        }

        [Fact]
        public async Task ButtonTimeoutLeavesRetryableSetupWithTheOriginalPin()
        {
            var h = new Harness(TimeSpan.FromMilliseconds(40)); await h.Choose();
            h.Network.WaitForButton = true; await h.Send("pair");
            Assert.False(h.Controller.Status.Busy); Assert.False(h.Store.Load().HasCredentials);
            Assert.NotNull(h.Store.Load().Configuration.Bridge.CertificateSha256);
            Assert.Equal("button", h.Controller.Status.Stage);
            Assert.False(string.IsNullOrWhiteSpace(h.Controller.Status.Message));
            h.Network.WaitForButton = false; await h.Send("pair");
            Assert.True(h.Store.Load().HasCredentials);
        }

        [Fact]
        public async Task DuplicateAndConcurrentCommandsCannotCreateMultipleBridgeUsers()
        {
            var h = new Harness(); await h.Choose();
            using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            h.Network.BeforePair = _ => { entered.Set(); release.Wait(TimeSpan.FromSeconds(3)); };
            string context = h.Controller.Status.Context;
            Assert.True(h.Controller.Request("same-request", context, "pair"));
            Assert.True(entered.Wait(2000));
            Assert.True(h.Controller.Request("same-request", context, "pair"));
            Assert.False(h.Controller.Request("different-request", context, "pair"));
            release.Set(); await h.Controller.Work.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(h.Controller.Request("same-request", context, "pair"));
            Assert.Equal(1, h.Network.IssuedKeys);
        }

        [Fact]
        public async Task ResetStopsBeforeClearingKeysRejectsOldControlsAndSurvivesRestart()
        {
            var h = new Harness(); await h.Ready();
            string oldContext = h.Controller.Status.Context;
            Action<SyncConfiguration> oldSave = h.SaveRunning;
            var oldConfiguration = h.Running;
            h.Running.Output.Enabled = true; h.Running.Tv.ColourMode = ColourModes.Dominant;
            h.Running.Tv.Brightness = BrightnessLevels.Brighter; h.Running.Tv.ResumeOnWake = true; h.SaveRunning(h.Running);
            h.Events.Clear();
            h.StopAction = () => Assert.True(h.Store.Load().HasCredentials);
            await h.Send("reset");
            Assert.Equal("stop", h.Events[0]);
            Assert.Equal("welcome", h.Controller.Status.Stage); Assert.NotEqual(oldContext, h.Controller.Status.Context);
            Assert.False(h.Store.Load().HasCredentials); Assert.Null(h.Store.Load().Configuration.Bridge.CertificateSha256);
            Assert.Null(h.Store.Load().Configuration.Area.Id); Assert.False(h.Store.Load().Configuration.Output.Enabled);
            Assert.Equal(ColourModes.Dominant, h.Store.Load().Configuration.Tv.ColourMode);
            Assert.Equal(BrightnessLevels.Brighter, h.Store.Load().Configuration.Tv.Brightness); // this TV's choices outlive its bridge
            Assert.True(h.Store.Load().Configuration.Tv.ResumeOnWake);
            Assert.DoesNotContain(User, h.Saved); Assert.DoesNotContain(Key, h.Saved);
            Assert.False(h.Controller.AllowsControls(oldContext));
            Assert.False(h.Controller.Request("old-reset", oldContext, "reset"));
            Assert.Throws<ConfigurationException>(() => oldSave(oldConfiguration));
            h.Restart(); Assert.Equal("welcome", h.Controller.Status.Stage);
            Assert.Equal(1, h.Starts);
        }

        [Fact]
        public async Task ResetWaitsForCleanupEvenWhenThePanelCancels()
        {
            var h = new Harness(); await h.Ready();
            using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            h.StopAction = () => { entered.Set(); release.Wait(TimeSpan.FromSeconds(3)); };
            string context = h.Controller.Status.Context;
            Assert.True(h.Controller.Request("resetting", context, "reset")); Assert.True(entered.Wait(2000));
            Assert.Equal("resetting", h.Controller.Status.Stage);
            Assert.False(h.Controller.AllowsControls(context)); Assert.True(h.Store.Load().HasCredentials);
            h.Controller.Cancel(); release.Set(); await h.Controller.Work.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(h.Store.Load().HasCredentials);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ResetFailureKeepsOldPairingAndNeverRestartsLights(bool storageFailure)
        {
            var h = new Harness(); await h.Ready(); string context = h.Controller.Status.Context;
            h.Running.Output.Enabled = true; h.SaveRunning(h.Running);
            h.FailWrite = storageFailure; h.CanStop = storageFailure;
            await h.Send("reset");
            Assert.Equal(context, h.Controller.Status.Context); Assert.True(h.Store.Load().HasCredentials);
            Assert.Equal(storageFailure ? "ready" : "reset_failed", h.Controller.Status.Stage);
            Assert.Equal(storageFailure, h.Controller.AllowsControls(context));
            Assert.NotEmpty(h.Controller.Status.Message);
            Assert.False(h.Running.Output.Enabled);
            h.FailWrite = false; h.CanStop = true; await h.Send("reset"); Assert.False(h.Store.Load().HasCredentials);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task MissingRoomsOrReadFailureRetainsPairingForRefresh(bool failed)
        {
            var h = new Harness(); h.Network.Rooms = Array.Empty<EntertainmentArea>(); h.Network.FailAreas = failed;
            await h.Pair();
            Assert.True(h.Store.Load().HasCredentials); Assert.Equal(0, h.Starts);
            Assert.Equal("areas", h.Controller.Status.Stage); Assert.NotEmpty(h.Controller.Status.Message);
            h.Network.FailAreas = false; h.Network.Rooms = new[] { new EntertainmentArea(RoomId, "Test room") };
            await h.Send("areas"); await h.Send("area", RoomId);
            Assert.Equal(1, h.Network.IssuedKeys); Assert.Equal(1, h.Starts);
        }

        [Fact]
        public async Task FailedRoomSaveKeepsSetupIncompleteAndInvalidSelectionsNeverStart()
        {
            var h = new Harness(); await h.Pair(); await h.Send("area", Guid.NewGuid().ToString());
            Assert.Equal(0, h.Starts);
            h.FailWrite = true; await h.Send("area", RoomId);
            Assert.Equal(0, h.Starts); Assert.False(h.Store.Load().Ready);
            h.FailWrite = false; await h.Send("area", RoomId); Assert.Equal(1, h.Starts);
        }

        [Fact]
        public async Task SetupProtocolContainsNoCredentialsAndOmitsAllEmptyValues()
        {
            var h = new Harness();
            foreach (var stage in new[] { "welcome", "button", "areas", "ready", "reset" })
            {
                if (stage == "button") await h.Choose();
                if (stage == "areas") await h.Send("pair");
                if (stage == "ready") await h.Send("area", RoomId);
                if (stage == "reset") await h.Send("reset");
                var fields = new Dictionary<string, string>();
                PanelProtocol.WriteSetup((key, value) => { Assert.False(string.IsNullOrEmpty(value)); fields.Add(key, value); }, h.Controller.Status);
                string status = JsonConvert.SerializeObject(fields);
                Assert.DoesNotContain(User, status); Assert.DoesNotContain(Key, status);
                Assert.DoesNotContain("clientkey", status); Assert.DoesNotContain("username", status);
                Assert.DoesNotContain("cert_sha256", status);
            }
        }

        [Fact]
        public void CorruptedPreferencesOfferSetupInsteadOfCrashingOrLoggingContents()
        {
            var h = new Harness { Saved = "{invalid synthetic secret" }; h.Restart();
            Assert.Equal("welcome", h.Controller.Status.Stage); Assert.Equal(0, h.Starts);
            Assert.DoesNotContain("synthetic secret", h.Controller.Status.Message);
        }

        [Fact]
        public void PairingRequestsAndOutcomesMatchUnchangedPython()
        {
            var cases = JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "pairing.json")))["cases"];
            foreach (JToken fixture in cases)
            {
                var handler = new ScriptedHttp { Respond = _ => ScriptedHttp.Json(fixture["response"].ToString()) };
                using var client = new BridgeClient(NativeOracle.Config().Bridge, handler);
                string outcome = (string)fixture["outcome"];
                if (outcome == "button") Assert.Throws<LinkButtonNotPressedException>(() => client.Pair(CancellationToken.None));
                else if (outcome == "error") Assert.Throws<BridgeException>(() => client.Pair(CancellationToken.None));
                else
                {
                    var keys = client.Pair(CancellationToken.None);
                    Assert.Equal((string)fixture["credentials"][0], keys.Username);
                    Assert.Equal((string)fixture["credentials"][1], keys.ClientKey);
                }
                var request = Assert.Single(handler.Requests); request["authenticated"] = Assert.Single(handler.Authenticated);
                NativeOracle.EqualJson(fixture["requests"][0], request);
            }
        }

        [Theory]
        [InlineData("[{\"success\":{\"username\":\"bad\\nheader\",\"clientkey\":\"00112233445566778899aabbccddeeff\"}}]")]
        [InlineData("[{\"success\":{\"username\":\"synthetic\",\"clientkey\":\"invalid\"}}]")]
        [InlineData("[{\"error\":{\"type\":1,\"description\":\"synthetic credential echo\"}}]")]
        [InlineData("[null]")]
        [InlineData("[{\"success\":\"invalid\"}]")]
        public void InvalidOrEchoedPairingResponsesNeverReachDiagnostics(string response)
        {
            var handler = new ScriptedHttp { Respond = _ => ScriptedHttp.Json(response) };
            using var client = new BridgeClient(NativeOracle.Config().Bridge, handler);
            var error = Assert.Throws<BridgeException>(() => client.Pair(CancellationToken.None));
            Assert.DoesNotContain("synthetic credential echo", error.Message);
            Assert.DoesNotContain("bad\nheader", error.Message);
        }
    }
}

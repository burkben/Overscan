using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HueSyncProbe;
using Newtonsoft.Json.Linq;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public partial class LocalApiTests
    {
        private string Settings(string user, string key)
        {
            const string path = "/v1/settings";
            string first = Send("GET " + path + " HTTP/1.1\r\n\r\n");
            Assert.StartsWith("HTTP/1.1 401", first);
            string header = DigestTestClient.Header(user, key, "GET", path, DigestTestClient.Nonce(Challenge(first)));
            return Send("GET " + path + " HTTP/1.1\r\nAuthorization: " + header + "\r\n\r\n");
        }

        private static JObject Success(string response)
        {
            Assert.StartsWith("HTTP/1.1 200", response);
            return JObject.Parse(Body(response));
        }

        private NativeSyncService Controls(FrameMailbox mailbox, SessionTests.FakeBridge bridge = null,
            Action<SyncConfiguration> save = null, ISyncClock clock = null)
        {
            var sync = new NativeSyncService(NativeOracle.Config(), mailbox, save ?? (_ => { }), clock: clock,
                makeBridge: (_, __) => bridge ?? throw new InvalidOperationException("unexpected bridge request"));
            _settings = path => ApiSettings.Handle(sync, CancellationToken.None, path);
            return sync;
        }

        [Fact]
        public void RoomListAndAvailableChoicesRequireAPairedKeyAndRevealNoBridgeData()
        {
            var bridge = new SessionTests.FakeBridge { AvailableAreas = SessionTests.AreaOptions() };
            using var mailbox = new FrameMailbox();
            var sync = Controls(mailbox, bridge);
            string user = RegisterKey("Home Assistant", out var key);
            Assert.StartsWith("HTTP/1.1 401", Settings(user, "wrong-key"));
            Assert.Empty(bridge.Trace);
            sync.RefreshAreas(CancellationToken.None);
            string json = Settings(user, key);
            var data = Success(json);
            Assert.Equal("ready", data.Value<string>("areas_state"));
            Assert.Equal(sync.AreaId, data.Value<string>("area_id"));
            Assert.Equal(new[] { "Downstairs", "Upstairs" }, data["areas"].Select(a => (string)a["name"]));
            Assert.All(data["areas"].Cast<JObject>(), area =>
                Assert.Equal(new[] { "id", "name" }, area.Properties().Select(p => p.Name)));
            Assert.Equal(BrightnessLevels.All, data["choices"]["brightness"].Values<string>());
            Assert.Equal(new[] { "average", "dominant" }, data["choices"]["colour_mode"].Values<string>());
            Assert.Equal(PanelNavigation.Responses, data["choices"]["response_mode"].Values<string>());
            Assert.DoesNotContain("synthetic-test-user", json);
            Assert.DoesNotContain("127.0.0.1", json);
            Assert.DoesNotContain(key, json);
            Assert.DoesNotContain("layout", json);
            Assert.DoesNotContain("clientkey", json);
            Assert.DoesNotContain("cert_sha256", json);
            Assert.DoesNotContain("bridge", json);
            Assert.DoesNotContain("start", bridge.Trace);
            Assert.True(_access.ForgetAll());
            Assert.StartsWith("HTTP/1.1 401", Settings(user, key));
            Assert.StartsWith("HTTP/1.1 401", SignedPost("/v1/settings/brightness/dim", user, key));
        }

        [Fact]
        public void WritesAllFourSettingsWhileStandbyWithoutStartingCaptureOrReleasingPowerHold()
        {
            var bridge = new SessionTests.FakeBridge { AvailableAreas = SessionTests.AreaOptions() };
            using var mailbox = new FrameMailbox();
            string saved = null;
            var sync = Controls(mailbox, bridge, config => saved = config.Serialize());
            sync.ScreenChanged(false);
            sync.RefreshAreas(CancellationToken.None);
            string user = RegisterKey("HA", out var key);
            string room = sync.Areas.First(a => a.Id != sync.AreaId).Id;
            var changes = new Dictionary<string, string>
            {
                ["colour_mode"] = "dominant", ["brightness"] = "brighter",
                ["response_mode"] = "fast", ["area_id"] = room
            };
            foreach (var change in changes)
            {
                var result = Success(SignedPost("/v1/settings/" + change.Key + "/" + change.Value, user, key));
                Assert.Equal(change.Value, (string)result[change.Key]);
                Assert.True((bool)result["saved"]);
            }
            var data = Success(Settings(user, key));
            foreach (var change in changes) Assert.Equal(change.Value, (string)data[change.Key]);
            var stored = SyncConfiguration.Parse(saved);
            Assert.Equal("brighter", stored.Tv.Brightness);
            Assert.Equal("dominant", stored.Tv.ColourMode);
            Assert.Equal("fast", stored.Tv.ResponseMode);
            Assert.Equal(room, stored.Area.Id);
            Assert.True(stored.Tv.AreaSelectedOnTv);
            Assert.True(sync.Standby);
            Assert.True(sync.Control.Enabled);
            Assert.Empty(_syncCalls);
            Assert.Equal(new[] { "verify", "areas", "dispose" }, bridge.Trace);
        }

        [Fact]
        public void LoadingRoomsIsNonBlockingAndCoalescedEvenAfterColdBoot()
        {
            using var unblock = new ManualResetEventSlim(false);
            var bridge = new SessionTests.FakeBridge { AvailableAreas = SessionTests.AreaOptions() };
            bridge.OnStep = (step, token) => { if (step == "verify") unblock.Wait(5000, token); };
            using var mailbox = new FrameMailbox();
            var sync = Controls(mailbox, bridge);
            string user = RegisterKey("HA", out var key);
            string room = (string)bridge.AvailableAreas[1]["id"];
            try
            {
                for (int i = 0; i < 3; i++) Assert.Equal("loading", (string)Success(Settings(user, key))["areas_state"]);
                Assert.StartsWith("HTTP/1.1 409", SignedPost("/v1/settings/area_id/" + room, user, key));
                Success(SignedPost("/v1/stop", user, key));
                Assert.Equal(new[] { false }, _syncCalls);
            }
            finally { unblock.Set(); }
            Assert.True(SpinWait.SpinUntil(() => !sync.AreasLoading, 3000));
            Assert.Equal("ready", (string)Success(Settings(user, key))["areas_state"]);
            Assert.Equal(1, bridge.Trace.Count(t => t == "verify"));
            Success(SignedPost("/v1/settings/area_id/" + room, user, key));
            Assert.Equal(room, sync.AreaId);
        }

        [Fact]
        public void PeriodicRoomRefreshKeepsTheSelectorUsableUntilABridgeFailure()
        {
            var clock = new VirtualClock();
            using var unblock = new ManualResetEventSlim(false);
            using var mailbox = new FrameMailbox();
            var bridge = new SessionTests.FakeBridge { AvailableAreas = SessionTests.AreaOptions() };
            var sync = Controls(mailbox, bridge, clock: clock);
            string user = RegisterKey("HA", out var key);
            sync.RefreshAreas(CancellationToken.None);
            string original = sync.AreaId;
            string room = sync.Areas.First(a => a.Id != original).Id;
            bridge.OnStep = (step, token) =>
            {
                if (step != "verify") return;
                unblock.Wait(5000, token);
                throw new BridgeConnectionException("Could not reach the bridge.");
            };
            clock.Advance(61);
            try
            {
                var data = Success(Settings(user, key));
                Assert.True(sync.AreasLoading);
                Assert.Equal("ready", (string)data["areas_state"]);
                Assert.Equal(2, data["areas"].Count());
                Success(SignedPost("/v1/settings/area_id/" + room, user, key));
                Assert.Equal(room, sync.AreaId);
            }
            finally { unblock.Set(); }
            Assert.True(SpinWait.SpinUntil(() => !sync.AreasLoading, 3000));
            Assert.Equal("unavailable", (string)Success(Settings(user, key))["areas_state"]);
            Assert.Empty(sync.Areas);
            Assert.Throws<ConfigurationException>(() => sync.SelectArea(original));
            Assert.Equal(room, sync.AreaId);
            Assert.Equal(2, bridge.Trace.Count(t => t == "verify"));
        }

        [Theory]
        [InlineData("brightness/max")]
        [InlineData("brightness/bright/")]
        [InlineData("colour_mode/palette")]
        [InlineData("response_mode/FAST")]
        [InlineData("area_id/unknown")]
        [InlineData("art_mode_policy/external")]
        [InlineData("resume_on_wake/true")]
        [InlineData("alternative_video_capture/true")]
        [InlineData("bridge_ip/127.0.0.1")]
        public void InvalidOrTvOnlySettingsAreNeverApplied(string change)
        {
            using var mailbox = new FrameMailbox();
            int saves = 0;
            Controls(mailbox, save: _ => saves++);
            string user = RegisterKey("HA", out var key);
            Assert.StartsWith("HTTP/1.1 400", SignedPost("/v1/settings/" + change, user, key));
            Assert.Equal(0, saves);
        }

        [Fact]
        public void ASignatureIsForOneSpecificSettingAndValueAndUnsignedBodiesAreRefused()
        {
            using var mailbox = new FrameMailbox();
            int saves = 0;
            var sync = Controls(mailbox, save: _ => saves++);
            string user = RegisterKey("HA", out var key);
            const string path = "/v1/settings/brightness/dim";
            string Header() => DigestTestClient.Header(user, key, "POST", path, DigestTestClient.Nonce(Challenge(Post(path))));
            string header = Header();
            Assert.StartsWith("HTTP/1.1 401", Post("/v1/settings/brightness/bright", authorization: header));
            Assert.StartsWith("HTTP/1.1 400", Post(path, "{}", header));
            Assert.StartsWith("HTTP/1.1 400", SignedPost(path + "?value=bright", user, key));
            Assert.StartsWith("HTTP/1.1 405", Send("GET " + path + " HTTP/1.1\r\n\r\n"));
            Assert.StartsWith("HTTP/1.1 405", Post("/v1/settings"));
            Assert.Equal(0, saves);
            string expired = Header();
            _now += ApiAccess.NonceSeconds + 1;
            Assert.StartsWith("HTTP/1.1 401", Post(path, authorization: expired));
            Success(SignedPost(path, user, key));
            Assert.Equal(BrightnessLevels.Dim, sync.Control.Brightness);
            Assert.Equal(1, saves);
        }

        [Fact]
        public void RejectsAnUnlistedRoomAndHidesStaleRoomsAfterARefreshFailure()
        {
            using var mailbox = new FrameMailbox();
            var bridge = new SessionTests.FakeBridge { AvailableAreas = SessionTests.AreaOptions() };
            var sync = Controls(mailbox, bridge);
            string original = sync.AreaId;
            string user = RegisterKey("HA", out var key);
            sync.RefreshAreas(CancellationToken.None);
            string attempt = SignedPost("/v1/settings/area_id/" + Guid.NewGuid().ToString("D"), user, key);
            Assert.StartsWith("HTTP/1.1 409", attempt);
            bridge.OnStep = (step, token) => throw new BridgeIdentityException("private detail");
            sync.RefreshAreas(CancellationToken.None);
            var data = Success(Settings(user, key));
            Assert.Equal("unavailable", (string)data["areas_state"]);
            Assert.Empty((JArray)data["areas"]);
            Assert.DoesNotContain("private detail", data.ToString());
            Assert.StartsWith("HTTP/1.1 409", SignedPost("/v1/settings/area_id/" + bridge.AvailableAreas[1]["id"], user, key));
            Assert.Equal(original, sync.AreaId);
        }

        [Fact]
        public void FailedStorageReportsLiveChoicesAndRollsBackRoomSelection()
        {
            using var mailbox = new FrameMailbox();
            var bridge = new SessionTests.FakeBridge { AvailableAreas = SessionTests.AreaOptions() };
            var sync = Controls(mailbox, bridge, _ => throw new InvalidOperationException("private detail"));
            sync.RefreshAreas(CancellationToken.None);
            string original = sync.AreaId;
            string user = RegisterKey("HA", out var key);
            var data = Success(SignedPost("/v1/settings/brightness/bright", user, key));
            Assert.False((bool)data["saved"]);
            Assert.Equal("bright", sync.Control.Brightness);
            string response = SignedPost("/v1/settings/area_id/" + bridge.AvailableAreas[1]["id"], user, key);
            Assert.StartsWith("HTTP/1.1 409", response);
            Assert.DoesNotContain("private detail", response);
            Assert.Equal(original, sync.AreaId);
        }

        [Fact]
        public void AuthenticatedArtReportsCannotSelectTheirSourceOrChangeEnabled()
        {
            using var mailbox = new FrameMailbox();
            var sync = Controls(mailbox);
            string user = RegisterKey("HA", out var key);
            Assert.StartsWith("HTTP/1.1 409", SignedPost("/v1/art-mode/on", user, key));
            Assert.Equal(ArtMode.KeepSyncing, sync.ArtModePolicy);
            sync.SetArtModePolicy(ArtMode.External);
            Assert.StartsWith("HTTP/1.1 400", SignedPost("/v1/art-mode/yes", user, key));
            Assert.StartsWith("HTTP/1.1 401", SignedPost("/v1/art-mode/off", user, "wrong"));
            Assert.True((bool)Success(SignedPost("/v1/art-mode/on", user, key))["art_paused"]);
            Assert.True((bool)Success(SignedPost("/v1/art-mode/unknown", user, key))["art_paused"]);
            sync.SetEnabled(false);
            Assert.False((bool)Success(SignedPost("/v1/art-mode/off", user, key))["art_paused"]);
            Assert.False(sync.Control.Enabled);
            sync.ScreenChanged(false);
            Assert.StartsWith("HTTP/1.1 409", SignedPost("/v1/art-mode/off", user, key));
        }
    }
}

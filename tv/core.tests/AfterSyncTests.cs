using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using Newtonsoft.Json.Linq;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public partial class StandbyTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AFailedHueReadbackNeverReplaysTheOldWhiteAfterReconnect(bool cancelled)
        {
            using var rig = new Rig(8);
            rig.Bridge.ActionOnStop = HueStopAction.Scene;
            rig.Bridge.Snapshot = number =>
            {
                if (number == 2)
                {
                    // Hue owns the first release. Its behavior is then removed
                    // before the next session, which needs a fresh snapshot.
                    rig.Bridge.ActionOnStop = HueStopAction.None;
                    if (cancelled) throw new OperationCanceledException();
                    throw new BridgeConnectionException("Synthetic report failure");
                }
                var states = NativeOracle.Data["states"].Take(3).Select(s => (JObject)s.DeepClone()).ToArray();
                states[1]["mirek"] = number == 1 ? 366 : 200;
                return states;
            };
            rig.OnFirstSend = () => throw new BridgeConnectionException("Synthetic loss");
            rig.Run();
            Assert.Equal(2, rig.Bridge.Count("stop"));
            Assert.Equal(200, (int)Assert.Single(rig.Bridge.Restored)[1]["mirek"]);
        }
    }

    public partial class LightRestorationTests
    {
        private const string TestArea = "00000000-0000-0000-0000-000000000001";

        [Fact]
        public void AfterSyncUpgradesExistingPairingAndPersistsWithoutChangingPowerOrArt()
        {
            var old = JObject.Parse(NativeOracle.Config().Serialize());
            ((JObject)old["tv"]).Remove("after_sync");
            var cfg = SyncConfiguration.Parse(old.ToString());
            Assert.Equal(RestoreMode.Automatic, cfg.Tv.AfterSync);
            old["tv"]["after_sync"] = "future choice";
            Assert.Equal(RestoreMode.Automatic, SyncConfiguration.Parse(old.ToString()).Tv.AfterSync);

            using var frames = new FrameMailbox();
            var saved = new List<string>();
            bool fail = true;
            var service = new NativeSyncService(cfg, frames, c =>
            {
                if (fail) throw new InvalidOperationException();
                saved.Add(c.Serialize());
            });
            service.SetAfterSync(RestoreMode.Hue);
            Assert.NotEmpty(service.SettingsWarning);
            Assert.Equal(RestoreMode.Hue, service.AfterSync);
            fail = false;
            service.SetAfterSync(RestoreMode.Hue);
            service.SetAfterSync(RestoreMode.Hue);
            Assert.Throws<ArgumentException>(() => service.SetAfterSync("future choice"));
            Assert.Empty(service.SettingsWarning);
            var reopened = SyncConfiguration.Parse(Assert.Single(saved));
            Assert.Equal(RestoreMode.Hue, reopened.Tv.AfterSync);
            old["tv"]["after_sync"] = "hue";
            Assert.True(JToken.DeepEquals(old, JObject.Parse(reopened.Serialize())));
        }

        [Fact]
        public void HueReportUsesAllWhiteLampsAndDistinguishesMissingOffColorAndStreaming()
        {
            var cool = BridgeClient.LightState(White("cool", 200));
            var warm = BridgeClient.LightState(White("warm", 366));
            var off = BridgeClient.LightState(White("off", 400));
            off["on"] = false;
            var color = new JObject { ["on"] = true, ["xy"] = new JObject() };
            var streaming = new JObject { ["on"] = true, ["streaming"] = true };
            string Report(params JObject[] seen) => LightRestoreResult.HueReport(HueStopAction.LastState,
                new[] { off, warm, cool, color }, seen);
            Assert.Equal("Last restore: Hue app (Last on), 2/4 read, before 2732-5000 K, after 5000 K", Report(off, cool));
            Assert.EndsWith("after unknown", Report());
            Assert.EndsWith("after off", Report(off));
            Assert.EndsWith("after color", Report(color));
            Assert.EndsWith("after in use", Report(cool, streaming));
            Assert.DoesNotContain("matched", Report(warm, cool));
        }

        private static JObject StopBehavior(string area, string action)
        {
            return new JObject
            {
                ["type"] = "behavior_instance", ["script_id"] = "7719b841-6b3d-448d-a0e7-601ae9edb6a2",
                ["enabled"] = true, ["status"] = "running",
                ["metadata"] = new JObject { ["name"] = "not a reliable identifier" },
                ["configuration"] = new JObject
                {
                    ["end_state"] = action,
                    ["where"] = new JArray(new JObject { ["group"] = new JObject
                        { ["rid"] = area, ["rtype"] = "entertainment_configuration" } })
                }
            };
        }

        [Theory]
        [InlineData("last_state", HueStopAction.LastState)]
        [InlineData("scene", HueStopAction.Scene)]
        [InlineData("off", HueStopAction.Off)]
        [InlineData("do_nothing", HueStopAction.Hold)]
        [InlineData("unrecognized", HueStopAction.None)]
        public void OnlyTheActiveStopBehaviorOfTheSelectedAreaCounts(string action, HueStopAction expected)
        {
            var other = StopBehavior(Guid.Empty.ToString(), "off");
            var renamed = StopBehavior(TestArea, action);
            var where = (JArray)renamed["configuration"]["where"];
            where.AddFirst(new JObject { ["group"] = new JObject { ["rid"] = TestArea, ["rtype"] = "room" } });
            var disabled = StopBehavior(TestArea, "scene");
            disabled["enabled"] = false;
            var stopped = StopBehavior(TestArea, "off");
            stopped["status"] = "stopped";
            var unrelated = StopBehavior(TestArea, "off");
            unrelated["script_id"] = Guid.Empty.ToString();
            var malformed = StopBehavior(TestArea, "scene");
            malformed["configuration"]["where"][0]["group"]["rid"] = new JArray(TestArea);
            var instances = new JArray(null, 4, new JObject(), other, disabled, stopped, unrelated, malformed, renamed);
            Assert.Equal(expected, HueStopBehavior.Find(instances, TestArea));
            where.RemoveAt(1);
            Assert.Equal(HueStopAction.None, HueStopBehavior.Find(instances, TestArea));
        }

        [Fact]
        public void OptionalLookupIsAuthenticatedAndCannotSwallowCancellationOrIdentityErrors()
        {
            using var stop = new CancellationTokenSource();
            var handler = new ScriptedHttp { Respond = _ => ScriptedHttp.Json("{}", HttpStatusCode.NotFound) };
            using var client = new BridgeClient(NativeOracle.Config().Bridge, handler);
            Assert.Equal(HueStopAction.Unavailable, client.StopActionFor(TestArea, stop.Token));
            Assert.True(handler.Authenticated.Single());
            Assert.Equal("/clip/v2/resource/behavior_instance", (string)handler.Requests.Single()["path"]);
            handler.Respond = _ => throw new BridgeIdentityException("test");
            Assert.Throws<BridgeIdentityException>(() => client.StopActionFor(TestArea, stop.Token));
            stop.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => client.StopActionFor(TestArea, stop.Token));
        }

        // The 2022 Frame reported four lights and a saved 366 mirek (2732 K).
        // After stop, the bridge recalls cool white at 0.85 s. A snapshot
        // retry at 1.1 s used to undo the correct result on all four lamps.
        [Theory]
        [InlineData("art", RestoreMode.Automatic, "scene", true)]
        [InlineData("stop", RestoreMode.Automatic, "last_state", true)]
        [InlineData("standby", RestoreMode.Automatic, "scene", true)]
        [InlineData("drop", RestoreMode.Automatic, "scene", true)]
        [InlineData("art", RestoreMode.Hue, null, true)]
        [InlineData("stop", RestoreMode.Overscan, "scene", false)]
        [InlineData("art", RestoreMode.Automatic, null, false)]
        public void FourBulbsHaveExactlyOneControllerAfterRelease(string end, string mode, string rule, bool delegated)
        {
            var cfg = NativeOracle.Config();
            cfg.Bridge.HttpsPort = 12345;
            cfg.Output.IdleAfterSeconds = 1;
            var clock = new VirtualClock();
            using var frames = new FrameMailbox();
            using var stop = new CancellationTokenSource();
            var transport = new RecordingDtls(clock);
            var area = (JObject)NativeOracle.Data["parsed"][0]["area"].DeepClone();
            var ids = area["light_services"].Take(4).Select(x => (string)x["rid"]).ToArray();
            area["light_services"] = new JArray(area["light_services"].Take(4));
            area["channels"] = new JArray(area["channels"].Take(4));
            area["status"] = "inactive";
            var lamps = ids.ToDictionary(id => id, _ => 366);
            var writes = new List<int>();
            var handler = new ScriptedHttp();
            int releases = 0, lookups = 0;
            handler.Respond = request =>
            {
                var path = request.RequestUri.AbsolutePath;
                var data = new JArray();
                if (path == "/api/config") return ScriptedHttp.Json(new JObject { ["bridgeid"] = cfg.Bridge.Id }.ToString());
                if (request.Method.Method == "GET")
                {
                    if (path.EndsWith("/light"))
                        foreach (var id in ids.Reverse()) data.Add(White(id, lamps[id]));
                    else if (path.EndsWith("/behavior_instance"))
                    {
                        lookups++;
                        if (rule != null) data.Add(StopBehavior(cfg.Area.Id, rule));
                    }
                    else if (path.Contains("/entertainment_configuration")) data.Add(area.DeepClone());
                }
                else
                {
                    var body = (JObject)handler.Requests.Last()["body"];
                    if ((string)body["action"] == "stop")
                    {
                        releases++;
                        if (rule != null || mode == RestoreMode.Hue)
                            clock.At(clock.Now + .85, () => { foreach (var id in ids) lamps[id] = 200; });
                    }
                    else if (path.Contains("/light/") && body["on"] != null)
                    {
                        var id = request.RequestUri.Segments.Last();
                        lamps[id] = (int)body["color_temperature"]["mirek"];
                        writes.Add(lamps[id]);
                    }
                }
                return ScriptedHttp.Json(new JObject { ["data"] = data }.ToString());
            };
            var sync = new NativeSyncService(cfg, frames, _ => { }, clock: clock,
                makeBridge: (settings, _) => new BridgeClient(settings, handler, clock: clock), connect: (_, _) => transport);
            if (end == "art") sync.SetArtModePolicy(ArtMode.Tv);
            transport.AfterSend = () =>
            {
                // The TV preference can be changed in the middle of this session.
                sync.SetAfterSync(mode);
                if (end == "drop") throw new BridgeConnectionException("Synthetic stream loss");
                if (end == "art") sync.ObserveArtMode(ArtMode.Tv, true);
                else if (end == "standby") sync.ScreenChanged(false);
                else sync.SetEnabled(false);
            };
            frames.Publish(1, 1, Enumerable.Repeat((byte)80, 12).ToArray(), 0);
            clock.At(12, stop.Cancel);
            sync.Run(stop.Token);
            Assert.Equal(1, releases);
            Assert.Equal(mode == RestoreMode.Automatic ? 1 : 0, lookups);
            Assert.All(lamps.Values, k => Assert.Equal(delegated ? 200 : 366, k));
            Assert.DoesNotContain(handler.Requests, q => (string)q["method"] != "GET"
                && ((string)q["path"]).Contains("/behavior_instance"));
            if (delegated)
            {
                Assert.Empty(writes);
                var afterStop = handler.Requests.SkipWhile(r => (string)(r["body"] as JObject)?["action"] != "stop").Skip(1);
                Assert.All(afterStop, r => Assert.Equal("GET", (string)r["method"]));
                Assert.Contains("Hue app", sync.RestoreReport);
                Assert.Contains("4/4 read, before 2732 K, after 5000 K", sync.RestoreReport);
                Assert.DoesNotContain("retried", sync.RestoreReport);
            }
            else
            {
                Assert.Equal(rule == null ? 4 : 8, writes.Count);
                Assert.Contains("Overscan", sync.RestoreReport);
                Assert.Equal(rule != null, sync.RestoreReport.Contains("retried"));
            }
        }
    }
}

using System.Collections.Generic;
using System.Linq;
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
        public void LostConnectionRetainsOriginalSnapshotOnlyForAnAutomaticRetry(bool manualRestart)
        {
            using var rig = new Rig(6);
            rig.Bridge.FailFirstRestore = true;
            rig.Bridge.Snapshot = number =>
            {
                var states = NativeOracle.Data["states"].Take(3).Select(s => (JObject)s.DeepClone()).ToArray();
                states[1]["mirek"] = number == 1 ? 174 : 440;
                return states;
            };
            rig.OnFirstSend = () => throw new BridgeConnectionException("Synthetic drop");
            if (manualRestart)
            {
                rig.Clock.At(.7, () => rig.Sync.SetEnabled(false));
                rig.Clock.At(1.6, () => rig.Sync.SetEnabled(true));
            }
            rig.Run();
            Assert.Equal(2, rig.Bridge.Restored.Count);
            Assert.Equal(174, (int)rig.Bridge.Restored[0][1]["mirek"]);
            Assert.Equal(manualRestart ? 440 : 174, (int)rig.Bridge.Restored[1][1]["mirek"]);
            Assert.Contains("3 of 3", rig.Sync.RestoreReport);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void NeverTakeTheRoomWithAMissingOrStillStreamingLamp(bool streaming)
        {
            using var rig = new Rig(3);
            rig.Bridge.Snapshot = _ =>
            {
                var states = NativeOracle.Data["states"].Take(streaming ? 3 : 2).Select(s => (JObject)s.DeepClone()).ToArray();
                if (streaming) states[0]["streaming"] = true;
                return states;
            };
            rig.Run();
            Assert.True(rig.Bridge.Count("snapshot") > 0);
            Assert.Equal(0, rig.Bridge.Count("transition"));
            Assert.Equal(0, rig.Bridge.Count("start"));
            Assert.Empty(rig.Bridge.Restored);
        }
    }

    public partial class LightRestorationTests
    {
        [Theory]
        [InlineData("{\"id\":\"one\"}")]
        [InlineData("{\"id\":\"one\",\"on\":{\"on\":null}}")]
        [InlineData("{\"id\":\"other\",\"on\":{\"on\":true}}")]
        public void IncompleteOrUnrelatedResponsesNeverMeanLightsOff(string response)
        {
            var handler = new ScriptedHttp { Respond = _ => ScriptedHttp.Json("{\"data\":[" + response + "]}") };
            using var client = new BridgeClient(NativeOracle.Config().Bridge, handler);
            Assert.Empty(client.LightStates(new[] { "one" }, CancellationToken.None));
            Assert.Empty(client.LightStates(new[] { "one", "two" }, CancellationToken.None));
            Assert.Equal(4, handler.Requests.Count);
        }

        [Fact]
        public void APartialRendererLookupCannotSilentlyDropALamp()
        {
            var area = (JObject)NativeOracle.Data["parsed"][0]["area"].DeepClone();
            area.Remove("light_services");
            var resource = new JObject { ["id"] = (string)area["channels"][0]["members"][0]["service"]["rid"],
                ["renderer_reference"] = new JObject { ["rtype"] = "light", ["rid"] = "one" } };
            var handler = new ScriptedHttp { Respond = _ => ScriptedHttp.Json(new JObject { ["data"] = new JArray(resource) }.ToString()) };
            using var client = new BridgeClient(NativeOracle.Config().Bridge, handler);
            Assert.Throws<BridgeException>(() => client.LightIdsFor(area, CancellationToken.None));
        }

        private static JObject White(string id, int mirek)
        {
            return new JObject
            {
                ["id"] = id, ["mode"] = "normal",
                ["on"] = new JObject { ["on"] = true },
                ["dimming"] = new JObject { ["brightness"] = 66 },
                ["color_temperature"] = new JObject { ["mirek"] = mirek, ["mirek_valid"] = true }
            };
        }

        [Theory]
        [InlineData("stop")]
        [InlineData("drop")]
        [InlineData("art")]
        [InlineData("standby")]
        public void SessionRestoresCoolWhiteEvenIfTheBridgeAppliesALateWarmPreset(string end)
        {
            var cfg = NativeOracle.Config();
            cfg.Bridge.HttpsPort = 12345;
            cfg.Output.IdleAfterSeconds = 1;
            var clock = new VirtualClock();
            using var frames = new FrameMailbox();
            using var stop = new CancellationTokenSource();
            var transport = new RecordingDtls(clock);
            var area = (JObject)NativeOracle.Data["parsed"][0]["area"].DeepClone();
            area["status"] = "inactive";
            area["light_services"] = new JArray(new JObject { ["rid"] = "bulb", ["rtype"] = "light" });
            var lamp = White("bulb", 180);
            // Even a temperature-mode light can have XY coordinates present.
            lamp["color"] = Point(.32, .34)["color"];
            var history = new List<string>();
            var handler = new ScriptedHttp();
            handler.Respond = request =>
            {
                string path = request.RequestUri.AbsolutePath;
                var data = new JArray();
                if (path == "/api/config") return ScriptedHttp.Json(new JObject { ["bridgeid"] = cfg.Bridge.Id }.ToString());
                if (request.Method.Method == "GET")
                {
                    if (path.EndsWith("/light/bulb"))
                    {
                        history.Add("read " + (int)lamp["color_temperature"]["mirek"]);
                        data.Add(lamp.DeepClone());
                    }
                    else if (path.Contains("/entertainment_configuration")) data.Add(area.DeepClone());
                }
                else
                {
                    var body = (JObject)handler.Requests.Last()["body"];
                    if (body["action"] != null)
                    {
                        string action = (string)body["action"];
                        history.Add(action);
                        if (action == "stop") clock.At(clock.Now + .85, () => lamp = White("bulb", 450));
                    }
                    else if (body["on"] != null)
                    {
                        lamp = White("bulb", (int)body["color_temperature"]["mirek"]);
                        lamp["dimming"] = body["dimming"].DeepClone();
                        history.Add("write " + (int)lamp["color_temperature"]["mirek"]);
                    }
                    else history.Add("prepare");
                }
                return ScriptedHttp.Json(new JObject { ["data"] = data }.ToString());
            };
            var sync = new NativeSyncService(cfg, frames, _ => { }, clock: clock,
                makeBridge: (settings, _) => new BridgeClient(settings, handler, clock: clock),
                connect: (_, _) => transport);
            if (end == "art") sync.SetArtModePolicy(ArtMode.Tv);
            transport.AfterSend = () =>
            {
                history.Add("stream");
                if (end == "drop") throw new BridgeConnectionException("Synthetic stream loss");
                if (end == "art") sync.ObserveArtMode(ArtMode.Tv, true);
                else if (end == "standby") sync.ScreenChanged(false);
                else sync.SetEnabled(false);
            };
            frames.Publish(1, 1, Enumerable.Repeat((byte)80, 12).ToArray(), 0);
            clock.At(5, stop.Cancel);
            sync.Run(stop.Token);
            Assert.Equal(new[] { "read 180", "prepare", "start", "stream", "stop", "write 180",
                "read 450", "write 180", "read 180" }, history);
            Assert.Equal(66, (int)lamp["dimming"]["brightness"]);
            Assert.Equal("Last restore: Overscan, 1 of 1 matched, saved 5556 K, read 5556 K (retried)", sync.RestoreReport);
            Assert.DoesNotContain("bulb", sync.RestoreReport);
            Assert.Equal(end != "stop", sync.Control.Enabled);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void WarmWhiteAfterAnAcceptedPutOnlyRetriesTheAffectedLight(bool stillWarm)
        {
            var clock = new VirtualClock();
            var cool = White("cool", 180);
            var warm = White("cool", 450);
            var good = White("good", 321);
            var writes = new List<string>();
            int checks = 0;
            var handler = new ScriptedHttp { Respond = request =>
            {
                if (request.Method.Method == "PUT")
                {
                    writes.Add(request.RequestUri.Segments.Last());
                    return ScriptedHttp.Json("{\"errors\":[],\"data\":[]}");
                }
                checks++;
                Assert.True(clock.Now >= (checks == 1 ? 1.1 : 1.75));
                var data = checks == 1 ? new JArray(good, warm) : new JArray(stillWarm ? warm : cool);
                return ScriptedHttp.Json(new JObject { ["data"] = data }.ToString());
            } };
            using var client = new BridgeClient(NativeOracle.Config().Bridge, handler, clock: clock);
            var snapshot = new[] { BridgeClient.LightState(cool), BridgeClient.LightState(good) };
            var result = client.RestoreLightStates(snapshot, CancellationToken.None);
            Assert.Equal(stillWarm ? 1 : 2, result.Confirmed);
            Assert.Contains(stillWarm ? "saved 5556 K, read 2222 K" : "saved 5556 K, read 5556 K", result.Report(2));
            Assert.Contains("(retried)", result.Report(2));
            Assert.Equal(new[] { "cool", "good", "cool" }, writes);
            Assert.Equal(2, checks);
            var retry = handler.Requests.Last(r => (string)r["method"] == "PUT")["body"];
            Assert.Equal(180, (int)retry["color_temperature"]["mirek"]);
            Assert.Equal(400, (int)retry["dynamics"]["duration"]);
        }

        [Fact]
        public void DoNotRetryALightAlreadyInAnotherStream()
        {
            var actual = White("tv", 450);
            actual["mode"] = "streaming";
            var handler = new ScriptedHttp { Respond = _ =>
                ScriptedHttp.Json(new JObject { ["data"] = new JArray(actual) }.ToString()) };
            using var client = new BridgeClient(NativeOracle.Config().Bridge, handler, clock: new VirtualClock());
            var result = client.RestoreLightStates(new[] { BridgeClient.LightState(White("tv", 160)) }, CancellationToken.None);
            Assert.Equal(0, result.Confirmed);
            Assert.Contains("saved 6250 K, read in use", result.Report(1));
            Assert.Single(handler.Requests.Where(r => (string)r["method"] == "PUT"));
        }

        [Fact]
        public void DimmingAndTemperatureQuantizationDoNotCauseASecondWrite()
        {
            var saved = BridgeClient.LightState(White("one", 175));
            var reported = White("one", 176);
            reported["dimming"]["brightness"] = 66.4;
            Assert.True(LightRestoration.Matches(saved, BridgeClient.LightState(reported)));
            reported["dimming"]["brightness"] = 60;
            Assert.False(LightRestoration.Matches(saved, BridgeClient.LightState(reported)));
            reported["on"]["on"] = false;
            saved["on"] = false;
            Assert.True(LightRestoration.Matches(saved, BridgeClient.LightState(reported)));
        }

        private static JObject Point(double x, double y)
        { return new JObject { ["color"] = new JObject { ["xy"] = new JObject { ["x"] = x, ["y"] = y } } }; }

        [Fact]
        public void GradientRestoresAllPointsWithoutCapabilitiesOrConflictingWhite()
        {
            var lamp = White("strip", 450);
            lamp["gradient"] = new JObject
            {
                ["points"] = new JArray(Point(.2, .1), Point(.6, .3), Point(.3, .4)),
                ["mode"] = "interpolated_palette", ["points_capable"] = 5,
                ["mode_values"] = new JArray("interpolated_palette", "random_pixelated")
            };
            var saved = BridgeClient.LightState(lamp);
            var body = BridgeClient.RestoreBody(saved);
            Assert.Null(body["color_temperature"]);
            Assert.Null(body["color"]);
            Assert.Null(body["gradient"]["points_capable"]);
            Assert.Null(body["gradient"]["mode_values"]);
            Assert.Equal("interpolated_palette", (string)body["gradient"]["mode"]);
            Assert.True(JToken.DeepEquals(lamp["gradient"]["points"], body["gradient"]["points"]));
            Assert.True(LightRestoration.Matches(saved, BridgeClient.LightState(lamp)));
            Assert.False(LightRestoration.Matches(BridgeClient.LightState(White("strip", 450)), saved));
            lamp["gradient"]["points"][1] = Point(.3, .3);
            Assert.False(LightRestoration.Matches(saved, BridgeClient.LightState(lamp)));
            Assert.False(LightRestoration.Matches(saved, BridgeClient.LightState(White("strip", 450))));
            saved["on"] = false;
            Assert.Null(BridgeClient.RestoreBody(saved)["gradient"]);
        }

        [Fact]
        public void DisabledGradientDoesNotOverrideAColorOrWhitePreset()
        {
            var lamp = White("strip", 175);
            lamp["gradient"] = new JObject { ["points"] = new JArray(Point(.3, .3)) };
            Assert.Equal(175, (int)BridgeClient.RestoreBody(BridgeClient.LightState(lamp))["color_temperature"]["mirek"]);
            ((JArray)lamp["gradient"]["points"]).Add(new JObject { ["color"] = "malformed" });
            Assert.Null(BridgeClient.LightState(lamp)["gradient"]);
            lamp["color_temperature"]["mirek_valid"] = false;
            lamp["color"] = Point(.4, .3)["color"];
            var snapshot = BridgeClient.LightState(lamp);
            var body = BridgeClient.RestoreBody(snapshot);
            Assert.Null(body["color_temperature"]);
            Assert.True(JToken.DeepEquals(lamp["color"], body["color"]));
            Assert.False(LightRestoration.Matches(snapshot, BridgeClient.LightState(White("strip", 400))));
        }

        [Fact]
        public void CancelledCleanupWaitCannotRetry()
        {
            var clock = new VirtualClock();
            using var stop = new CancellationTokenSource();
            var handler = new ScriptedHttp();
            using var client = new BridgeClient(NativeOracle.Config().Bridge, handler, clock: clock);
            clock.At(.2, stop.Cancel);
            Assert.ThrowsAny<System.OperationCanceledException>(() =>
                client.RestoreLightStates(new[] { BridgeClient.LightState(White("one", 175)) }, stop.Token));
            Assert.Single(handler.Requests);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using Newtonsoft.Json.Linq;
using TizenHueSync.Core;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class BridgeTests
    {
        // The Python projection defines a default for an absent "on" field.
        // Production reads require explicit power before taking the room.
        private static JArray LampResources()
        {
            var lights = (JArray)NativeOracle.Data["lights"].DeepClone();
            lights.Single(l => (string)l["id"] == "minimal")["on"] = new JObject { ["on"] = false };
            return lights;
        }

        [Theory]
        [InlineData("bridge")]
        [InlineData("changed")]
        [InlineData("wrong-subject")]
        public void CertificateParsingMatchesPythonAndReadsSubjectNotIssuer(string name)
        {
            JToken expected = NativeOracle.Data["certificates"].Single(c => (string)c["name"] == name);
            byte[] der = NativeOracle.Certificate(name);
            Assert.Equal((string)expected["cn"], BridgeTrust.CommonName(der));
            Assert.Equal((string)expected["sha256"], BridgeTrust.Sha256(der));
            Assert.NotEqual("root-bridge", BridgeTrust.CommonName(der));
        }

        [Fact]
        public void TofuPersistsOnceAndEveryLaterConnectionMustMatch()
        {
            var saved = new List<string>();
            var trust = new BridgeTrust("001788FFFE000001", null, saved.Add);
            trust.Verify(NativeOracle.Certificate("bridge"));
            trust.Verify(NativeOracle.Certificate("bridge"));
            Assert.Single(saved);
            Assert.Equal((string)NativeOracle.Data["certificates"][0]["sha256"], saved[0]);
            Assert.Throws<BridgeIdentityException>(() => trust.Verify(NativeOracle.Certificate("changed")));
            Assert.Throws<BridgeIdentityException>(() => trust.Verify(NativeOracle.Certificate("wrong-subject")));
            Assert.Single(saved);
        }

        [Fact]
        public void MissingOrWrongSubjectAndMalformedCertificatesFailClosed()
        {
            var trust = new BridgeTrust("001788fffe000001", null, _ => Assert.True(false, "must not persist an untrusted certificate"));
            Assert.Throws<BridgeIdentityException>(() => trust.Verify(null));
            Assert.Throws<BridgeIdentityException>(() => trust.Verify(new byte[] { 0, 1, 2 }));
            Assert.Throws<BridgeIdentityException>(() => trust.Verify(NativeOracle.Certificate("wrong-subject")));
        }

        [Fact]
        public void FailedPinPersistenceDoesNotTrustTheCertificate()
        {
            var trust = new BridgeTrust("001788fffe000001", null, _ => throw new InvalidOperationException("test"));
            Assert.Throws<ConfigurationException>(() => trust.Verify(NativeOracle.Certificate("bridge")));
            Assert.Null(trust.Fingerprint);
        }

        [Fact]
        public void ChannelParsingMatchesPython()
        {
            foreach (JToken fixture in NativeOracle.Data["parsed"])
            {
                Channel[] actual = BridgeClient.ParseChannels((JObject)fixture["area"]);
                var result = new JArray(actual.Select(c => new JObject { ["id"] = c.ChannelId,
                    ["x"] = c.X, ["y"] = c.Y, ["z"] = c.Z, ["name"] = c.Name }));
                NativeOracle.EqualJson(fixture["channels"], result);
            }
        }

        [Fact]
        public void InvalidChannelIdsCannotReachTheEncoder()
        {
            foreach (string channels in new[] { "[]", "[{\"channel_id\":256}]", "[{\"channel_id\":-1}]",
                "[{\"channel_id\":1},{\"channel_id\":1}]" })
                Assert.Throws<BridgeException>(() => BridgeClient.ParseChannels(JObject.Parse("{\"channels\":" + channels + "}")));
        }

        [Fact]
        public void SnapshotAndRestoreRequestsMatchPythonIncludingOffAndWhiteLights()
        {
            var states = NativeOracle.Data["lights"].Select(l => BridgeClient.LightState((JObject)l)).ToArray();
            NativeOracle.EqualJson(NativeOracle.Data["states"], new JArray(states));
            var handler = new ScriptedHttp { Respond = request => ScriptedHttp.Json(
                new JObject { ["data"] = request.Method.Method == "GET" ? LampResources() : new JArray() }.ToString()) };
            using (var client = new BridgeClient(NativeOracle.Config().Bridge, handler, clock: new VirtualClock()))
                Assert.Equal(states.Length, client.RestoreLightStates(states, CancellationToken.None).Confirmed);
            NativeOracle.EqualJson(NativeOracle.Data["restore"], new JArray(handler.Requests.Where(r => (string)r["method"] == "PUT")));
            Assert.Single(handler.Requests.Where(r => (string)r["method"] == "GET"));
            Assert.All(handler.Authenticated, Assert.True);
        }

        [Fact]
        public void RestorationContinuesPastAnIndividualLightFailure()
        {
            var handler = new ScriptedHttp();
            handler.Respond = request => request.RequestUri.AbsolutePath.EndsWith("/off")
                ? ScriptedHttp.Json("{}", HttpStatusCode.NotFound) : ScriptedHttp.Json("{\"errors\":[],\"data\":[]}");
            var states = NativeOracle.Data["states"].Cast<JObject>().ToArray();
            using (var client = new BridgeClient(NativeOracle.Config().Bridge, handler, clock: new VirtualClock()))
                Assert.Equal(0, client.RestoreLightStates(states, CancellationToken.None).Confirmed);
            Assert.Equal(states.Length, handler.Requests.Count(r => (string)r["method"] == "PUT"));
        }

        [Fact]
        public void OneCollectionReadProducesTheExactPythonSnapshotWithoutUnrelatedLights()
        {
            var lights = new JArray(LampResources().Reverse());
            lights.Add(new JObject { ["id"] = "outside-the-area", ["on"] = new JObject { ["on"] = true } });
            var handler = new ScriptedHttp { Respond = request =>
            {
                Assert.Equal("/clip/v2/resource/light", request.RequestUri.AbsolutePath);
                Assert.False(request.Headers.ExpectContinue);
                return ScriptedHttp.Json(new JObject { ["errors"] = new JArray(), ["data"] = lights }.ToString());
            } };
            using (var bridge = new BridgeClient(NativeOracle.Config().Bridge, handler))
            {
                var ids = NativeOracle.Data["lights"].Select(light => (string)light["id"]).ToArray();
                NativeOracle.EqualJson(NativeOracle.Data["states"], new JArray(bridge.LightStates(ids, CancellationToken.None)));
            }
            Assert.Single(handler.Requests);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MissingCollectionOrPartialCollectionFallsBackWithoutLosingRestorationState(bool partial)
        {
            var lights = LampResources().Cast<JObject>().ToArray();
            var handler = new ScriptedHttp { Respond = request =>
            {
                string path = request.RequestUri.AbsolutePath;
                if (path == "/clip/v2/resource/light" && !partial)
                    return ScriptedHttp.Json("{}", HttpStatusCode.NotFound);
                JObject light = path == "/clip/v2/resource/light" ? lights[0]
                    : lights.Single(l => path.EndsWith("/" + (string)l["id"]));
                return ScriptedHttp.Json(new JObject { ["errors"] = new JArray(), ["data"] = new JArray(light) }.ToString());
            } };
            using (var bridge = new BridgeClient(NativeOracle.Config().Bridge, handler))
                NativeOracle.EqualJson(NativeOracle.Data["states"], new JArray(
                    bridge.LightStates(lights.Select(l => (string)l["id"]).ToArray(), CancellationToken.None)));
            Assert.Equal(lights.Length + (partial ? 0 : 1), handler.Requests.Count);
        }

        [Fact]
        public void LightResolutionUsesEntertainmentRendererReferencesWhenDirectListIsAbsent()
        {
            var area = (JObject)NativeOracle.Data["parsed"][0]["area"].DeepClone();
            area.Remove("light_services");
            var rids = area["channels"].SelectMany(c => c["members"]).Select(m => (string)m["service"]["rid"]).Distinct().ToArray();
            var resources = new JArray(rids.Select((id, i) => new JObject { ["id"] = id,
                ["renderer_reference"] = new JObject { ["rid"] = "lamp-" + i, ["rtype"] = "light" } }));
            var handler = new ScriptedHttp { Respond = _ => ScriptedHttp.Json(new JObject { ["errors"] = new JArray(), ["data"] = resources }.ToString()) };
            using (var client = new BridgeClient(NativeOracle.Config().Bridge, handler))
                Assert.Equal(Enumerable.Range(0, rids.Length).Select(i => "lamp-" + i), client.LightIdsFor(area, CancellationToken.None));
            Assert.Equal("/clip/v2/resource/entertainment", (string)handler.Requests.Single()["path"]);
        }

        [Fact]
        public void ConfigRequestHasNoApplicationKeyAndStreamRequestsUseParsedJson()
        {
            var cfg = NativeOracle.Config();
            var handler = new ScriptedHttp { Respond = request => ScriptedHttp.Json(request.RequestUri.AbsolutePath == "/api/config"
                ? "{\"bridgeid\":\"001788FFFE000001\"}" : "{ \"errors\": [ ], \"data\": [] }") };
            using (var client = new BridgeClient(cfg.Bridge, handler))
            {
                client.VerifyIdentity(CancellationToken.None);
                client.SetStreaming(cfg.Area.Id, true, CancellationToken.None);
                client.SetStreaming(cfg.Area.Id, false, CancellationToken.None);
            }
            Assert.Equal(new[] { false, true, true }, handler.Authenticated);
            Assert.Equal("start", (string)handler.Requests[1]["body"]["action"]);
            Assert.Equal("stop", (string)handler.Requests[2]["body"]["action"]);
        }

        [Theory]
        [InlineData("{ \"errors\" : [ { \"description\": \"bad request\" } ], \"data\": [] }")]
        [InlineData("[]")]
        [InlineData("{\"errors\":[],\"data\":{}}")]
        [InlineData("not json")]
        public void RejectsMalformedClipAndWhitespaceFormattedErrors(string response)
        {
            var cfg = NativeOracle.Config();
            var handler = new ScriptedHttp { Respond = _ => ScriptedHttp.Json(response) };
            using (var client = new BridgeClient(cfg.Bridge, handler))
                Assert.Throws<BridgeException>(() => client.SetStreaming(cfg.Area.Id, true, CancellationToken.None));
        }

        [Fact]
        public void HttpFailuresDoNotExposeResponseBodiesOrCredentials()
        {
            var cfg = NativeOracle.Config();
            var handler = new ScriptedHttp { Respond = _ => ScriptedHttp.Json(cfg.Bridge.ClientKey, HttpStatusCode.Forbidden) };
            using (var client = new BridgeClient(cfg.Bridge, handler))
            {
                var error = Assert.Throws<BridgeException>(() => client.SetStreaming(cfg.Area.Id, true, CancellationToken.None));
                Assert.DoesNotContain(cfg.Bridge.ClientKey, error.Message);
                Assert.DoesNotContain(cfg.Bridge.Username, error.Message);
            }
        }
    }
}

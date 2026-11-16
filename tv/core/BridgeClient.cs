using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TizenHueSync.Core
{
    public interface IBridgeClient : IDisposable
    {
        void VerifyIdentity(CancellationToken token);
        JArray Areas(CancellationToken token);
        JObject Area(string id, CancellationToken token);
        IReadOnlyList<string> LightIdsFor(JObject area, CancellationToken token);
        IReadOnlyList<JObject> LightStates(IReadOnlyList<string> ids, CancellationToken token);
        void SetTransitionTimeZero(IReadOnlyList<string> ids, CancellationToken token);
        void SetStreaming(string id, bool start, CancellationToken token);
        void RestoreLightStates(IReadOnlyList<JObject> states, CancellationToken token);
    }

    public sealed class BridgeClient : IBridgeClient
    {
        private readonly BridgeSettings _settings;
        private readonly HttpClient _http;
        private readonly Action<string> _log;
        private Exception _trustFailure;

        public BridgeClient(BridgeSettings settings, BridgeTrust trust, Action<string> log = null)
        {
            _settings = settings;
            _log = log ?? (_ => { });
            var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
            handler.ServerCertificateCustomValidationCallback = (request, cert, chain, errors) =>
            {
                try { trust.Verify(cert == null ? null : cert.RawData); return true; }
                catch (Exception ex) { _trustFailure = ex; return false; }
            };
            _http = CreateHttp(handler);
        }

        // Injectable HTTP for request/response oracle tests; production always
        // constructs the pinned handler above.
        internal BridgeClient(BridgeSettings settings, HttpMessageHandler handler, Action<string> log = null)
        {
            _settings = settings;
            _log = log ?? (_ => { });
            _http = CreateHttp(handler);
        }

        private HttpClient CreateHttp(HttpMessageHandler handler)
        {
            return new HttpClient(handler)
            {
                BaseAddress = new UriBuilder("https", _settings.Ip, _settings.HttpsPort).Uri,
                Timeout = TimeSpan.FromMilliseconds(_settings.HttpTimeoutMs),
                MaxResponseContentBufferSize = 1024 * 1024
            };
        }

        public void VerifyIdentity(CancellationToken token)
        {
            var config = Request(HttpMethod.Get, "/api/config", null, false, token) as JObject;
            if (!string.Equals((string)config?["bridgeid"], _settings.Id, StringComparison.OrdinalIgnoreCase))
                throw new BridgeIdentityException("The address belongs to a different Hue bridge.");
        }

        public JObject Area(string id, CancellationToken token)
        {
            var data = Clip(HttpMethod.Get, "entertainment_configuration/" + EscapeId(id), null, token);
            if (data.Count == 0 || !(data[0] is JObject area))
                throw new BridgeException("The entertainment area was not found.");
            return area;
        }

        public JArray Areas(CancellationToken token)
        { return Clip(HttpMethod.Get, "entertainment_configuration", null, token); }

        public void SetStreaming(string id, bool start, CancellationToken token)
        {
            Clip(HttpMethod.Put, "entertainment_configuration/" + EscapeId(id),
                new JObject { ["action"] = start ? "start" : "stop" }, token);
        }

        public IReadOnlyList<string> LightIdsFor(JObject area, CancellationToken token)
        {
            var ids = new List<string>();
            foreach (var service in area["light_services"] as JArray ?? new JArray())
                AddUnique(ids, (string)service["rid"]);
            if (ids.Count != 0) return ids;
            try
            {
                var renderers = new Dictionary<string, string>();
                foreach (var entry in Clip(HttpMethod.Get, "entertainment", null, token))
                    if ((string)entry["renderer_reference"]?["rtype"] == "light"
                        && entry["id"] != null && entry["renderer_reference"]?["rid"] != null)
                        renderers[(string)entry["id"]] = (string)entry["renderer_reference"]["rid"];
                foreach (var channel in area["channels"] as JArray ?? new JArray())
                    foreach (var member in channel["members"] as JArray ?? new JArray())
                    {
                        string rid = (string)member["service"]?["rid"];
                        if (rid != null && renderers.TryGetValue(rid, out string light)) AddUnique(ids, light);
                    }
            }
            catch (BridgeIdentityException) { throw; }
            catch (BridgeException) { _log("Could not resolve all of the area's light resources."); }
            return ids;
        }

        private static void AddUnique(List<string> ids, string id)
        {
            if (!string.IsNullOrEmpty(id) && !ids.Contains(id)) ids.Add(id);
        }

        public IReadOnlyList<JObject> LightStates(IReadOnlyList<string> ids, CancellationToken token)
        {
            var states = new List<JObject>();
            if (ids.Count == 0) return states;
            // One collection read avoids a round trip per lamp. Keep only the
            // area's IDs, in their original order; use exactly the same Python
            // LightState projection. Older/partial responses fall back per ID.
            var lights = new Dictionary<string, JObject>();
            if (ids.Count > 1)
                TryLight(() =>
                {
                    foreach (JToken entry in Clip(HttpMethod.Get, "light", null, token))
                        if (entry is JObject light && !string.IsNullOrEmpty((string)light["id"]))
                            lights[(string)light["id"]] = light;
                }, "Could not read the light collection; trying individual lights.");
            foreach (string id in ids)
            {
                if (lights.TryGetValue(id, out JObject cached)) { states.Add(LightState(cached)); continue; }
                TryLight(() =>
                {
                    JArray data = Clip(HttpMethod.Get, "light/" + EscapeId(id), null, token);
                    if (data.Count > 0 && data[0] is JObject light) states.Add(LightState(light));
                }, "Could not snapshot a light.");
            }
            return states;
        }

        public void SetTransitionTimeZero(IReadOnlyList<string> ids, CancellationToken token)
        {
            foreach (string id in ids)
                TryLight(() => Clip(HttpMethod.Put, "light/" + EscapeId(id),
                    new JObject { ["dynamics"] = new JObject { ["duration"] = 0 } }, token),
                    "Could not set a light's transition duration to zero.");
        }

        public void RestoreLightStates(IReadOnlyList<JObject> states, CancellationToken token)
        {
            foreach (JObject state in states)
            {
                string id = (string)state["id"];
                if (string.IsNullOrEmpty(id)) continue;
                TryLight(() => Clip(HttpMethod.Put, "light/" + EscapeId(id), RestoreBody(state), token),
                    "Could not restore a light.");
            }
        }

        private void TryLight(Action action, string failure)
        {
            try { action(); }
            catch (BridgeIdentityException) { throw; }
            catch (BridgeException) { _log(failure); }
        }

        public static JObject LightState(JObject light)
        {
            return new JObject
            {
                ["id"] = light["id"]?.DeepClone(),
                ["on"] = (bool?)light["on"]?["on"] ?? false,
                ["brightness"] = light["dimming"]?["brightness"]?.DeepClone(),
                ["mirek"] = (bool?)light["color_temperature"]?["mirek_valid"] == true
                    ? light["color_temperature"]?["mirek"]?.DeepClone() : null,
                ["xy"] = (light["color"]?["xy"] as JObject)?.DeepClone()
            };
        }

        public static JObject RestoreBody(JObject state, int durationMs = 400)
        {
            bool on = (bool?)state["on"] ?? false;
            var body = new JObject
            {
                ["on"] = new JObject { ["on"] = on },
                ["dynamics"] = new JObject { ["duration"] = durationMs }
            };
            // Dimming implicitly switches on an off light; omit colour as well.
            if (on)
            {
                if (Present(state["brightness"])) body["dimming"] = new JObject { ["brightness"] = state["brightness"].DeepClone() };
                if (Present(state["mirek"])) body["color_temperature"] = new JObject { ["mirek"] = state["mirek"].DeepClone() };
                else if (Present(state["xy"])) body["color"] = new JObject { ["xy"] = state["xy"].DeepClone() };
            }
            return body;
        }

        private static bool Present(JToken value) { return value != null && value.Type != JTokenType.Null; }
        private static string EscapeId(string id) { return Uri.EscapeDataString(id); }

        public static Channel[] ParseChannels(JObject area)
        {
            var names = new Dictionary<string, string>();
            foreach (var location in area["locations"]?["service_locations"] as JArray ?? new JArray())
            {
                string rid = (string)location["service"]?["rid"];
                if (!string.IsNullOrEmpty(rid)) names[rid] = (string)location["name"] ?? "";
            }
            var channels = new List<Channel>();
            foreach (var entry in area["channels"] as JArray ?? new JArray())
            {
                if (!Present(entry["channel_id"])) continue;
                int id = (int)entry["channel_id"];
                if (id < 0 || id > 255 || channels.Any(c => c.ChannelId == id))
                    throw new BridgeException("Invalid or duplicate entertainment channel ID.");
                string name = "", light = "";
                foreach (var member in entry["members"] as JArray ?? new JArray())
                {
                    string rid = (string)member["service"]?["rid"];
                    if (light.Length == 0 && rid != null) light = rid;
                    if (rid != null && names.TryGetValue(rid, out name)) break;
                }
                double x = (double?)entry["position"]?["x"] ?? 0,
                       y = (double?)entry["position"]?["y"] ?? 0,
                       z = (double?)entry["position"]?["z"] ?? 0;
                if (!SyncConfiguration.Finite(x) || !SyncConfiguration.Finite(y) || !SyncConfiguration.Finite(z))
                    throw new BridgeException("Invalid entertainment channel position.");
                channels.Add(new Channel(id, x, y, z, name ?? "", light));
            }
            if (channels.Count == 0 || channels.Count > HueStreamEncoder.MaxChannels)
                throw new BridgeException("An entertainment area needs between 1 and 20 usable channels.");
            return channels.ToArray();
        }

        public BridgeCredentials Pair(CancellationToken token)
        {
            // A generic device name deliberately carries no owner's host/TV name.
            JToken payload = Request(HttpMethod.Post, "/api", new JObject
            {
                ["devicetype"] = "tizenhuesync#tv", ["generateclientkey"] = true
            }, false, token);
            if (!(payload is JArray entries) || entries.Count == 0 || !(entries[0] is JObject entry))
                throw new BridgeException("The bridge returned an invalid pairing response.");
            if (entry["error"] is JObject error)
            {
                if (error["type"]?.Type == JTokenType.Integer && (int)error["type"] == 101)
                    throw new LinkButtonNotPressedException();
                throw new BridgeException("The bridge refused pairing. Try pressing its link button again.");
            }
            JObject success = entry["success"] as JObject;
            string username = success?["username"]?.Type == JTokenType.String ? (string)success["username"] : null;
            string key = success?["clientkey"]?.Type == JTokenType.String ? (string)success["clientkey"] : null;
            if (string.IsNullOrEmpty(username) || username.Length > 128 || username.Any(c => c < 33 || c > 126)
                || !SyncConfiguration.IsHex(key, 32))
                throw new BridgeException("The bridge did not return Entertainment credentials. Use an Entertainment-capable Hue Bridge.");
            return new BridgeCredentials(username, key);
        }

        private JArray Clip(HttpMethod method, string resource, JObject body, CancellationToken token)
        {
            var payload = Request(method, "/clip/v2/resource/" + resource, body, true, token) as JObject;
            if (payload == null) throw new BridgeException("Unexpected CLIP v2 response.");
            JToken errors = payload["errors"];
            if (Present(errors) && (!(errors is JArray list) || list.Count != 0))
                throw new BridgeException("The bridge rejected a CLIP v2 request.");
            if (!Present(payload["data"])) return new JArray();
            return payload["data"] as JArray ?? throw new BridgeException("Invalid CLIP v2 data.");
        }

        private JToken Request(HttpMethod method, string path, JObject body, bool authenticated, CancellationToken token)
        {
            // Never log raw requests/responses: a bridge error could echo the key.
            using (var request = new HttpRequestMessage(method, path))
            {
                request.Headers.Accept.ParseAdd("application/json");
                // CLIP bodies are tiny. Do not wait for an interim HTTP 100
                // response on runtimes whose handler enables that exchange.
                request.Headers.ExpectContinue = false;
                if (authenticated) request.Headers.Add("hue-application-key", _settings.Username);
                if (body != null) request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
                try
                {
                    using (var response = _http.SendAsync(request, token).GetAwaiter().GetResult())
                    {
                        if (!response.IsSuccessStatusCode)
                            throw new BridgeException("Bridge returned HTTP " + (int)response.StatusCode + ".");
                        string json = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                        using (var reader = new JsonTextReader(new System.IO.StringReader(json)) { MaxDepth = 32 })
                            return JToken.ReadFrom(reader);
                    }
                }
                catch (HttpRequestException)
                {
                    if (_trustFailure != null) throw _trustFailure;
                    throw new BridgeConnectionException("Could not reach the bridge over HTTPS.");
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                { throw new BridgeConnectionException("Bridge HTTPS request timed out."); }
                catch (JsonException) { throw new BridgeException("Bridge returned invalid JSON."); }
            }
        }

        public void Dispose() { _http.Dispose(); }
    }
}

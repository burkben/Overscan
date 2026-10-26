using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TizenHueSync.Core;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    static class NativeOracle
    {
        public static readonly JObject Data = JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "native.json")));
        public static byte[] Certificate(string name) { return File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", name + ".der")); }
        public static SyncConfiguration Config()
        {
            var json = (JObject)Data["defaults"].DeepClone();
            json["bridge"]["ip"] = "127.0.0.1";
            json["bridge"]["id"] = "001788fffe000001";
            json["bridge"]["username"] = "synthetic-test-user";
            json["bridge"]["clientkey"] = "0123456789abcdef0123456789abcdef";
            json["bridge"]["cert_sha256"] = new string('a', 64);
            json["area"]["id"] = (string)Data["parsed"][0]["area"]["id"];
            var config = SyncConfiguration.Parse(json.ToString());
            config.Tv.ResponseMode = ResponseModes.Current; // the Python oracle models Current
            return config;
        }
        public static byte[] Rgb(JToken zones)
        { return zones.SelectMany(rgb => rgb.Select(v => (byte)v)).ToArray(); }
        public static void EqualJson(JToken expected, JToken actual)
        { Assert.True(JToken.DeepEquals(expected, actual), "JSON differs from the Python oracle.\nExpected: " + expected + "\nActual: " + actual); }
    }

    sealed class ScriptedHttp : HttpMessageHandler
    {
        public readonly List<JObject> Requests = new List<JObject>();
        public readonly List<bool> Authenticated = new List<bool>();
        public Func<HttpRequestMessage, HttpResponseMessage> Respond = _ => Json("{\"errors\":[],\"data\":[]}");
        public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK)
        { return new HttpResponseMessage(status) { Content = new StringContent(json) }; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string body = request.Content == null ? null : await request.Content.ReadAsStringAsync();
            Requests.Add(new JObject { ["method"] = request.Method.Method, ["path"] = request.RequestUri.AbsolutePath,
                ["body"] = body == null ? null : JToken.Parse(body) });
            Authenticated.Add(request.Headers.Contains("hue-application-key"));
            return Respond(request);
        }
    }

    sealed class VirtualClock : ISyncClock
    {
        private readonly List<KeyValuePair<double, Action>> _events = new List<KeyValuePair<double, Action>>();
        public double Now { get; private set; }
        public void At(double at, Action action)
        { _events.Add(new KeyValuePair<double, Action>(at, action)); _events.Sort((a, b) => a.Key.CompareTo(b.Key)); }
        public void Advance(double target)
        {
            if (target > 120) throw new InvalidOperationException("Virtual test exceeded its time budget.");
            while (_events.Count > 0 && _events[0].Key <= target)
            {
                var next = _events[0]; _events.RemoveAt(0);
                Now = Math.Max(Now, next.Key); next.Value();
            }
            Now = Math.Max(Now, target);
        }
        public void WaitUntil(double deadline, CancellationToken token, WaitHandle wake = null)
        {
            token.ThrowIfCancellationRequested();
            if (wake != null && wake.WaitOne(0)) return;
            while (_events.Count > 0 && _events[0].Key <= deadline)
            {
                Advance(_events[0].Key);
                token.ThrowIfCancellationRequested();
                if (wake != null && wake.WaitOne(0)) return;
            }
            Advance(deadline);
            token.ThrowIfCancellationRequested();
        }
    }

    sealed class RecordingDtls : IDtlsSession
    {
        public readonly List<JObject> Sends = new List<JObject>();
        public readonly ISyncClock Clock;
        public Action AfterSend;
        public Action OnDispose;
        public bool Disposed;
        public int Polls;
        public RecordingDtls(ISyncClock clock) { Clock = clock; }
        public void Send(byte[] message)
        {
            Sends.Add(new JObject { ["at"] = Clock.Now, ["message"] = Convert.ToHexString(message).ToLowerInvariant() });
            AfterSend?.Invoke();
        }
        public void Poll() { Polls++; }
        public void Dispose() { Disposed = true; OnDispose?.Invoke(); }
    }
}

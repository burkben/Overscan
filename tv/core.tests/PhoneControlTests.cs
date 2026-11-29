using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json.Linq;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class PhoneControlTests
    {
        private sealed class Reply
        {
            public readonly int Status;
            public readonly string Headers, Body;
            public Reply(string response)
            {
                int split = response.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                Assert.True(split >= 0, "Expected a complete HTTP reply.");
                Headers = response.Substring(0, split); Body = response.Substring(split + 4);
                Status = int.Parse(Headers.Split(' ')[1]);
            }
            public JObject Json { get { return JObject.Parse(Body); } }
        }

        private sealed class Tv : IDisposable
        {
            public readonly SyncConfiguration Config = NativeOracle.Config();
            public readonly FrameMailbox Frames = new FrameMailbox();
            public readonly NativeSyncService Sync;
            public readonly PhoneControlServer Server;
            public string Persisted;
            public int Writes;
            public bool Available = true;
            public Tv()
            {
                Config.Output.Enabled = false;
                Persisted = Config.Serialize();
                Sync = new NativeSyncService(Config, Frames, value => Persisted = value.Serialize());
                Server = new PhoneControlServer(change =>
                {
                    if (change != null)
                    {
                        Writes++;
                        if (change.Brightness != null) Sync.SetBrightness(change.Brightness);
                        if (change.ColourMode != null) Sync.SetColourMode(change.ColourMode);
                        if (change.ResponseMode != null) Sync.SetResponseMode(change.ResponseMode);
                        if (change.Enabled.HasValue) Sync.SetEnabled(change.Enabled.Value);
                    }
                    return new PhoneControlState(Available, Sync.Control.Brightness, Sync.Control.Enabled,
                        Available ? "Ready" : "TV is asleep", Sync.SettingsWarning,
                        Sync.Control.ColourMode, Sync.Control.ResponseMode, Sync.Receiving);
                }, IPAddress.Loopback, 0);
                Server.Start();
            }
            public void Dispose() { Server.Dispose(); Frames.Dispose(); }
        }

        private static string Request(int port, string path = "/api/status", string body = null,
            string host = null, string origin = null, bool control = true)
        {
            string value = (body == null ? "GET " : "POST ") + path + " HTTP/1.1\r\nHost: "
                + (host ?? "127.0.0.1:" + port) + "\r\n";
            if (origin != null) value += "Origin: " + origin + "\r\n";
            if (body != null)
            {
                value += "Content-Type: application/json\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n";
                if (control) value += "X-Overscan-Control: 1\r\n";
            }
            return value + "\r\n" + body;
        }

        private static Reply Exchange(int port, string request)
        {
            using (var client = new TcpClient())
            {
                client.Connect(IPAddress.Loopback, port);
                using (NetworkStream stream = client.GetStream())
                {
                    stream.ReadTimeout = 5000; stream.WriteTimeout = 5000;
                    byte[] bytes = Encoding.UTF8.GetBytes(request);
                    stream.Write(bytes, 0, bytes.Length);
                    client.Client.Shutdown(SocketShutdown.Send);
                    var headers = new StringBuilder();
                    while (!headers.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                    {
                        int value = stream.ReadByte(); Assert.True(value >= 0, "Missing response headers.");
                        headers.Append((char)value); Assert.True(headers.Length < 16384);
                    }
                    string lengthLine = headers.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None)
                        .Single(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                    int length = int.Parse(lengthLine.Substring(lengthLine.IndexOf(':') + 1).Trim());
                    byte[] body = new byte[length]; int read = 0;
                    while (read < length)
                    {
                        int chunk = stream.Read(body, read, length - read); Assert.True(chunk > 0, "Missing response body.");
                        read += chunk;
                    }
                    return new Reply(headers + Encoding.UTF8.GetString(body));
                }
            }
        }

        [Fact]
        public void PageAndStatusExposeOnlyThePhoneControlAndSupportedLevels()
        {
            using (var tv = new Tv())
            {
                Reply page = Exchange(tv.Server.Port, Request(tv.Server.Port, "/"));
                Assert.Equal(200, page.Status); Assert.Contains("text/html", page.Headers);
                Assert.Contains("brightness", page.Body.ToLowerInvariant());
                Assert.Contains("Cache-Control: no-store", page.Headers);
                Assert.DoesNotContain("Access-Control-Allow-Origin", page.Headers);
                Reply status = Exchange(tv.Server.Port, Request(tv.Server.Port));
                Assert.Equal(200, status.Status);
                Assert.Equal(BrightnessLevels.All, status.Json["levels"].Select(level => (string)level["value"]));
                Assert.Equal(new[] { "average", "dominant" }, status.Json["colour_modes"].Select(mode => (string)mode["value"]));
                Assert.Equal(new[] { "current", "direct", "output-clocked", "fast" }, status.Json["response_modes"].Select(mode => (string)mode["value"]));
                Assert.False((bool)status.Json["receiving"]);
                Assert.Equal(BrightnessLevels.Standard, (string)status.Json["brightness"]);
                Assert.DoesNotContain(tv.Config.Bridge.Username, status.Body);
                Assert.DoesNotContain(tv.Config.Bridge.ClientKey, status.Body);
                Assert.Equal(0, tv.Writes);
            }
        }

        [Fact]
        public void PhoneChangesTheLiveNativeBrightnessAndItsPersistedSetting()
        {
            using (var tv = new Tv())
            {
                Reply updated = Exchange(tv.Server.Port, Request(tv.Server.Port, "/api/brightness",
                    "{\"brightness\":\"brightest\"}", origin: "http://127.0.0.1:" + tv.Server.Port));
                Assert.Equal(200, updated.Status);
                Assert.Equal("brightest", (string)updated.Json["brightness"]);
                Assert.Equal("", (string)updated.Json["warning"]);
                Assert.Equal("brightest", tv.Sync.Control.Brightness);
                Assert.Equal("brightest", SyncConfiguration.Parse(tv.Persisted).Tv.Brightness);
                Assert.False(tv.Sync.Control.Enabled);
                Assert.Equal("brightest", (string)Exchange(tv.Server.Port, Request(tv.Server.Port)).Json["brightness"]);
                Assert.Equal(1, tv.Writes);
            }
        }

        [Theory]
        [InlineData("{\"brightness\":\"unknown\"}")]
        [InlineData("{\"brightness\":\"BRIGHT\"}")]
        [InlineData("{\"brightness\":7}")]
        [InlineData("{\"brightness\":\"dim\",\"enabled\":true}")]
        [InlineData("{\"brightness\":\"dim\",\"brightness\":\"bright\"}")]
        [InlineData("{\"brightness\":\"dim\"}{}")]
        [InlineData("/*comment*/{\"brightness\":\"dim\"}")]
        [InlineData("{'brightness':'dim'}")]
        [InlineData("{\"brightness\":\"dim\",}")]
        public void InvalidBodiesCannotChangeTheNativeSetting(string body)
        {
            using (var tv = new Tv())
            {
                Assert.Equal(400, Exchange(tv.Server.Port, Request(tv.Server.Port, "/api/brightness", body)).Status);
                Assert.Equal(0, tv.Writes);
                Assert.Equal(BrightnessLevels.Standard, tv.Sync.Control.Brightness);
                Assert.Equal(200, Exchange(tv.Server.Port, Request(tv.Server.Port)).Status);
            }
        }

        [Fact]
        public void CrossOriginForeignHostAndMissingControlHeaderCannotMutate()
        {
            using (var tv = new Tv())
            {
                int port = tv.Server.Port;
                const string body = "{\"brightness\":\"dim\"}";
                Assert.Equal(403, Exchange(port, Request(port, "/api/brightness", body, origin: "https://example.com")).Status);
                Assert.Equal(403, Exchange(port, Request(port, "/api/brightness", body, host: "example.com:" + port)).Status);
                Assert.Equal(403, Exchange(port, Request(port, "/api/brightness", body, host: "127.0.0.2:" + port)).Status);
                Assert.Equal(403, Exchange(port, Request(port, "/api/brightness", body, control: false)).Status);
                Assert.Equal(0, tv.Writes);
                Assert.Equal(200, Exchange(port, Request(port, host: "localhost:" + port)).Status);
            }
        }

        [Fact]
        public void UnavailableStateRefusesMutationAndWarningsSurviveTheReply()
        {
            using (var tv = new Tv())
            {
                tv.Available = false;
                Reply unavailable = Exchange(tv.Server.Port, Request(tv.Server.Port, "/api/brightness", "{\"brightness\":\"dim\"}"));
                Assert.Equal(503, unavailable.Status); Assert.False((bool)unavailable.Json["available"]);
                Assert.Equal("TV is asleep", (string)unavailable.Json["message"]); Assert.Equal(0, tv.Writes);
            }
            using (var server = new PhoneControlServer(change => new PhoneControlState(true,
                change?.Brightness ?? "standard", true, "Ready", "The brightness could not be saved."), IPAddress.Loopback, 0))
            {
                server.Start();
                Reply warning = Exchange(server.Port, Request(server.Port, "/api/brightness", "{\"brightness\":\"dim\"}"));
                Assert.Equal(200, warning.Status); Assert.Equal("dim", (string)warning.Json["brightness"]);
                Assert.Equal("The brightness could not be saved.", (string)warning.Json["warning"]);
            }
        }

        [Fact]
        public void ColourResponseAndSyncControlsUseTheLiveNativeSettingsAndPersistThem()
        {
            using (var tv = new Tv())
            {
                foreach (string mode in new[] { ColourModes.Average, ColourModes.Dominant })
                {
                    Reply result = Exchange(tv.Server.Port, Request(tv.Server.Port, "/api/colour-mode", "{\"colour_mode\":\"" + mode + "\"}"));
                    Assert.Equal(200, result.Status); Assert.Equal(mode, (string)result.Json["colour_mode"]);
                    Assert.Equal(mode, tv.Sync.Control.ColourMode);
                    // Average already matches the initial configuration, which is persisted too.
                    Assert.Equal(mode, SyncConfiguration.Parse(tv.Persisted).Tv.ColourMode);
                }
                foreach (string mode in new[] { ResponseModes.Current, ResponseModes.Direct, ResponseModes.OutputClocked, ResponseModes.Fast })
                {
                    Reply result = Exchange(tv.Server.Port, Request(tv.Server.Port, "/api/response-mode", "{\"response_mode\":\"" + mode + "\"}"));
                    Assert.Equal(200, result.Status); Assert.Equal(mode, (string)result.Json["response_mode"]);
                    Assert.Equal(mode, tv.Sync.Control.ResponseMode);
                    Assert.Equal(mode, SyncConfiguration.Parse(tv.Persisted).Tv.ResponseMode);
                }
                foreach (bool enabled in new[] { true, false })
                {
                    Reply result = Exchange(tv.Server.Port, Request(tv.Server.Port, "/api/sync", "{\"enabled\":" + (enabled ? "true" : "false") + "}"));
                    Assert.Equal(200, result.Status); Assert.Equal(enabled, (bool)result.Json["enabled"]);
                    Assert.Equal(enabled, tv.Sync.Control.Enabled);
                    Assert.Equal(enabled, SyncConfiguration.Parse(tv.Persisted).Output.Enabled);
                    Assert.False((bool)result.Json["receiving"]);
                }
                Assert.Equal(BrightnessLevels.Standard, tv.Sync.Control.Brightness);
            }
        }

        [Theory]
        [InlineData("/api/colour-mode", "{\"colour_mode\":\"rainbow\"}")]
        [InlineData("/api/colour-mode", "{\"colour_mode\":\"Average\"}")]
        [InlineData("/api/colour-mode", "{\"colour_mode\":\"dominant\",\"enabled\":true}")]
        [InlineData("/api/response-mode", "{\"response_mode\":\"instant\"}")]
        [InlineData("/api/response-mode", "{\"response_mode\":null}")]
        [InlineData("/api/sync", "{\"enabled\":\"true\"}")]
        [InlineData("/api/sync", "{\"enabled\":1}")]
        [InlineData("/api/sync", "{\"enabled\":true,\"enabled\":false}")]
        [InlineData("/api/sync", "{\"brightness\":\"dim\"}")]
        public void InvalidExtendedControlsCannotChangeSettings(string path, string body)
        {
            using (var tv = new Tv())
            {
                string before = tv.Persisted;
                Assert.Equal(400, Exchange(tv.Server.Port, Request(tv.Server.Port, path, body)).Status);
                Assert.Equal(0, tv.Writes); Assert.Equal(before, tv.Persisted);
                Assert.Equal(200, Exchange(tv.Server.Port, Request(tv.Server.Port)).Status);
            }
        }

        [Theory]
        [InlineData("/api/colour-mode", "{\"colour_mode\":\"dominant\"}")]
        [InlineData("/api/response-mode", "{\"response_mode\":\"fast\"}")]
        [InlineData("/api/sync", "{\"enabled\":true}")]
        public void UnavailableTvRejectsExtendedControls(string path, string body)
        {
            using (var tv = new Tv())
            {
                tv.Available = false;
                Assert.Equal(503, Exchange(tv.Server.Port, Request(tv.Server.Port, path, body)).Status);
                Assert.Equal(0, tv.Writes);
            }
        }

        [Theory]
        [InlineData("Content-Length: 1\r\nContent-Length: 1\r\n", 400)]
        [InlineData("Content-Length: 1\r\nTransfer-Encoding: chunked\r\n", 400)]
        [InlineData("Content-Length: 257\r\n", 413)]
        [InlineData("Content-Length: -1\r\n", 400)]
        [InlineData("Content-Length: 20\r\n", 400)]
        [InlineData("", 411)]
        public void MalformedFramingIsBoundedAndDoesNotPoisonTheNextRequest(string framing, int expected)
        {
            using (var tv = new Tv())
            {
                string raw = "POST /api/brightness HTTP/1.1\r\nHost: 127.0.0.1:" + tv.Server.Port
                    + "\r\nContent-Type: application/json\r\nX-Overscan-Control: 1\r\n" + framing + "\r\n{";
                Assert.Equal(expected, Exchange(tv.Server.Port, raw).Status);
                Assert.Equal(0, tv.Writes);
                Assert.Equal(200, Exchange(tv.Server.Port, Request(tv.Server.Port)).Status);
            }
        }

        [Fact]
        public void OversizedHeadersAndAnIdleClientCannotBlockLaterRequests()
        {
            using (var tv = new Tv())
            {
                string oversized = "GET /api/status HTTP/1.1\r\nHost: 127.0.0.1:" + tv.Server.Port
                    + "\r\nX-Large: " + new string('a', 8192) + "\r\n\r\n";
                Assert.Equal(431, Exchange(tv.Server.Port, oversized).Status);
                using (var client = new TcpClient())
                {
                    client.Connect(IPAddress.Loopback, tv.Server.Port);
                    NetworkStream stream = client.GetStream(); stream.ReadTimeout = 5000;
                    byte[] partial = Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\n");
                    stream.Write(partial, 0, partial.Length);
                    using (var response = new StreamReader(stream, Encoding.ASCII))
                    {
                        string text = response.ReadToEnd();
                        Assert.True(text.Length == 0 || text.StartsWith("HTTP/1.1 408 ", StringComparison.Ordinal));
                    }
                }
                Assert.Equal(200, Exchange(tv.Server.Port, Request(tv.Server.Port)).Status);
                Assert.Equal(0, tv.Writes);
            }
        }

        [Fact]
        public void DisposeClosesAnIncompleteRequestAndReleasesTheListeningPort()
        {
            var server = new PhoneControlServer(_ => new PhoneControlState(false, "standard", false, "Off", ""), IPAddress.Loopback, 0);
            server.Start(); int port = server.Port;
            using (var client = new TcpClient())
            {
                client.Connect(IPAddress.Loopback, port);
                byte[] incomplete = Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost:");
                client.GetStream().Write(incomplete, 0, incomplete.Length);
                var watch = Stopwatch.StartNew();
                server.Dispose();
                Assert.True(watch.Elapsed.TotalSeconds < 2, "Shutdown must interrupt incomplete requests.");
            }
            using (var replacement = new PhoneControlServer(_ => new PhoneControlState(false, "standard", false, "Off", ""), IPAddress.Loopback, port))
            {
                replacement.Start();
                Assert.Equal(200, Exchange(port, Request(port)).Status);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using HueSyncProbe;
using Newtonsoft.Json.Linq;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    /// <summary>The TV's HTTP API over a real loopback socket.</summary>
    public class LocalApiTests : IDisposable
    {
        private string _stored;
        private double _now = 100;
        private readonly ApiAccess _access;
        private readonly List<bool> _syncCalls = new List<bool>();
        private string _refuse;
        private readonly List<string> _settingCalls = new List<string>();
        private Func<string, string, string> _setting;
        private Func<string> _status;
        private readonly LocalApi _api;

        public LocalApiTests()
        {
            _access = new ApiAccess(() => _stored, value => _stored = value, () => _now);
            _api = new LocalApi(0, _access, () => _status == null ? "{\"state\":\"off\"}" : _status(), enabled => { lock (_syncCalls) _syncCalls.Add(enabled); return _refuse; }, null,
                (path, body) => { _settingCalls.Add(path); return _setting?.Invoke(path, body); });
            Assert.False(_api.Listening);
            // As when Home automation is open on the TV.
            _access.OpenPairing();
            _api.Refresh();
            Assert.True(_api.Listening);
        }

        public void Dispose() { _api.Dispose(); }

        private string Send(string request)
        {
            // Longer than the server's 5 s request deadline, for tests where another client holds it first.
            using var client = new TcpClient("127.0.0.1", _api.Port) { ReceiveTimeout = 10000, SendTimeout = 10000 };
            var stream = client.GetStream();
            byte[] bytes = Encoding.UTF8.GetBytes(request);
            stream.Write(bytes, 0, bytes.Length);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private string Post(string path, string body = "", string authorization = null, string origin = null, string contentType = "application/json")
        {
            int length = Encoding.UTF8.GetByteCount(body);
            return Send("POST " + path + " HTTP/1.1\r\nHost: 127.0.0.1:" + _api.Port + "\r\nContent-Type: " + contentType + "\r\n"
                + (origin == null ? "" : "Origin: " + origin + "\r\n")
                + (authorization == null ? "" : "Authorization: " + authorization + "\r\n")
                + "Content-Length: " + length + "\r\n\r\n" + body);
        }

        private static string Body(string response)
        {
            return response.Substring(response.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4);
        }

        private static string Challenge(string response)
        {
            var match = Regex.Match(response, "^WWW-Authenticate: (.*)\r$", RegexOptions.Multiline);
            Assert.True(match.Success, response);
            return match.Groups[1].Value;
        }

        private string RegisterKey(string name, out string key)
        {
            string code = _access.OpenPairing();
            string response = Post("/register", "{\"code\":\"" + code + "\",\"name\":\"" + name + "\"}");
            Assert.StartsWith("HTTP/1.1 200 OK\r\n", response);
            var body = JObject.Parse(Body(response));
            key = (string)body["api_key"];
            return (string)body["username"];
        }

        /// <summary>What a Digest client does: send, take the challenge, send again signed.</summary>
        private string SignedPost(string path, string user, string key)
        {
            string first = Post(path);
            Assert.StartsWith("HTTP/1.1 401 Unauthorized\r\n", first);
            string nonce = DigestTestClient.Nonce(Challenge(first));
            return Post(path, authorization: DigestTestClient.Header(user, key, "POST", path, nonce));
        }

        private string SignedSetting(string path, string body, string user, string key, string origin = null, string contentType = "application/json")
        {
            string nonce = DigestTestClient.Nonce(Challenge(Post(path, body)));
            return Post(path, body, DigestTestClient.Header(user, key, "POST", path, nonce), origin, contentType);
        }

        [Theory]
        [InlineData("/", "text/html")]
        [InlineData("/app.js", "javascript")]
        [InlineData("/auth.js", "javascript")]
        [InlineData("/vendor/sha256.min.js", "javascript")]
        [InlineData("/manifest.webmanifest", "manifest+json")]
        [InlineData("/icon.png", "image/png")]
        public void PhoneAssetsAreServedThroughTheExistingOptInListener(string path, string type)
        {
            string response = Send("GET " + path + " HTTP/1.1\r\nHost: tv\r\n\r\n");
            Assert.StartsWith("HTTP/1.1 200 OK\r\n", response);
            Assert.Contains(type, response.Split(new[] { "\r\n\r\n" }, StringSplitOptions.None)[0]);
            Assert.NotEmpty(Body(response));
            if (path == "/") Assert.Contains("frame-ancestors 'none'", response);
            Assert.Empty(_settingCalls); Assert.Empty(_syncCalls);
            ClosePort(); Assert.False(_api.Listening);
        }

        [Theory]
        [InlineData("/intensity", "{\"intensity\":73}")]
        [InlineData("/brightness", "{\"brightness\":\"bright\"}")]
        [InlineData("/area", "{\"area_id\":\"00000000-0000-0000-0000-000000000099\"}")]
        [InlineData("/response-mode", "{\"response_mode\":\"direct\"}")]
        [InlineData("/colour-mode", "{\"colour_mode\":\"average\"}")]
        public void EveryPhoneSettingRequiresItsPairedDigestCredential(string path, string body)
        {
            string user = RegisterKey("Phone", out string key);
            Assert.StartsWith("HTTP/1.1 401 Unauthorized", Post(path, body));
            Assert.StartsWith("HTTP/1.1 401 Unauthorized", Post(path, body, "Bearer " + key));
            Assert.StartsWith("HTTP/1.1 401 Unauthorized", SignedSetting(path, body, user, key + "wrong"));
            Assert.Empty(_settingCalls);
            Assert.StartsWith("HTTP/1.1 200 OK", SignedSetting(path, body, user, key));
            Assert.Equal(new[] { path }, _settingCalls);
        }

        [Fact]
        public void SettingsAcceptSameOriginAndRefuseForeignOriginWithoutMutation()
        {
            string user = RegisterKey("Phone", out string key);
            string body = "{\"intensity\":73}";
            Assert.StartsWith("HTTP/1.1 403 Forbidden", SignedSetting("/intensity", body, user, key, "https://elsewhere.example"));
            Assert.Empty(_settingCalls);
            Assert.StartsWith("HTTP/1.1 200 OK", SignedSetting("/intensity", body, user, key, "http://127.0.0.1:" + _api.Port));
            Assert.Single(_settingCalls);
        }

        [Fact]
        public void SettingsRequireJsonAndSurfaceConflictAndValidationWithoutEndingTheListener()
        {
            string user = RegisterKey("Phone", out string key);
            string body = "{\"intensity\":73}";
            Assert.StartsWith("HTTP/1.1 415 Unsupported Media Type", SignedSetting("/intensity", body, user, key, contentType: "text/plain"));
            Assert.Empty(_settingCalls);
            _setting = (path, value) => "Finish setup on the TV first.";
            Assert.StartsWith("HTTP/1.1 409 Conflict", SignedSetting("/intensity", body, user, key));
            _setting = (path, value) => { throw new ConfigurationException("Invalid intensity."); };
            string failed = SignedSetting("/intensity", body, user, key);
            Assert.StartsWith("HTTP/1.1 400 Bad Request", failed);
            Assert.Equal("Invalid intensity.", (string)JObject.Parse(Body(failed))["error"]);
            Assert.StartsWith("HTTP/1.1 200 OK", Send("GET /status HTTP/1.1\r\nHost: tv\r\n\r\n"));
        }

        [Fact]
        public void PairedPhoneChoicesReachNativePersistenceAndStatusWithoutStartingAStream()
        {
            var config = NativeOracle.Config(); config.Output.Enabled = false;
            string persisted = config.Serialize();
            using var frames = new FrameMailbox();
            var sync = new NativeSyncService(config, frames, value => persisted = value.Serialize());
            _setting = (path, body) => { PhoneControls.Apply(sync, path, body); return null; };
            _status = () => PhoneControls.Snapshot(sync, true, "").ToString();
            string user = RegisterKey("Phone", out string key);
            for (int intensity = 0; intensity <= 100; intensity++)
            {
                Assert.StartsWith("HTTP/1.1 200 OK", SignedSetting("/intensity", "{\"intensity\":" + intensity + "}", user, key));
                Assert.Equal(intensity, BrightnessLevels.Intensity(sync.Control.Brightness));
                Assert.Equal(sync.Control.Brightness, SyncConfiguration.Parse(persisted).Tv.Brightness);
            }
            foreach (string brightness in BrightnessLevels.All)
            {
                Assert.StartsWith("HTTP/1.1 200 OK", SignedSetting("/brightness", "{\"brightness\":\"" + brightness + "\"}", user, key));
                Assert.Equal(brightness, SyncConfiguration.Parse(persisted).Tv.Brightness);
            }
            foreach (string mode in new[] { ColourModes.Average, ColourModes.Dominant })
            {
                Assert.StartsWith("HTTP/1.1 200 OK", SignedSetting("/colour-mode", "{\"colour_mode\":\"" + mode + "\"}", user, key));
                Assert.Equal(mode, SyncConfiguration.Parse(persisted).Tv.ColourMode);
            }
            foreach (string mode in new[] { ResponseModes.Current, ResponseModes.Direct, ResponseModes.OutputClocked, ResponseModes.Fast })
            {
                Assert.StartsWith("HTTP/1.1 200 OK", SignedSetting("/response-mode", "{\"response_mode\":\"" + mode + "\"}", user, key));
                Assert.Equal(mode, SyncConfiguration.Parse(persisted).Tv.ResponseMode);
            }
            string before = persisted;
            JObject status = JObject.Parse(Body(Send("GET /status HTTP/1.1\r\nHost: tv\r\n\r\n")));
            Assert.Equal(sync.Control.Brightness, (string)status["brightness"]);
            Assert.Equal(sync.Control.ColourMode, (string)status["colour_mode"]);
            Assert.Equal(sync.Control.ResponseMode, (string)status["response_mode"]);
            Assert.Equal(BrightnessLevels.Intensity(sync.Control.Brightness), (int)status["intensity"]);
            Assert.Equal(before, persisted); Assert.False(sync.Control.Enabled); Assert.Empty(_syncCalls);
        }

        [Theory]
        [InlineData("/intensity", "{\"intensity\":101}")]
        [InlineData("/intensity", "{\"intensity\":-1}")]
        [InlineData("/intensity", "{\"intensity\":3.5}")]
        [InlineData("/intensity", "{\"intensity\":\"73\"}")]
        [InlineData("/intensity", "{\"intensity\":73,\"enabled\":true}")]
        [InlineData("/brightness", "{\"brightness\":\"custom:73\"}")]
        [InlineData("/colour-mode", "{\"colour_mode\":\"unknown\"}")]
        [InlineData("/response-mode", "{\"response_mode\":\"unknown\"}")]
        [InlineData("/area", "{\"area_id\":\"bad\"}")]
        [InlineData("/area", "{\"area_id\":\"00000000-0000-0000-0000-000000000099\"}")]
        public void InvalidOrUnavailableNativeSettingsCannotChangeSavedChoices(string path, string body)
        {
            var config = NativeOracle.Config(); string original = config.Serialize(); int saves = 0;
            using var frames = new FrameMailbox();
            var sync = new NativeSyncService(config, frames, value => saves++);
            _setting = (route, json) => { PhoneControls.Apply(sync, route, json); return null; };
            string user = RegisterKey("Phone", out string key);
            Assert.StartsWith("HTTP/1.1 400 Bad Request", SignedSetting(path, body, user, key));
            Assert.Equal(0, saves); Assert.Equal(original, config.Serialize());
            Assert.StartsWith("HTTP/1.1 200 OK", Send("GET /status HTTP/1.1\r\nHost: tv\r\n\r\n"));
        }

        [Fact]
        public void GetStatusIsUnauthenticatedAndUnchanged()
        {
            string response = Send("GET /status HTTP/1.1\r\nHost: tv\r\n\r\n");
            Assert.StartsWith("HTTP/1.1 200 OK\r\n", response);
            Assert.Contains("Content-Type: application/json; charset=utf-8\r\n", response);
            Assert.Contains("Content-Length: 15\r\n", response);
            Assert.Contains("Connection: close\r\n", response);
            Assert.Equal("{\"state\":\"off\"}", Body(response));
            Assert.StartsWith("HTTP/1.1 200 OK", Send("GET /status?x=1 HTTP/1.0\r\n\r\n"));
        }

        [Fact]
        public void StatusAnswersOnlyGet()
        {
            foreach (string method in new[] { "HEAD", "POST" })
            {
                string response = Send(method + " /status HTTP/1.1\r\n\r\n");
                Assert.StartsWith("HTTP/1.1 405 Method Not Allowed\r\n", response);
                Assert.Contains("Allow: GET\r\n", response);
            }
        }

        [Theory]
        [InlineData("GET /missing HTTP/1.1", "404 Not Found")]
        [InlineData("HEAD /status HTTP/1.1", "405 Method Not Allowed")]
        [InlineData("POST /status HTTP/1.1", "405 Method Not Allowed")]
        [InlineData("GET /register HTTP/1.1", "405 Method Not Allowed")]
        [InlineData("GET /start HTTP/1.1", "405 Method Not Allowed")]
        [InlineData("PUT /stop HTTP/1.1", "405 Method Not Allowed")]
        [InlineData("GET /status", "400 Bad Request")]
        [InlineData("garbage", "400 Bad Request")]
        public void UnknownPathsMethodsAndRequestsAreRefused(string line, string status)
        {
            Assert.StartsWith("HTTP/1.1 " + status + "\r\n", Send(line + "\r\n\r\n"));
            Assert.Empty(_syncCalls);
        }

        [Fact]
        public void TheCodeShownOnTheTvBuysOneApiKey()
        {
            string code = _access.OpenPairing();
            string response = Post("/register", "{\"code\":\"" + code.ToLowerInvariant() + "\",\"name\":\"Home Assistant\"}");
            Assert.StartsWith("HTTP/1.1 200 OK\r\n", response);
            var body = JObject.Parse(Body(response));
            Assert.Equal("Home Assistant", (string)body["username"]);
            string key = (string)body["api_key"];
            Assert.Equal(43, key.Length);
            Assert.DoesNotContain(key, _stored);
            // Single use.
            Assert.StartsWith("HTTP/1.1 403 Forbidden\r\n", Post("/register", "{\"code\":\"" + code + "\",\"name\":\"Again\"}"));
        }

        [Theory]
        [InlineData("not json", "400 Bad Request")]
        [InlineData("{\"code\":\"ZZZZZZ\",\"name\":\"x\"}", "403 Forbidden")]
        [InlineData("{\"name\":\"x\"}", "403 Forbidden")]
        public void RegistrationNeedsJsonAndTheCurrentCode(string body, string status)
        {
            _access.OpenPairing();
            Assert.StartsWith("HTTP/1.1 " + status + "\r\n", Post("/register", body));
            Assert.Equal(0, _access.ClientCount);
        }

        [Fact]
        public void NoCodeIsAcceptedWhileThePageIsClosed()
        {
            RegisterKey("Home Assistant", out _);
            string code = _access.OpenPairing();
            _access.ClosePairing();
            _api.Refresh();
            Assert.StartsWith("HTTP/1.1 403 Forbidden\r\n", Post("/register", "{\"code\":\"" + code + "\",\"name\":\"x\"}"));
        }

        [Fact]
        public void NothingListensWithoutADeviceOrACode()
        {
            int port = _api.Port;
            _access.ClosePairing();
            _api.Refresh();
            Assert.False(_api.Listening);
            Assert.Equal("API: off; no device registered", _api.Report);
            Assert.ThrowsAny<SocketException>(() => new TcpClient("127.0.0.1", port).Dispose());
            // Opening Home automation again opens the same port.
            _access.OpenPairing();
            _api.Refresh();
            Assert.True(_api.Listening);
            Assert.Equal(port, _api.Port);
            Assert.StartsWith("HTTP/1.1 200 OK", Send("GET /status HTTP/1.1\r\n\r\n"));
        }

        [Fact]
        public void ARegisteredDeviceKeepsThePortOpenUntilItIsForgotten()
        {
            RegisterKey("Home Assistant", out _);
            _access.ClosePairing();
            _api.Refresh();
            Assert.True(_api.Listening);
            Assert.True(_access.ForgetAll());
            _api.Refresh();
            Assert.False(_api.Listening);
        }

        [Fact]
        public void ACodeThatRunsOutClosesThePortOnItsOwn()
        {
            // The menu ended without closing the page; nothing calls Refresh.
            _now += ApiAccess.DefaultLeaseSeconds + 1;
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (_api.Listening && waited.Elapsed < TimeSpan.FromSeconds(10)) System.Threading.Thread.Sleep(50);
            Assert.False(_api.Listening);
        }

        private void ClosePort()
        {
            _access.ClosePairing();
            _api.Refresh();
            Assert.False(_api.Listening);
        }

        [Fact]
        public void TheAcceptThreadEndsWhenThePortCloses()
        {
            var thread = _api.AcceptThread;
            Assert.True(thread.IsAlive);
            ClosePort();
            Assert.True(thread.Join(2000));
        }

        [Fact]
        public void TheAcceptThreadEndsWhenTheApiIsDisposed()
        {
            var thread = _api.AcceptThread;
            _api.Dispose();
            Assert.True(thread.Join(2000));
        }

        [Fact]
        public void ReopeningThePortLeavesOnlyTheNewThread()
        {
            var first = _api.AcceptThread;
            ClosePort();
            _access.OpenPairing();
            _api.Refresh();
            var second = _api.AcceptThread;
            Assert.NotSame(first, second);
            Assert.True(first.Join(2000));
            Assert.True(second.IsAlive);
        }

        [Fact]
        public void TheAcceptThreadEndsAfterTheRequestItIsServing()
        {
            var thread = _api.AcceptThread;
            // A client that connects and says nothing keeps the thread in Serve.
            using var silent = new TcpClient("127.0.0.1", _api.Port);
            System.Threading.Thread.Sleep(200);
            ClosePort();
            // Serve gives up after the 5 s request deadline; the thread then ends instead of accepting again.
            Assert.True(thread.Join(8000));
        }

        [Fact]
        public void ABadNameKeepsTheCode()
        {
            string code = _access.OpenPairing();
            Assert.StartsWith("HTTP/1.1 400 Bad Request\r\n", Post("/register", "{\"code\":\"" + code + "\",\"name\":\"a:b\"}"));
            Assert.Equal(code, _access.Code);
        }

        [Fact]
        public void ATakenNameGets400()
        {
            RegisterKey("Home Assistant", out _);
            string code = _access.OpenPairing();
            string response = Post("/register", "{\"code\":\"" + code + "\",\"name\":\"HOME ASSISTANT\"}");
            Assert.StartsWith("HTTP/1.1 400 Bad Request\r\n", response);
            Assert.Contains("already registered", (string)JObject.Parse(Body(response))["error"]);
            Assert.Equal(code, _access.Code);
            Assert.Equal(1, _access.ClientCount);
        }

        [Fact]
        public void StartAndStopAnswerWithADigestChallenge()
        {
            foreach (string path in new[] { "/start", "/stop" })
            {
                string response = Post(path);
                Assert.StartsWith("HTTP/1.1 401 Unauthorized\r\n", response);
                string challenge = Challenge(response);
                Assert.Matches("^Digest realm=\"Overscan\", qop=\"auth\", algorithm=SHA-256, nonce=\"[A-Za-z0-9_-]{24}\"$", challenge);
                Assert.Single(Regex.Matches(response, "WWW-Authenticate"));
            }
            Assert.Empty(_syncCalls);
        }

        [Fact]
        public void AKeySentAsBearerIsRefused()
        {
            RegisterKey("Home Assistant", out string key);
            Assert.StartsWith("HTTP/1.1 401 Unauthorized\r\n", Post("/start", authorization: "Bearer " + key));
            Assert.Empty(_syncCalls);
        }

        [Fact]
        public void ASignedRetryStartsAndStopsSync()
        {
            string user = RegisterKey("Home Assistant", out string key);
            string started = SignedPost("/start", user, key);
            Assert.StartsWith("HTTP/1.1 200 OK\r\n", started);
            Assert.Equal("{\"enabled\":true}", Body(started));
            Assert.Equal("{\"enabled\":false}", Body(SignedPost("/stop", user, key)));
            Assert.Equal(new[] { true, false }, _syncCalls);
        }

        [Fact]
        public void AReplayedRequestIsStale()
        {
            string user = RegisterKey("Home Assistant", out string key);
            string nonce = DigestTestClient.Nonce(Challenge(Post("/start")));
            string header = DigestTestClient.Header(user, key, "POST", "/start", nonce);
            Assert.StartsWith("HTTP/1.1 200 OK\r\n", Post("/start", authorization: header));
            string replay = Post("/start", authorization: header);
            Assert.StartsWith("HTTP/1.1 401 Unauthorized\r\n", replay);
            Assert.EndsWith(", stale=true", Challenge(replay));
            Assert.Single(_syncCalls);
        }

        [Fact]
        public void AWrongKeyGetsAFreshChallengeNotStale()
        {
            string user = RegisterKey("Home Assistant", out string key);
            string nonce = DigestTestClient.Nonce(Challenge(Post("/start")));
            string response = Post("/start", authorization: DigestTestClient.Header(user, key + "x", "POST", "/start", nonce));
            Assert.StartsWith("HTTP/1.1 401 Unauthorized\r\n", response);
            Assert.DoesNotContain("stale", Challenge(response));
            Assert.Empty(_syncCalls);
        }

        [Fact]
        public void TheServiceCanRefuseWithAReason()
        {
            string user = RegisterKey("Home Assistant", out string key);
            _refuse = "choose a room in Overscan on the TV first";
            string response = SignedPost("/start", user, key);
            Assert.StartsWith("HTTP/1.1 409 Conflict\r\n", response);
            Assert.Equal("choose a room in Overscan on the TV first", (string)JObject.Parse(Body(response))["error"]);
        }

        [Theory]
        [InlineData("Home Assistant")]
        [InlineData("ha-living_room.2")]
        public void DotNetsOwnDigestClientStartsAndStopsSync(string name)
        {
            // An independent client: .NET's managed SHA-256 Digest, the same on
            // every platform. (Windows curl hands Digest to SSPI, which has no SHA-256.)
            string user = RegisterKey(name, out string key);
            var uri = new Uri("http://127.0.0.1:" + _api.Port + "/");
            Assert.Equal(System.Net.HttpStatusCode.OK, PostWithDotNet(new Uri(uri, "start"), user, key));
            Assert.Equal(System.Net.HttpStatusCode.OK, PostWithDotNet(new Uri(uri, "stop"), user, key));
            Assert.Equal(new[] { true, false }, _syncCalls);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, PostWithDotNet(new Uri(uri, "start"), user, key + "x"));
            Assert.Equal(2, _syncCalls.Count);
        }

        private static System.Net.HttpStatusCode PostWithDotNet(Uri uri, string user, string key)
        {
            var credentials = new System.Net.CredentialCache { { uri, "Digest", new System.Net.NetworkCredential(user, key) } };
            using var handler = new System.Net.Http.SocketsHttpHandler { Credentials = credentials, UseProxy = false };
            using var http = new System.Net.Http.HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            using var response = http.PostAsync(uri, new System.Net.Http.StringContent("")).GetAwaiter().GetResult();
            return response.StatusCode;
        }

        [Fact]
        public void OversizedAndChunkedBodiesAreRefused()
        {
            Assert.StartsWith("HTTP/1.1 413 Payload Too Large\r\n",
                Send("POST /register HTTP/1.1\r\nContent-Length: 999999\r\n\r\n"));
            Assert.StartsWith("HTTP/1.1 400 Bad Request\r\n",
                Send("POST /register HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n0\r\n\r\n"));
        }

        [Fact]
        public void ABodySplitAcrossReadsIsAssembled()
        {
            string code = _access.OpenPairing();
            string body = "{\"code\":\"" + code + "\",\"name\":\"Split\"}";
            using var client = new TcpClient("127.0.0.1", _api.Port) { ReceiveTimeout = 5000 };
            var stream = client.GetStream();
            byte[] head = Encoding.ASCII.GetBytes("POST /register HTTP/1.1\r\nContent-Length: " + body.Length + "\r\n\r\n" + body.Substring(0, 5));
            stream.Write(head, 0, head.Length);
            stream.Flush();
            System.Threading.Thread.Sleep(100);
            byte[] rest = Encoding.ASCII.GetBytes(body.Substring(5));
            stream.Write(rest, 0, rest.Length);
            using var reader = new StreamReader(stream);
            Assert.StartsWith("HTTP/1.1 200 OK", reader.ReadToEnd());
            Assert.Equal(1, _access.ClientCount);
        }

        [Fact]
        public void ASilentClientHoldsTheNextRequestForAtMostFiveSeconds()
        {
            using var silent = new TcpClient("127.0.0.1", _api.Port);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            Assert.StartsWith("HTTP/1.1 200 OK", Send("GET /status HTTP/1.1\r\n\r\n"));
            Assert.InRange(timer.Elapsed.TotalSeconds, 4, 8);
        }

        [Fact]
        public void AClientSendingAByteAtATimeIsCutOffAfterFiveSeconds()
        {
            using var slow = new TcpClient("127.0.0.1", _api.Port);
            var stream = slow.GetStream();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var trickle = new System.Threading.Thread(() =>
            {
                // A byte every 300 ms; the headers never end.
                byte[] start = Encoding.ASCII.GetBytes("GET /status HTTP/1.1\r\nX-Slow: ");
                try
                {
                    stream.Write(start, 0, start.Length);
                    while (timer.Elapsed < TimeSpan.FromSeconds(15)) { stream.WriteByte((byte)'a'); System.Threading.Thread.Sleep(300); }
                }
                catch (Exception) { /* the server closed the connection */ }
            }) { IsBackground = true };
            trickle.Start();
            stream.ReadTimeout = 15000;
            try { Assert.Equal(0, stream.Read(new byte[16], 0, 16)); }
            catch (IOException) { /* reset instead of a clean close */ }
            double seconds = timer.Elapsed.TotalSeconds;
            Assert.InRange(seconds, 4.5, 8);
            Assert.StartsWith("HTTP/1.1 200 OK", Send("GET /status HTTP/1.1\r\n\r\n"));
        }

        [Fact]
        public void TheReportCountsDevicesWithoutAddresses()
        {
            Assert.Equal("API: port " + _api.Port + ", 0 devices registered", _api.Report);
            RegisterKey("Home Assistant", out _);
            Send("GET /status HTTP/1.1\r\n\r\n");
            Assert.Equal("API: port " + _api.Port + ", 1 device registered", _api.Report);
            Assert.DoesNotContain("127.0.0.1", _api.Report);
        }

        [Fact]
        public void ABindFailureIsReportedNotThrown()
        {
            var log = new List<string>();
            var blocker = new TcpListener(System.Net.IPAddress.Any, 0) { ExclusiveAddressUse = true };
            blocker.Start();
            try
            {
                int port = ((System.Net.IPEndPoint)blocker.LocalEndpoint).Port;
                using var api = new LocalApi(port, _access, () => "{}", _ => null, log.Add);
                api.Refresh();
                if (api.Listening) return; // Some hosts allow the shared bind; the TV report is what matters.
                Assert.StartsWith("API: could not listen on port " + port + " (", api.Report);
                Assert.Contains(log, line => line.StartsWith("API: could not listen", StringComparison.Ordinal));
            }
            finally { blocker.Stop(); }
        }

        [Theory]
        [InlineData(null, "null")]
        [InlineData("Living room", "\"Living room\"")]
        [InlineData("A \"quoted\" \\ room\n\u0001", "\"A \\\"quoted\\\" \\\\ room\\n\\u0001\"")]
        public void JsonStringsAreEscaped(string value, string expected)
        {
            Assert.Equal(expected, LocalApi.Json(value));
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TizenHueSync.Core;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    /// <summary>Real HTTPS plus independent OpenSSL DTLS from hue/tests/mock_bridge.py.</summary>
    public class BridgeIntegrationTests
    {
        sealed class MockProcess : IDisposable
        {
            private readonly Process _process;
            private readonly Task<string> _errors;
            public SyncConfiguration Config { get; }

            public MockProcess(bool hueScene = false)
            {
                var root = new DirectoryInfo(AppContext.BaseDirectory);
                while (root != null && !File.Exists(Path.Combine(root.FullName, "hue", "tests", "mock_bridge.py"))) root = root.Parent;
                if (root == null) throw new InvalidOperationException("Run integration tests from a repository checkout.");
                var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("HUESYNC_PYTHON") ?? "python3")
                {
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    UseShellExecute = false, WorkingDirectory = root.FullName
                };
                start.ArgumentList.Add(Path.Combine(root.FullName, "tv", "core.tests", "mock_bridge_process.py"));
                if (hueScene) start.ArgumentList.Add("--hue-scene");
                _process = Process.Start(start);
                _errors = _process.StandardError.ReadToEndAsync();
                try { Config = SyncConfiguration.Parse(Read()); }
                catch { Dispose(); throw; }
            }

            private string Read()
            {
                Task<string> pending = _process.StandardOutput.ReadLineAsync();
                if (!pending.Wait(TimeSpan.FromSeconds(20)) || pending.Result == null)
                    throw new InvalidOperationException("Python mock bridge did not respond. Check Python cryptography and OpenSSL availability.");
                return pending.Result;
            }

            public JObject State()
            {
                _process.StandardInput.WriteLine("{\"command\":\"state\"}");
                _process.StandardInput.Flush();
                return JObject.Parse(Read());
            }

            public void Dispose()
            {
                if (!_process.HasExited)
                {
                    try { _process.StandardInput.WriteLine("{\"command\":\"quit\"}"); _process.StandardInput.Flush(); } catch (IOException) { }
                    if (!_process.WaitForExit(5000)) { _process.Kill(entireProcessTree: true); _process.WaitForExit(); }
                }
                _process.Dispose();
            }
        }

        [Fact]
        public void FirstRunPairingUsesRealPinnedHttpsAndThePythonLinkButtonOracle()
        {
            using var mock = new MockProcess();
            var settings = mock.Config.Bridge;
            string expectedUser = settings.Username, expectedKey = settings.ClientKey;
            settings.Username = settings.ClientKey = settings.CertificateSha256 = null;
            int savedPins = 0;
            var network = new HuePairingNetwork();
            Action<string> savePin = pin => { savedPins++; settings.CertificateSha256 = pin; };
            Assert.Throws<LinkButtonNotPressedException>(() => network.Pair(settings, savePin, CancellationToken.None));
            Assert.Throws<LinkButtonNotPressedException>(() => network.Pair(settings, savePin, CancellationToken.None));
            BridgeCredentials credentials = network.Pair(settings, savePin, CancellationToken.None);
            Assert.Equal(expectedUser, credentials.Username);
            Assert.Equal(expectedKey, credentials.ClientKey.ToLowerInvariant());
            Assert.Equal(1, savedPins);
            settings.Username = credentials.Username; settings.ClientKey = credentials.ClientKey;
            Assert.Single(network.Areas(settings, CancellationToken.None));
            Assert.Equal(0, (int)mock.State()["started"]);
            Assert.Equal(3, mock.State()["requests"].Count(r => (string)r[0] == "POST" && (string)r[1] == "/api"));
        }

        [Fact]
        public void PairingCannotCreateAUserWhenCertificatePersistenceFails()
        {
            using var mock = new MockProcess();
            var settings = mock.Config.Bridge;
            settings.Username = settings.ClientKey = settings.CertificateSha256 = null;
            Assert.Throws<ConfigurationException>(() => new HuePairingNetwork().Pair(settings,
                _ => throw new IOException("synthetic storage failure"), CancellationToken.None));
            Assert.Empty((JArray)mock.State()["requests"]);
        }

        [Fact]
        public void PinnedHttpsStartsStreamsAndOpenSslReceivesTheExactPythonPacket()
        {
            using (var mock = new MockProcess())
            {
                var cfg = mock.Config;
                var trust = new BridgeTrust(cfg.Bridge.Id, cfg.Bridge.CertificateSha256, null);
                using (var bridge = new BridgeClient(cfg.Bridge, trust))
                {
                    bridge.VerifyIdentity(CancellationToken.None);
                    JObject area = bridge.Area(cfg.Area.Id, CancellationToken.None);
                    JArray areas = bridge.Areas(CancellationToken.None);
                    Assert.Contains(areas, a => (string)a["id"] == cfg.Area.Id);
                    Assert.Single(EntertainmentArea.FromBridge(areas));
                    Assert.NotEmpty(BridgeClient.ParseChannels(area));
                    bridge.SetStreaming(cfg.Area.Id, true, CancellationToken.None);
                    try
                    {
                        using (var dtls = DtlsClient.Connect(cfg.Bridge, CancellationToken.None))
                        {
                            string expected = (string)NativeOracle.Data["sender"][0]["sends"][0]["message"];
                            dtls.Send(Convert.FromHexString(expected));
                            dtls.Poll();
                            JObject state = AwaitState(mock, s => ((string)s["stream_hex"]).Length >= expected.Length);
                            Assert.Equal(expected, (string)state["stream_hex"]);
                        }
                    }
                    finally { bridge.SetStreaming(cfg.Area.Id, false, CancellationToken.None); }
                }
                Assert.Equal(1, (int)mock.State()["stopped"]);
            }
        }

        [Fact]
        public void BadCertificatePinIsRefusedBeforeAnyHttpRequest()
        {
            using (var mock = new MockProcess())
            {
                var cfg = mock.Config;
                using (var bridge = new BridgeClient(cfg.Bridge, new BridgeTrust(cfg.Bridge.Id, new string('0', 64), null)))
                    Assert.Throws<BridgeIdentityException>(() => bridge.VerifyIdentity(CancellationToken.None));
                Assert.Empty((JArray)mock.State()["requests"]);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OpenSslReceivesCloseNotifyEvenAfterTheStreamingTokenIsCancelled(bool cancelled)
        {
            using (var mock = new MockProcess())
            using (var stop = new CancellationTokenSource())
            {
                var dtls = DtlsClient.Connect(mock.Config.Bridge, stop.Token);
                try
                {
                    dtls.Send(Convert.FromHexString((string)NativeOracle.Data["sender"][0]["sends"][0]["message"]));
                    AwaitState(mock, state => ((string)state["stream_hex"]).Length > 0);
                    if (cancelled) stop.Cancel();
                }
                finally { dtls.Dispose(); }
                var elapsed = Stopwatch.StartNew();
                while (!(bool)mock.State()["close_notify"] && elapsed.Elapsed.TotalSeconds < 1) Thread.Sleep(10);
                Assert.True((bool)mock.State()["close_notify"], "OpenSSL did not receive a DTLS close_notify.");
            }
        }

        [Fact]
        public void TofuOnRealTlsIsSavedAndUsedByTheNextClient()
        {
            using (var mock = new MockProcess())
            {
                var cfg = mock.Config;
                string saved = null;
                using (var bridge = new BridgeClient(cfg.Bridge, new BridgeTrust(cfg.Bridge.Id, null, pin => saved = pin)))
                    bridge.VerifyIdentity(CancellationToken.None);
                Assert.Equal(cfg.Bridge.CertificateSha256, saved);
                using (var bridge = new BridgeClient(cfg.Bridge, new BridgeTrust(cfg.Bridge.Id, saved, null)))
                    bridge.Area(cfg.Area.Id, CancellationToken.None);
            }
        }

        [Fact]
        public void WrongPskHandshakeHasABoundedFailure()
        {
            using (var mock = new MockProcess())
            {
                var settings = mock.Config.Bridge;
                settings.ClientKey = new string('0', 32);
                settings.HandshakeTimeoutMs = 500;
                var elapsed = Stopwatch.StartNew();
                Assert.Throws<DtlsException>(() => DtlsClient.Connect(settings, CancellationToken.None));
                Assert.InRange(elapsed.Elapsed.TotalSeconds, 0, 3);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void FullNativeSessionHandsOffToHueOrRestoresThePythonExpectedStateOnOff(bool hueScene)
        {
            using (var mock = new MockProcess(hueScene))
            using (var mailbox = new FrameMailbox())
            using (var stop = new CancellationTokenSource())
            {
                var cfg = mock.Config;
                var service = new NativeSyncService(cfg, mailbox, _ => { });
                byte[] rgb = Enumerable.Range(0, 50).SelectMany(i => new byte[] { (byte)(i * 5), 80, 150 }).ToArray();
                var capture = Task.Run(async () =>
                {
                    try
                    {
                        while (!stop.IsCancellationRequested)
                        {
                            mailbox.Publish(16, 9, rgb, MonotonicClock.Instance.Now);
                            await Task.Delay(74, stop.Token);
                        }
                    }
                    catch (OperationCanceledException) { }
                });
                var run = Task.Run(() => service.Run(stop.Token));
                try
                {
                    AwaitState(mock, state => ((string)state["stream_hex"]).Length > 0);
                    service.SetEnabled(false);
                    JObject state = AwaitState(mock, s => (int)s["stopped"] == 1 && service.State == "off");
                    Assert.Equal(1, (int)state["started"]);
                    Assert.True((bool)state["close_notify"]);
                    Assert.Equal(state["expected_restore"].Count(), state["transitions"].Count());
                    var requests = (JArray)state["requests"];
                    var lookup = Assert.Single(requests.Where(r => (string)r[1] == "/clip/v2/resource/behavior_instance"));
                    Assert.Equal("GET", (string)lookup[0]);
                    var afterStop = requests.SkipWhile(r => (string)(r[2] as JObject)?["action"] != "stop").Skip(1).ToList();
                    Assert.Same(lookup, afterStop.First());
                    if (hueScene)
                    {
                        Assert.Empty((JArray)state["light_writes"]);
                        Assert.All(afterStop, request => Assert.Equal("GET", (string)request[0]));
                        Assert.Contains("Hue app (scene)", service.RestoreReport);
                        Assert.Contains(" read,", service.RestoreReport);
                    }
                    else
                    {
                        NativeOracle.EqualJson(state["expected_restore"], state["light_writes"]);
                        Assert.Contains("Overscan (fallback)", service.RestoreReport);
                    }
                    int firstTransition = requests.Select((r, i) => new { r, i }).First(x =>
                        (string)x.r[0] == "PUT" && x.r[2]?["dynamics"] != null).i;
                    Assert.Single(requests.Take(firstTransition).Where(r =>
                        (string)r[0] == "GET" && (string)r[1] == "/clip/v2/resource/light"));
                }
                finally
                {
                    stop.Cancel(); mailbox.Wake();
                    Assert.True(Task.WaitAll(new[] { run, capture }, TimeSpan.FromSeconds(15)), "Native session did not stop.");
                }
            }
        }

        private static JObject AwaitState(MockProcess mock, Func<JObject, bool> predicate)
        {
            var elapsed = Stopwatch.StartNew();
            do
            {
                JObject state = mock.State();
                if (predicate(state)) return state;
                Thread.Sleep(50);
            } while (elapsed.Elapsed < TimeSpan.FromSeconds(15));
            throw new TimeoutException("The native client did not reach the expected mock bridge state.");
        }
    }
}

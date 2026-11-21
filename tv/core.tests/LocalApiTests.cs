using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using HueSyncProbe;
using Newtonsoft.Json.Linq;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    /// <summary>The TV's HTTP API over a real loopback socket.</summary>
    public class LocalApiTests : IDisposable
    {
        private readonly List<bool> _syncCalls = new List<bool>();
        private string _refuse;
        private readonly LocalApi _api;

        public LocalApiTests()
        {
            _api = new LocalApi(0, () => "{\"state\":\"off\"}", enabled => { lock (_syncCalls) _syncCalls.Add(enabled); return _refuse; }, null);
            Assert.True(_api.Listening);
        }

        public void Dispose() { _api.Dispose(); }

        private string Send(string request)
        {
            using var client = new TcpClient("127.0.0.1", _api.Port) { ReceiveTimeout = 5000, SendTimeout = 5000 };
            var stream = client.GetStream();
            byte[] bytes = Encoding.UTF8.GetBytes(request);
            stream.Write(bytes, 0, bytes.Length);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private string Post(string path, string body = "")
        {
            return Send("POST " + path + " HTTP/1.1\r\nHost: tv\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n\r\n" + body);
        }

        private static string Body(string response)
        {
            return response.Substring(response.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4);
        }

        [Fact]
        public void GetStatusReturnsTheServiceJson()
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

        [Fact]
        public void StartAndStopNeedNoAuthentication()
        {
            string started = Post("/start");
            Assert.StartsWith("HTTP/1.1 200 OK\r\n", started);
            Assert.Equal("{\"enabled\":true}", Body(started));
            Assert.Equal("{\"enabled\":false}", Body(Post("/stop")));
            Assert.Equal(new[] { true, false }, _syncCalls);
        }

        [Fact]
        public void TheServiceCanRefuseWithAReason()
        {
            _refuse = "choose a room in Overscan on the TV first";
            string response = Post("/start");
            Assert.StartsWith("HTTP/1.1 409 Conflict\r\n", response);
            Assert.Equal("choose a room in Overscan on the TV first", (string)JObject.Parse(Body(response))["error"]);
        }

        [Fact]
        public void AFailureToChangeSyncIsA409()
        {
            var api = new LocalApi(0, () => "{}", _ => throw new InvalidOperationException(), null);
            try
            {
                using var client = new TcpClient("127.0.0.1", api.Port) { ReceiveTimeout = 5000 };
                var stream = client.GetStream();
                byte[] bytes = Encoding.ASCII.GetBytes("POST /stop HTTP/1.1\r\nContent-Length: 0\r\n\r\n");
                stream.Write(bytes, 0, bytes.Length);
                string response = new StreamReader(stream).ReadToEnd();
                Assert.StartsWith("HTTP/1.1 409 Conflict\r\n", response);
                Assert.Contains("InvalidOperationException", response);
            }
            finally { api.Dispose(); }
        }

        [Theory]
        [InlineData("GET / HTTP/1.1", "404 Not Found")]
        [InlineData("POST /register HTTP/1.1", "404 Not Found")]
        [InlineData("HEAD /status HTTP/1.1", "405 Method Not Allowed")]
        [InlineData("POST /status HTTP/1.1", "405 Method Not Allowed")]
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
        public void OversizedAndChunkedBodiesAreRefused()
        {
            Assert.StartsWith("HTTP/1.1 413 Payload Too Large\r\n",
                Send("POST /start HTTP/1.1\r\nContent-Length: 999999\r\n\r\n"));
            Assert.StartsWith("HTTP/1.1 400 Bad Request\r\n",
                Send("POST /start HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n0\r\n\r\n"));
            Assert.Empty(_syncCalls);
        }

        [Fact]
        public void ABodySplitAcrossReadsIsReadBeforeReplying()
        {
            string body = "{\"ignored\":true}";
            using var client = new TcpClient("127.0.0.1", _api.Port) { ReceiveTimeout = 5000 };
            var stream = client.GetStream();
            byte[] head = Encoding.ASCII.GetBytes("POST /start HTTP/1.1\r\nContent-Length: " + body.Length + "\r\n\r\n" + body.Substring(0, 5));
            stream.Write(head, 0, head.Length);
            stream.Flush();
            System.Threading.Thread.Sleep(100);
            Assert.Empty(_syncCalls); // still waiting for the rest of the body
            byte[] rest = Encoding.ASCII.GetBytes(body.Substring(5));
            stream.Write(rest, 0, rest.Length);
            using var reader = new StreamReader(stream);
            Assert.StartsWith("HTTP/1.1 200 OK", reader.ReadToEnd());
            Assert.Equal(new[] { true }, _syncCalls);
        }

        [Fact]
        public void ASilentClientDoesNotBlockTheNextRequest()
        {
            using var silent = new TcpClient("127.0.0.1", _api.Port);
            Assert.StartsWith("HTTP/1.1 200 OK", Send("GET /status HTTP/1.1\r\n\r\n"));
        }

        [Fact]
        public void TheReportNamesThePortWithoutAddresses()
        {
            Assert.Equal("API: port " + _api.Port, _api.Report);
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
                using var api = new LocalApi(port, () => "{}", _ => null, log.Add);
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

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json;

namespace TizenHueSync.Core
{
    /// <summary>One validated setting or sync-power change from the phone.</summary>
    public sealed class PhoneControlChange
    {
        public string Brightness { get; }
        public string ColourMode { get; }
        public string ResponseMode { get; }
        public bool? Enabled { get; }
        public PhoneControlChange(string brightness = null, string colourMode = null, string responseMode = null, bool? enabled = null)
        {
            int fields = (brightness == null ? 0 : 1) + (colourMode == null ? 0 : 1)
                + (responseMode == null ? 0 : 1) + (enabled.HasValue ? 1 : 0);
            if (fields != 1 || brightness != null && !BrightnessLevels.IsValid(brightness)
                || colourMode != null && !ColourModes.IsValid(colourMode)
                || responseMode != null && !ResponseModes.IsValid(responseMode))
                throw new ArgumentException("Supply one supported phone control change.");
            Brightness = brightness; ColourMode = colourMode; ResponseMode = responseMode; Enabled = enabled;
        }
    }

    /// <summary>Credential-free state of the TV's phone controls.</summary>
    public sealed class PhoneControlState
    {
        [JsonProperty("available")] public bool Available { get; }
        [JsonProperty("brightness")] public string Brightness { get; }
        [JsonProperty("enabled")] public bool Enabled { get; }
        [JsonProperty("message")] public string Message { get; }
        [JsonProperty("warning")] public string Warning { get; }
        [JsonProperty("colour_mode")] public string ColourMode { get; }
        [JsonProperty("response_mode")] public string ResponseMode { get; }
        [JsonProperty("receiving")] public bool Receiving { get; }
        public PhoneControlState(bool available, string brightness, bool enabled, string message, string warning,
            string colourMode = ColourModes.Average, string responseMode = ResponseModes.Default,
            bool receiving = false)
        {
            Available = available; Brightness = brightness; Enabled = enabled; Message = message; Warning = warning;
            ColourMode = colourMode; ResponseMode = responseMode; Receiving = receiving;
        }
    }

    /// <summary>
    /// One bounded HTTP connection at a time for local-network picture and sync controls.
    /// The callback reads current state for null and applies one validated change otherwise.
    /// </summary>
    public sealed class PhoneControlServer : IDisposable
    {
        private const int HeaderLimit = 8192, BodyLimit = 256, ReadLimitMs = 3000;
        private readonly Func<PhoneControlChange, PhoneControlState> _control;
        private readonly TcpListener _listener;
        private readonly object _gate = new object();
        private readonly byte[] _page, _manifest, _icon;
        private Thread _thread;
        private TcpClient _client;
        private volatile bool _stopping;
        private int _port;
        public int Port { get { return _port; } }

        public PhoneControlServer(Func<PhoneControlChange, PhoneControlState> control, IPAddress address = null, int port = 9080)
        {
            _control = control ?? throw new ArgumentNullException(nameof(control));
            address = address ?? IPAddress.Any;
            if (address.AddressFamily != AddressFamily.InterNetwork) throw new ArgumentException("Use an IPv4 address.", nameof(address));
            if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            _listener = new TcpListener(address, port);
            _page = Resource("index.html") ?? throw new InvalidOperationException("The phone control page is missing.");
            _manifest = Resource("manifest.webmanifest");
            _icon = Resource("icon.png");
        }

        public void Start()
        {
            lock (_gate)
            {
                if (_stopping) throw new ObjectDisposedException(nameof(PhoneControlServer));
                if (_thread != null) throw new InvalidOperationException("The phone listener has already started.");
                _listener.Start(4);
                _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _thread = new Thread(Serve) { IsBackground = true, Name = "overscan-phone" };
                _thread.Start();
            }
        }

        public void Dispose()
        {
            Thread thread;
            lock (_gate)
            {
                _stopping = true;
                _listener.Stop();
                _client?.Close();
                thread = _thread;
            }
            if (thread != null && thread != Thread.CurrentThread) thread.Join();
        }

        private static byte[] Resource(string name)
        {
            using (Stream stream = typeof(PhoneControlServer).Assembly.GetManifestResourceStream("TizenHueSync.Phone." + name))
            {
                if (stream == null) return null;
                using (var bytes = new MemoryStream()) { stream.CopyTo(bytes); return bytes.ToArray(); }
            }
        }

        private void Serve()
        {
            while (!_stopping)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch (SocketException) when (_stopping) { break; }
                catch (ObjectDisposedException) when (_stopping) { break; }
                catch (InvalidOperationException) when (_stopping) { break; }
                lock (_gate)
                {
                    if (_stopping) { client.Close(); break; }
                    _client = client;
                }
                try
                {
                    using (client)
                    using (NetworkStream stream = client.GetStream())
                    {
                        stream.WriteTimeout = 2000;
                        var elapsed = Stopwatch.StartNew();
                        try { Handle(client, stream, elapsed); }
                        catch (RequestError error)
                        {
                            SendJson(stream, error.Status, new { message = error.Message });
                            FinishRejected(client, stream, elapsed);
                        }
                    }
                }
                catch (IOException) { }
                catch (SocketException) { }
                catch (ObjectDisposedException) when (_stopping) { }
                finally { lock (_gate) _client = null; }
            }
        }

        private sealed class RequestError : Exception
        {
            public int Status { get; }
            public RequestError(int status, string message) : base(message) { Status = status; }
        }

        private static int ReadByte(NetworkStream stream, Stopwatch elapsed)
        {
            int remaining = ReadLimitMs - (int)elapsed.ElapsedMilliseconds;
            if (remaining <= 0) throw new RequestError(408, "The request took too long.");
            stream.ReadTimeout = remaining;
            int value = stream.ReadByte();
            if (value < 0) throw new RequestError(400, "The request ended early.");
            return value;
        }

        private static void FinishRejected(TcpClient client, NetworkStream stream, Stopwatch elapsed)
        {
            // Send the complete response and FIN before discarding rejected input.
            // Closing with unread input directly can reset TCP and truncate that reply.
            client.Client.Shutdown(SocketShutdown.Send);
            long until = Math.Min(ReadLimitMs, elapsed.ElapsedMilliseconds + 250);
            var discard = new byte[1024];
            int remaining = HeaderLimit + BodyLimit;
            while (remaining > 0)
            {
                int wait = (int)(until - elapsed.ElapsedMilliseconds);
                if (wait <= 0) return;
                stream.ReadTimeout = wait;
                int read = stream.Read(discard, 0, Math.Min(discard.Length, remaining));
                if (read == 0) return;
                remaining -= read;
            }
        }

        private void Handle(TcpClient client, NetworkStream stream, Stopwatch elapsed)
        {
            var header = new byte[HeaderLimit];
            int count = 0;
            while (true)
            {
                if (count == header.Length) throw new RequestError(431, "The request headers are too large.");
                int value = ReadByte(stream, elapsed);
                if (value > 126 || value < 32 && value != 13 && value != 10 && value != 9)
                    throw new RequestError(400, "Invalid request headers.");
                header[count++] = (byte)value;
                if (count >= 4 && header[count - 4] == 13 && header[count - 3] == 10
                    && header[count - 2] == 13 && header[count - 1] == 10) break;
            }
            string[] lines = Encoding.ASCII.GetString(header, 0, count - 4).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] start = lines[0].Split(' ');
            if (start.Length != 3 || start[2] != "HTTP/1.1" || start[0].Length == 0 || !start[1].StartsWith("/", StringComparison.Ordinal))
                throw new RequestError(400, "Use an HTTP/1.1 request.");
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in lines.Skip(1))
            {
                int colon = line.IndexOf(':');
                if (colon < 1 || line.Take(colon).Any(c => !HeaderCharacter(c)) || line.Any(c => c == '\r' || c == '\n'))
                    throw new RequestError(400, "Invalid request header.");
                string key = line.Substring(0, colon);
                if (headers.ContainsKey(key)) throw new RequestError(400, "Duplicate request header.");
                headers.Add(key, line.Substring(colon + 1).Trim(' ', '\t'));
            }
            var local = (IPEndPoint)client.Client.LocalEndPoint;
            string expectedHost = local.Address + ":" + Port.ToString(CultureInfo.InvariantCulture);
            if (!headers.TryGetValue("Host", out string host)
                || host != expectedHost && !(IPAddress.IsLoopback(local.Address) && host == "localhost:" + Port.ToString(CultureInfo.InvariantCulture)))
                throw new RequestError(403, "Open this page using the TV's local IP address and port.");
            if (headers.TryGetValue("Origin", out string origin) && origin != "http://" + host)
                throw new RequestError(403, "This request came from another website.");
            if (headers.ContainsKey("Transfer-Encoding") || headers.ContainsKey("Content-Encoding") || headers.ContainsKey("Expect"))
                throw new RequestError(400, "Unsupported request framing.");
            int length = 0;
            bool hasLength = headers.TryGetValue("Content-Length", out string lengthText);
            if (hasLength && (lengthText.Length == 0 || lengthText.Any(c => c < '0' || c > '9')
                || !int.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out length)))
                throw new RequestError(400, "Invalid content length.");
            if (length > BodyLimit) throw new RequestError(413, "The request body is too large.");
            if (start[0] == "GET")
            {
                if (length != 0) throw new RequestError(400, "GET requests cannot contain a body.");
                if (start[1] == "/") Send(stream, 200, "text/html; charset=utf-8", _page);
                else if (start[1] == "/manifest.webmanifest" && _manifest != null) Send(stream, 200, "application/manifest+json", _manifest);
                else if (start[1] == "/icon.png" && _icon != null) Send(stream, 200, "image/png", _icon);
                else if (start[1] == "/api/status") SendState(stream, 200, _control(null));
                else throw new RequestError(404, "This page does not exist.");
                return;
            }
            if (start[0] != "POST") throw new RequestError(405, "This method is not supported.");
            string field = start[1] == "/api/brightness" ? "brightness" : start[1] == "/api/colour-mode" ? "colour_mode"
                : start[1] == "/api/response-mode" ? "response_mode" : start[1] == "/api/sync" ? "enabled" : null;
            if (field == null) throw new RequestError(404, "This control does not exist.");
            if (!headers.TryGetValue("X-Overscan-Control", out string control) || control != "1")
                throw new RequestError(403, "Use the Overscan phone control page.");
            if (!hasLength) throw new RequestError(411, "Content-Length is required.");
            if (!headers.TryGetValue("Content-Type", out string contentType)
                || !string.Equals(contentType.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
                throw new RequestError(415, "Send application/json.");
            var body = new byte[length];
            for (int i = 0; i < body.Length; i++) body[i] = (byte)ReadByte(stream, elapsed);
            PhoneControlChange change = ReadChange(body, field);
            PhoneControlState before = _control(null);
            if (!before.Available) { SendState(stream, 503, before); return; }
            PhoneControlState after = _control(change);
            SendState(stream, after.Available ? 200 : 503, after);
        }

        private static bool HeaderCharacter(char c)
        {
            return c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9'
                || "!#$%&'*+-.^_`|~".IndexOf(c) >= 0;
        }

        private static PhoneControlChange ReadChange(byte[] body, string field)
        {
            try
            {
                // This bounded single-field grammar also rejects JSON.NET's optional
                // comments, duplicate properties, single quotes and trailing commas.
                string text = new UTF8Encoding(false, true).GetString(body);
                const string space = "[ \\t\\r\\n]*";
                string literal = field == "enabled" ? "(?<value>true|false)" : "\"(?<value>[a-z-]+)\"";
                Match match = Regex.Match(text, "\\A" + space + "\\{" + space + "\"" + field + "\"" + space
                    + ":" + space + literal + space + "\\}" + space + "\\z",
                    RegexOptions.CultureInvariant);
                string value = match.Groups["value"].Value;
                if (!match.Success) throw new RequestError(400, "Send one supported control field.");
                if (field == "enabled") return new PhoneControlChange(enabled: value == "true");
                if (field == "brightness" && BrightnessLevels.IsValid(value)) return new PhoneControlChange(brightness: value);
                if (field == "colour_mode" && ColourModes.IsValid(value)) return new PhoneControlChange(colourMode: value);
                if (field == "response_mode" && ResponseModes.IsValid(value)) return new PhoneControlChange(responseMode: value);
                throw new RequestError(400, "Choose one of the listed settings.");
            }
            catch (DecoderFallbackException) { throw new RequestError(400, "Use UTF-8 JSON."); }
        }

        private static void SendState(NetworkStream stream, int status, PhoneControlState state)
        {
            SendJson(stream, status, new
            {
                available = state.Available, brightness = state.Brightness, enabled = state.Enabled,
                message = state.Message, warning = state.Warning,
                colour_mode = state.ColourMode, response_mode = state.ResponseMode,
                receiving = state.Receiving,
                levels = BrightnessLevels.All.Select(value => new { value, label = BrightnessLevels.Label(value) }).ToArray(),
                colour_modes = new[] { new { value = ColourModes.Average, label = "Average" },
                    new { value = ColourModes.Dominant, label = "Dominant (experimental)" } },
                response_modes = new[] { ResponseModes.Current, ResponseModes.Direct, ResponseModes.OutputClocked, ResponseModes.Fast }
                    .Select(value => new { value, label = ResponseModes.Label(value) }).ToArray()
            });
        }

        private static void SendJson(NetworkStream stream, int status, object value)
        { Send(stream, status, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value))); }

        private static void Send(NetworkStream stream, int status, string type, byte[] body)
        {
            string reason = status == 200 ? "OK" : status == 503 ? "Service Unavailable" : "Request Rejected";
            byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + " " + reason + "\r\nContent-Type: " + type
                + "\r\nContent-Length: " + body.Length.ToString(CultureInfo.InvariantCulture)
                + "\r\nConnection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff"
                + "\r\nReferrer-Policy: no-referrer\r\nContent-Security-Policy: default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; object-src 'none'; frame-ancestors 'none'; base-uri 'none'\r\n\r\n");
            stream.Write(header, 0, header.Length);
            stream.Write(body, 0, body.Length);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using TizenHueSync.Core;

namespace HueSyncProbe
{
    /// <summary>
    /// The TV's local HTTP API on port 8765, for home automation.
    ///
    /// <c>GET /status</c> is unauthenticated and read-only. <c>POST /register</c>
    /// exchanges the code shown in Help &amp; details → Home automation for an API
    /// key. <c>POST /start</c> and <c>POST /stop</c> need HTTP Digest
    /// authentication (SHA-256) with the device's name as the username and that
    /// key as the password, so the key never crosses the network. Tested on a
    /// TV: other devices reach it on an HDMI input, in other apps and in standby.
    /// </summary>
    sealed class LocalApi : IDisposable
    {
        public const int DefaultPort = 8765;
        private const int MaxHeadBytes = 8192, MaxBodyBytes = 4096;
        private const int ReadTimeoutMs = 2000;
        private static readonly byte[] HeadEnd = { 13, 10, 13, 10 };
        private readonly TcpListener _listener;
        private readonly ApiAccess _access;
        private readonly Func<string> _status;
        private readonly Func<bool, string> _setSync;
        private readonly Action<string> _log;
        private readonly Thread _thread;
        private readonly string _bindError;
        private volatile bool _stopped;

        public int Port { get; }
        public bool Listening { get { return _bindError == null; } }

        /// <summary>
        /// Binds immediately; a bind failure is reported, not thrown.
        /// <paramref name="setSync"/> turns sync on or off and returns null, or
        /// a reason it could not.
        /// </summary>
        public LocalApi(int port, ApiAccess access, Func<string> status, Func<bool, string> setSync, Action<string> log)
        {
            _access = access;
            _status = status;
            _setSync = setSync;
            _log = log ?? (_ => { });
            try
            {
                _listener = new TcpListener(IPAddress.Any, port);
                _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _thread = new Thread(AcceptLoop) { IsBackground = true, Name = "huesync-api" };
                _thread.Start();
                _log("API: listening on port " + Port + ".");
            }
            catch (Exception ex)
            {
                Port = port;
                _bindError = ex is SocketException socket ? socket.SocketErrorCode.ToString() : ex.GetType().Name;
                try { _listener?.Stop(); } catch (Exception) { }
                _log("API: could not listen on port " + port + " (" + _bindError + ").");
            }
        }

        /// <summary>One line for Help &amp; details. No addresses, so it is safe to photograph.</summary>
        public string Report
        {
            get
            {
                if (!Listening) return "API: could not listen on port " + Port + " (" + _bindError + ")";
                int devices = _access.ClientCount;
                return "API: port " + Port + ", " + devices + " device" + (devices == 1 ? "" : "s") + " registered";
            }
        }

        private void AcceptLoop()
        {
            while (!_stopped)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch (Exception ex)
                {
                    if (!_stopped) _log("API: accept failed (" + ex.GetType().Name + "); stopped listening.");
                    return;
                }
                // One request at a time is enough for a TV; the read timeout
                // bounds how long a silent client can hold the loop.
                try { using (client) Serve(client); }
                catch (Exception ex) { _log("API: request failed (" + ex.GetType().Name + ")."); }
            }
        }

        private sealed class Request
        {
            // Target is the request URI as sent, which a Digest response signs; Path drops the query.
            public string Method = "", Target = "", Path = "", Version = "";
            public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string Body = "";
        }

        private void Serve(TcpClient client)
        {
            client.ReceiveTimeout = ReadTimeoutMs;
            client.SendTimeout = ReadTimeoutMs;
            NetworkStream stream = client.GetStream();
            string problem;
            Request request = Read(stream, out problem);
            if (request == null && problem == null) return;
            if (request == null) { Error(stream, problem == "too large" ? "413 Payload Too Large" : "400 Bad Request", problem); return; }

            switch (request.Path)
            {
                case "/status":
                    if (request.Method != "GET") { NotAllowed(stream, "GET"); return; }
                    string body;
                    try { body = _status(); }
                    catch (Exception ex) { body = "{\"error\":" + Json(ex.GetType().Name) + "}"; }
                    Write(stream, "200 OK", body);
                    return;
                case "/register":
                    if (request.Method != "POST") { NotAllowed(stream, "POST"); return; }
                    Register(stream, request);
                    return;
                case "/start":
                case "/stop":
                    if (request.Method != "POST") { NotAllowed(stream, "POST"); return; }
                    SetSync(stream, request, request.Path == "/start");
                    return;
                default:
                    Error(stream, "404 Not Found", "not found");
                    return;
            }
        }

        private void Register(NetworkStream stream, Request request)
        {
            string code, name;
            try
            {
                var body = JObject.Parse(request.Body);
                code = (string)body["code"];
                name = (string)body["name"];
            }
            catch (Exception)
            {
                Error(stream, "400 Bad Request", "send JSON with \"code\" and \"name\"");
                return;
            }
            string key, username;
            switch (_access.Register(code, name, out key, out username))
            {
                case ApiRegistration.Registered:
                    _log("API: registered \"" + username + "\".");
                    Write(stream, "200 OK", "{\"username\":" + Json(username) + ",\"api_key\":" + Json(key) + "}");
                    return;
                case ApiRegistration.InvalidName:
                    Error(stream, "400 Bad Request", "name must be 1 to " + ApiAccess.MaxNameLength
                        + " printable ASCII characters, without \", \\ or :");
                    return;
                case ApiRegistration.NameTaken:
                    Error(stream, "400 Bad Request", "a device with this name is already registered; choose another name, "
                        + "or use Forget devices on the TV first");
                    return;
                case ApiRegistration.NotSaved:
                    Error(stream, "500 Internal Server Error", "the TV could not save the key; try again");
                    return;
                default:
                    Error(stream, "403 Forbidden", "wrong or expired code; open Help & details → Home automation on the TV");
                    return;
            }
        }

        private void SetSync(NetworkStream stream, Request request, bool enabled)
        {
            string header;
            request.Headers.TryGetValue("Authorization", out header);
            bool stale;
            string client = _access.Authorize(request.Method, request.Target, header, out stale);
            if (client == null)
            {
                // The usual first request carries no credentials: answer with a
                // challenge, and the client retries with a Digest response.
                Error(stream, "401 Unauthorized", header == null ? "authentication required"
                    : stale ? "nonce expired or already used; retry" : "wrong username or API key",
                    "WWW-Authenticate: " + _access.Challenge(stale) + "\r\n");
                return;
            }
            string refused;
            try { refused = _setSync(enabled); }
            catch (Exception ex) { refused = "the TV service could not change sync (" + ex.GetType().Name + ")"; }
            if (refused != null)
            {
                Error(stream, "409 Conflict", refused);
                return;
            }
            _log("API: \"" + client + "\" " + (enabled ? "started" : "stopped") + " sync.");
            Write(stream, "200 OK", "{\"enabled\":" + Json(enabled) + "}");
        }

        /// <summary>
        /// Reads the request line, headers and a bounded body. Null with a null
        /// problem when the client sent nothing usable and gets no reply.
        /// </summary>
        private static Request Read(NetworkStream stream, out string problem)
        {
            problem = null;
            var buffer = new byte[MaxHeadBytes + MaxBodyBytes];
            int length = 0, end = -1;
            while (end < 0)
            {
                if (length >= MaxHeadBytes) { problem = "too large"; return null; }
                int read;
                try { read = stream.Read(buffer, length, MaxHeadBytes - length); }
                catch (System.IO.IOException) { return null; }
                if (read <= 0) return null;
                length += read;
                end = IndexOf(buffer, length, HeadEnd);
            }
            string[] lines = Encoding.ASCII.GetString(buffer, 0, end).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] parts = lines[0].Split(' ');
            if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) { problem = "bad request"; return null; }
            var request = new Request { Method = parts[0], Target = parts[1], Path = parts[1], Version = parts[2] };
            int query = request.Path.IndexOf('?');
            if (query >= 0) request.Path = request.Path.Substring(0, query);
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) { problem = "bad request"; return null; }
                request.Headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
            }
            if (request.Headers.ContainsKey("Transfer-Encoding")) { problem = "send a Content-Length body, not a chunked one"; return null; }
            int bodyLength = 0;
            string declared;
            if (request.Headers.TryGetValue("Content-Length", out declared)
                && (!int.TryParse(declared, NumberStyles.None, CultureInfo.InvariantCulture, out bodyLength) || bodyLength < 0))
            { problem = "bad request"; return null; }
            if (bodyLength > MaxBodyBytes) { problem = "too large"; return null; }
            int bodyStart = end + HeadEnd.Length, have = length - bodyStart;
            if (have > bodyLength) have = bodyLength;
            // Bytes already read past the headers belong to the body.
            Buffer.BlockCopy(buffer, bodyStart, buffer, 0, have);
            while (have < bodyLength)
            {
                int read;
                try { read = stream.Read(buffer, have, bodyLength - have); }
                catch (System.IO.IOException) { return null; }
                if (read <= 0) return null;
                have += read;
            }
            request.Body = Encoding.UTF8.GetString(buffer, 0, bodyLength);
            return request;
        }

        private static int IndexOf(byte[] buffer, int length, byte[] pattern)
        {
            for (int i = 0; i + pattern.Length <= length; i++)
            {
                int j = 0;
                while (j < pattern.Length && buffer[i + j] == pattern[j]) j++;
                if (j == pattern.Length) return i;
            }
            return -1;
        }

        private static void NotAllowed(NetworkStream stream, string allow)
        {
            Error(stream, "405 Method Not Allowed", "method not allowed", "Allow: " + allow + "\r\n");
        }

        private static void Error(NetworkStream stream, string status, string message, string extraHeaders = "")
        {
            Write(stream, status, "{\"error\":" + Json(message) + "}", extraHeaders);
        }

        private static void Write(NetworkStream stream, string status, string body, string extraHeaders = "")
        {
            byte[] content = Encoding.UTF8.GetBytes(body);
            string head = "HTTP/1.1 " + status + "\r\n"
                + "Content-Type: application/json; charset=utf-8\r\n"
                + "Content-Length: " + content.Length.ToString(CultureInfo.InvariantCulture) + "\r\n"
                + "Cache-Control: no-store\r\n"
                + extraHeaders
                + "Connection: close\r\n\r\n";
            byte[] headBytes = Encoding.ASCII.GetBytes(head);
            stream.Write(headBytes, 0, headBytes.Length);
            stream.Write(content, 0, content.Length);
            stream.Flush();
        }

        /// <summary>A JSON string literal, or <c>null</c>.</summary>
        public static string Json(string value)
        {
            if (value == null) return "null";
            var text = new StringBuilder(value.Length + 2).Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': text.Append("\\\""); break;
                    case '\\': text.Append("\\\\"); break;
                    case '\n': text.Append("\\n"); break;
                    case '\r': text.Append("\\r"); break;
                    case '\t': text.Append("\\t"); break;
                    default:
                        if (c < 0x20) text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else text.Append(c);
                        break;
                }
            }
            return text.Append('"').ToString();
        }

        public static string Json(bool value) { return value ? "true" : "false"; }

        public static string Json(double? value)
        {
            return value.HasValue ? Math.Round(value.Value).ToString("0", CultureInfo.InvariantCulture) : "null";
        }

        /// <summary>This TV's IPv4 address on the local network, for the menu; null when unknown.</summary>
        public static string LocalAddress()
        {
            try
            {
                foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up
                        || nic.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                    foreach (var address in nic.GetIPProperties().UnicastAddresses)
                        if (address.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address.Address))
                            return address.Address.ToString();
                }
            }
            catch (Exception) { }
            return null;
        }

        public void Dispose()
        {
            _stopped = true;
            try { _listener?.Stop(); } catch (Exception) { }
        }
    }
}

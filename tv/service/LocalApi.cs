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
    /// The TV's local HTTP API, on port 8765 unless another app has it, for
    /// home automation.
    ///
    /// <c>GET /v1/status</c> is unauthenticated and read-only. The
    /// <c>POST /v1/register</c> reply sends the new API key in clear text.
    /// All controls and settings use HTTP Digest (SHA-256) with the
    /// device name and key.
    ///
    /// The port is open only while it is in use: while a device is registered,
    /// or while External access shows a code. On a TV that never pairs a device,
    /// nothing listens.
    ///
    /// On some TVs another app already answers on 8765: the SmartThings hub
    /// did on a 2025 set (public issue 19), and its TLS replies looked like a
    /// broken API. While no device is registered, a port in use makes the API
    /// take the next free one of <see cref="PortsTried"/>, and the page showing
    /// the code shows that port. The choice is saved, so a device paired on it
    /// finds it again. Once a device is registered the port never moves: a
    /// busy port is retried instead, because the device only knows that one.
    /// </summary>
    sealed class LocalApi : IDisposable
    {
        public const int DefaultPort = 8765;
        /// <summary>Ports tried in turn from the first, while no device is registered.</summary>
        public const int PortsTried = 10;
        private const int MaxHeadBytes = 8192, MaxBodyBytes = 4096;
        // How long a client has to send a whole request.
        private const int RequestDeadlineMs = 5000;
        // While only a code keeps the port open, how often to check that it is
        // still shown: a menu that ends without closing the page leaves a lease
        // that runs out on its own.
        private const int PairingCheckMs = 2000;
        private const int RetryMs = 5000;
        private static readonly byte[] HeadEnd = { 13, 10, 13, 10 };
        private readonly object _gate = new object();
        private readonly ApiAccess _access;
        private readonly Func<string> _status;
        private readonly Func<bool, string> _setSync;
        private readonly Func<string, ApiReply> _settings;
        private readonly IPAddress _bindAddress;
        private readonly Action<string> _log;
        private readonly Timer _pairingCheck;
        private TcpListener _listener;
        private Thread _acceptThread;
        private string _bindError;
        private readonly int _firstPort;
        private readonly Action<int> _portMoved;
        private int _port;
        private bool _disposed;

        public int Port { get { lock (_gate) return _port; } }
        public bool Listening { get { lock (_gate) return _listener != null; } }

        /// <summary>The thread serving the most recently opened port, so tests can check it ends.</summary>
        internal Thread AcceptThread { get { lock (_gate) return _acceptThread; } }

        /// <summary>
        /// Listens once <see cref="Refresh"/> finds a use for the port.
        /// <paramref name="setSync"/> turns sync on or off and returns null, or
        /// a reason it could not. <paramref name="savedPort"/> is the port an
        /// earlier run moved to, or 0; <paramref name="portMoved"/> saves a new one.
        /// </summary>
        public LocalApi(int port, ApiAccess access, Func<string> status, Func<bool, string> setSync, Action<string> log,
            Func<string, ApiReply> settings = null, int savedPort = 0, Action<int> portMoved = null)
        {
            _firstPort = port;
            _port = port != 0 && savedPort > port && savedPort < port + PortsTried ? savedPort : port;
            _portMoved = portMoved;
            _bindAddress = port == 0 ? IPAddress.Loopback : IPAddress.Any;
            _access = access;
            _status = status;
            _setSync = setSync;
            _settings = settings;
            _log = log ?? (_ => { });
            _pairingCheck = new Timer(_ => Refresh(), null, Timeout.Infinite, Timeout.Infinite);
        }

        /// <summary>
        /// Opens the port while a device is registered or a code is shown, and
        /// closes it otherwise. Call it after the code or the devices change. A
        /// bind failure is reported, not thrown, and retried on the next call.
        /// </summary>
        public void Refresh()
        {
            lock (_gate)
            {
                if (_disposed) return;
                bool devices = _access.ClientCount > 0;
                bool wanted = devices || _access.Code != null;
                if (wanted && _listener == null) Listen();
                else if (!wanted && _listener != null)
                {
                    StopListening();
                    _log("API: stopped listening; no device is registered.");
                }
                if (!wanted) _bindError = null;
                // At boot a registered client must be able to reconnect after
                // a transient listener failure without anyone opening the menu.
                _pairingCheck.Change(wanted && !devices ? PairingCheckMs :
                    devices && _listener == null ? RetryMs : Timeout.Infinite, Timeout.Infinite);
            }
        }

        private void Listen()
        {
            // A registered device knows one port; only an unpaired TV may move.
            bool mayMove = _firstPort != 0 && _access.ClientCount == 0;
            int wanted = _port;
            for (int n = -1; ; n++)
            {
                // The port in use first, then the others from the first one up.
                int port = n < 0 ? wanted : _firstPort + n;
                if (n >= 0 && port == wanted) continue;
                TcpListener listener = null;
                try
                {
                    listener = new TcpListener(_bindAddress, port);
                    listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    listener.Start();
                    // Port 0 (tests) picks a free port once; later opens reuse it.
                    _port = ((IPEndPoint)listener.LocalEndpoint).Port;
                    _listener = listener;
                    _bindError = null;
                    _acceptThread = new Thread(() => AcceptLoop(listener)) { IsBackground = true, Name = "huesync-api" };
                    _acceptThread.Start();
                    if (n < 0) _log("API: listening on port " + _port + ".");
                    else
                    {
                        _log("API: port " + wanted + " is in use by another app; listening on port " + _port + ".");
                        try { _portMoved?.Invoke(_port); }
                        catch (Exception ex) { _log("API: could not save port " + _port + " (" + ex.GetType().Name + ")."); }
                    }
                    return;
                }
                catch (Exception ex)
                {
                    SocketException socket = ex as SocketException;
                    string error = socket != null ? socket.SocketErrorCode.ToString() : ex.GetType().Name;
                    _listener = null;
                    try { listener?.Stop(); } catch (Exception) { }
                    bool inUse = socket != null && socket.SocketErrorCode == SocketError.AddressAlreadyInUse;
                    if (mayMove && inUse && n + 1 < PortsTried) continue;
                    if (error != _bindError) _log("API: could not listen on port " + wanted + " (" + error + ").");
                    _bindError = error;
                    return;
                }
            }
        }

        private void StopListening()
        {
            TcpListener listener = _listener;
            _listener = null;
            try { listener?.Stop(); } catch (Exception) { }
        }

        /// <summary>One line for Help. No addresses, so it is safe to photograph.</summary>
        public string Report
        {
            get
            {
                lock (_gate)
                {
                    int devices = _access.ClientCount;
                    if (_listener == null && _bindError != null) return "API: could not listen on port " + _port + " (" + _bindError + ")";
                    if (_listener == null) return "API: off; no device registered";
                    return "API: port " + _port + ", " + devices + " device" + (devices == 1 ? "" : "s") + " registered";
                }
            }
        }

        private void AcceptLoop(TcpListener listener)
        {
            while (true)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch (Exception ex)
                {
                    lock (_gate)
                    {
                        // Closed by Refresh or Dispose: nothing to report.
                        if (_listener != listener) return;
                        _listener = null;
                        _pairingCheck.Change(RetryMs, Timeout.Infinite);
                    }
                    _log("API: accept failed (" + ex.GetType().Name + "); stopped listening.");
                    try { listener.Stop(); } catch (Exception) { }
                    return;
                }
                // One request at a time is enough for a TV; the request deadline
                // bounds how long a client can hold the loop.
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
            client.SendTimeout = RequestDeadlineMs;
            NetworkStream stream = client.GetStream();
            string problem;
            Request request = Read(stream, out problem);
            if (request == null && problem == null) return;
            if (request == null) { Error(stream, problem == "too large" ? "413 Payload Too Large" : "400 Bad Request", problem); return; }

            // Every endpoint is under /v1, so a later version can change one
            // without breaking clients of this one.
            switch (request.Path)
            {
                case "/v1/status":
                    if (request.Method != "GET") { NotAllowed(stream, "GET"); return; }
                    string body;
                    try { body = _status(); }
                    catch (Exception ex) { body = "{\"error\":" + Json(ex.GetType().Name) + "}"; }
                    Write(stream, "200 OK", body);
                    return;
                case "/v1/register":
                    if (request.Method != "POST") { NotAllowed(stream, "POST"); return; }
                    Register(stream, request);
                    return;
                case "/v1/start":
                case "/v1/stop":
                    if (request.Method != "POST") { NotAllowed(stream, "POST"); return; }
                    SetSync(stream, request, request.Path == "/v1/start");
                    return;
                case "/v1/settings":
                    if (request.Method != "GET") { NotAllowed(stream, "GET"); return; }
                    Settings(stream, request);
                    return;
                default:
                    if (request.Path.StartsWith("/v1/settings/", StringComparison.Ordinal)
                        || request.Path.StartsWith("/v1/art-mode/", StringComparison.Ordinal))
                    {
                        if (request.Method != "POST") { NotAllowed(stream, "POST"); return; }
                        Settings(stream, request);
                        return;
                    }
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
                    Error(stream, "403 Forbidden", "wrong or expired code; open Settings → External access on the TV");
                    return;
            }
        }

        private string Authorize(NetworkStream stream, Request request)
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
            }
            return client;
        }

        private void Settings(NetworkStream stream, Request request)
        {
            if (Authorize(stream, request) == null) return;
            if (request.Body.Length != 0 || request.Target != request.Path)
            {
                Error(stream, "400 Bad Request", "send a path without a body or query string");
                return;
            }
            ApiReply result;
            try { result = _settings?.Invoke(request.Path) ?? ApiReply.Error("settings unavailable"); }
            catch (Exception) { result = ApiReply.Error("the TV could not apply the request", "500 Internal Server Error"); }
            Write(stream, result.Status, result.Json);
        }

        private void SetSync(NetworkStream stream, Request request, bool enabled)
        {
            string client = Authorize(stream, request);
            if (client == null) return;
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
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            int length = 0, end = -1;
            while (end < 0)
            {
                if (length >= MaxHeadBytes) { problem = "too large"; return null; }
                int read = ReadBefore(stream, buffer, length, MaxHeadBytes - length, elapsed);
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
                int read = ReadBefore(stream, buffer, have, bodyLength - have, elapsed);
                if (read <= 0) return null;
                have += read;
            }
            request.Body = Encoding.UTF8.GetString(buffer, 0, bodyLength);
            return request;
        }

        /// <summary>
        /// One read, given up once the whole request has taken
        /// <see cref="RequestDeadlineMs"/>, so neither a silent client nor one
        /// sending a byte at a time can hold the server. 0 when given up.
        /// </summary>
        private static int ReadBefore(NetworkStream stream, byte[] buffer, int offset, int count, System.Diagnostics.Stopwatch elapsed)
        {
            long left = RequestDeadlineMs - elapsed.ElapsedMilliseconds;
            if (left <= 0) return 0;
            try
            {
                stream.ReadTimeout = (int)left;
                return stream.Read(buffer, offset, count);
            }
            catch (System.IO.IOException) { return 0; }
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
            lock (_gate)
            {
                _disposed = true;
                StopListening();
            }
            _pairingCheck.Dispose();
        }
    }
}

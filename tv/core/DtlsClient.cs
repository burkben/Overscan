using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Org.BouncyCastle.Crypto.Tls;
using Org.BouncyCastle.Security;

namespace TizenHueSync.Core
{
    public sealed class DtlsException : Exception
    {
        public DtlsException(string message) : base(message) { }
    }

    public interface IDtlsSession : IDisposable
    {
        void Send(byte[] message);
        void Poll();
    }

    /// <summary>
    /// The device-proven BouncyCastle DTLS 1.2 PSK transport, with bounded
    /// handshake time, cancellation, socket cleanup, and real error handling.
    /// </summary>
    public sealed class DtlsClient : IDtlsSession
    {
        public const int CipherSuiteCode = CipherSuite.TLS_PSK_WITH_AES_128_GCM_SHA256;
        private readonly DtlsTransport _transport;
        private readonly UdpTransport _udp;
        private readonly HuePskClient _peer;
        private readonly byte[] _receive = new byte[1472];
        private bool _disposed;

        private DtlsClient(DtlsTransport transport, UdpTransport udp, HuePskClient peer)
        { _transport = transport; _udp = udp; _peer = peer; }

        public static DtlsClient Connect(BridgeSettings settings, CancellationToken token)
        {
            if (!SyncConfiguration.IsHex(settings.ClientKey, 32))
                throw new ConfigurationException("Invalid Hue clientkey.");
            token.ThrowIfCancellationRequested();
            byte[] key = new byte[16];
            for (int i = 0; i < key.Length; i++) key[i] = Convert.ToByte(settings.ClientKey.Substring(i * 2, 2), 16);
            var ip = IPAddress.Parse(settings.Ip);
            var socket = new Socket(ip.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            var udp = new UdpTransport(socket, token);
            try
            {
                socket.SendTimeout = 1000;
                socket.Connect(new IPEndPoint(ip, settings.StreamPort));
                var peer = new HuePskClient(settings.Username, key, settings.HandshakeTimeoutMs);
                var transport = new DtlsClientProtocol(new SecureRandom()).Connect(peer, udp);
                return new DtlsClient(transport, udp, peer);
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException)
            {
                udp.Close();
                token.ThrowIfCancellationRequested();
                throw new DtlsException("DTLS handshake failed or timed out.");
            }
            catch { udp.Close(); throw; }
            finally { Array.Clear(key, 0, key.Length); }
        }

        public void Send(byte[] message)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DtlsClient));
            try { _transport.Send(message, 0, message.Length); }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException)
            { throw new DtlsException("DTLS send failed."); }
        }

        public void Poll()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DtlsClient));
            try
            {
                // Never let a once-per-second health check wait out a default
                // socket timeout. Only drain already-readable records, bounded
                // so an unexpected peer cannot monopolise the sender thread.
                for (int i = 0; i < 8 && _udp.Readable; i++)
                    _transport.Receive(_receive, 0, _receive.Length, 1);
                if (_peer.Closed) throw new DtlsException("The bridge closed its DTLS session.");
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException)
            { throw new DtlsException("DTLS peer check failed."); }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            // Off cancels application traffic, but close_notify must still
            // reach the peer. Otherwise the bridge sees an abandoned session
            // and may keep the lights until its timeout. No receive/handshake
            // is allowed here; the socket's send timeout bounds the alert.
            _udp.BeginClose();
            try { _transport.Close(); }
            catch (Exception) { /* best-effort close_notify; always release socket */ }
            finally { _udp.Close(); }
        }

        private sealed class HuePskClient : PskTlsClient
        {
            private readonly int _timeoutMs;
            public bool Closed { get; private set; }
            public HuePskClient(string identity, byte[] key, int timeoutMs)
                : base(new BasicTlsPskIdentity(Encoding.ASCII.GetBytes(identity), key))
            { _timeoutMs = timeoutMs; }
            public override ProtocolVersion ClientVersion { get { return ProtocolVersion.DTLSv12; } }
            public override ProtocolVersion MinimumVersion { get { return ProtocolVersion.DTLSv12; } }
            public override int[] GetCipherSuites() { return new[] { CipherSuiteCode }; }
            public override int GetHandshakeTimeoutMillis() { return _timeoutMs; }
            public override void NotifyAlertReceived(byte level, byte description)
            {
                if (level == AlertLevel.fatal || description == AlertDescription.close_notify) Closed = true;
                base.NotifyAlertReceived(level, description);
            }
        }

        private sealed class UdpTransport : DatagramTransport
        {
            private readonly Socket _socket;
            private readonly CancellationToken _token;
            private bool _closing;
            public UdpTransport(Socket socket, CancellationToken token) { _socket = socket; _token = token; }
            public int GetReceiveLimit() { return 1472; }
            public int GetSendLimit() { return 1472; }
            public bool Readable { get { return _socket.Poll(0, SelectMode.SelectRead); } }

            public int Receive(byte[] buf, int off, int len, int waitMillis)
            {
                // BouncyCastle controls retransmission deadlines. Small poll
                // slices preserve those deadlines while letting stop/off abort
                // the handshake promptly, without closing a socket concurrently
                // with BouncyCastle's close_notify/record handling.
                double deadline = MonotonicClock.Instance.Now + Math.Max(0, waitMillis) / 1000.0;
                do
                {
                    _token.ThrowIfCancellationRequested();
                    double remaining = Math.Max(0, deadline - MonotonicClock.Instance.Now);
                    int micros = (int)Math.Min(50000, Math.Ceiling(remaining * 1000000));
                    if (_socket.Poll(micros, SelectMode.SelectRead))
                    {
                        try { return _socket.Receive(buf, off, len, SocketFlags.None); }
                        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut
                            || ex.SocketErrorCode == SocketError.WouldBlock) { return -1; }
                    }
                } while (MonotonicClock.Instance.Now < deadline);
                return -1;
            }
            public void Send(byte[] buf, int off, int len)
            {
                if (!_closing) _token.ThrowIfCancellationRequested();
                if (_socket.Send(buf, off, len, SocketFlags.None) != len)
                    throw new IOException("Incomplete DTLS datagram.");
            }
            public void BeginClose() { _closing = true; }
            public void Close() { _socket.Dispose(); }
        }
    }
}

using System;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.X509;

namespace TizenHueSync.Core
{
    public class BridgeException : Exception
    {
        public BridgeException(string message) : base(message) { }
    }

    /// <summary>Fatal until configuration is explicitly replaced, never retried.</summary>
    public sealed class BridgeIdentityException : BridgeException
    {
        public BridgeIdentityException(string message) : base(message) { }
    }

    public sealed class BridgeConnectionException : BridgeException
    {
        public BridgeConnectionException(string message) : base(message) { }
    }

    /// <summary>
    /// Subject-CN verification and TOFU leaf pinning. Called on EVERY TLS
    /// connection, including reconnects. The spike's accept-all callback must
    /// never be used in production. Persistence must succeed before trusting
    /// the first connection and sending any application key.
    /// </summary>
    public sealed class BridgeTrust
    {
        private readonly string _bridgeId;
        private readonly Action<string> _savePin;
        private readonly object _gate = new object();
        public string Fingerprint { get; private set; }

        public BridgeTrust(string bridgeId, string fingerprint, Action<string> savePin)
        {
            if (!SyncConfiguration.IsHex(bridgeId, 16))
                throw new ConfigurationException("A bridge ID is required for certificate verification.");
            if (!string.IsNullOrEmpty(fingerprint) && !SyncConfiguration.IsHex(fingerprint, 64))
                throw new ConfigurationException("Invalid bridge certificate fingerprint.");
            if (string.IsNullOrEmpty(fingerprint) && savePin == null)
                throw new ConfigurationException("First-use certificate pinning requires persistent storage.");
            _bridgeId = bridgeId;
            Fingerprint = fingerprint;
            _savePin = savePin;
        }

        public void Verify(byte[] der)
        {
            if (der == null || der.Length == 0)
                throw new BridgeIdentityException("The bridge presented no certificate.");
            string commonName = CommonName(der);
            if (!string.Equals(commonName, _bridgeId, StringComparison.OrdinalIgnoreCase))
                throw new BridgeIdentityException("The certificate subject does not identify the configured bridge.");
            string seen = Sha256(der);
            lock (_gate)
            {
                if (!string.IsNullOrEmpty(Fingerprint)
                    && !string.Equals(Fingerprint, seen, StringComparison.OrdinalIgnoreCase))
                    throw new BridgeIdentityException("Bridge certificate changed. Pair again if the bridge was replaced or reset.");
                if (string.IsNullOrEmpty(Fingerprint))
                {
                    try { _savePin(seen); }
                    catch (Exception) { throw new ConfigurationException("Could not persist the bridge certificate pin."); }
                    Fingerprint = seen;
                }
            }
        }

        public static string CommonName(byte[] der)
        {
            try
            {
                var cert = new X509CertificateParser().ReadCertificate(der);
                var names = cert.SubjectDN.GetValueList(X509Name.CN);
                return names.Count == 0 ? "" : (string)names[0];
            }
            catch (Exception) { return ""; }
        }

        public static string Sha256(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                var hex = new StringBuilder(64);
                foreach (byte b in sha.ComputeHash(bytes)) hex.Append(b.ToString("x2"));
                return hex.ToString();
            }
        }
    }
}

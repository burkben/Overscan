using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace TizenHueSync.Core
{
    public enum ApiRegistration { Registered, InvalidCode, InvalidName, NameTaken, NotSaved }

    /// <summary>
    /// Who may control sync and its settings over the local API. A device registers once
    /// with a short code shown on the TV and receives its own API key. It then
    /// signs requests with HTTP Digest (SHA-256): its name is the username and
    /// the key is the password. Only the registration reply sends the key.
    ///
    /// The code exists only while the menu shows it: the menu renews a short
    /// lease with every status poll and closes it when it leaves the page. A
    /// code is single-use and is replaced after a few wrong guesses.
    ///
    /// Keys are 256-bit random values. The TV stores only each device's Digest
    /// HA1 = SHA-256(name:realm:key), with the name, through the read/write
    /// delegates the TV supplies. Nonces are single-use per request counter.
    /// </summary>
    public sealed class ApiAccess
    {
        public const int CodeLength = 6, MaxNameLength = 64, MaxWrongCodes = 5;
        // Letters and digits, without 0/O and 1/I, which read alike on a TV.
        public const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        public const double DefaultLeaseSeconds = 6, NonceSeconds = 300;
        public const int MaxNonces = 256;

        private readonly Func<string> _read;
        private readonly Action<string> _write;
        private readonly Func<double> _clock;
        private readonly double _lease;
        private readonly object _gate = new object();
        private readonly RandomNumberGenerator _random = RandomNumberGenerator.Create();
        private readonly Dictionary<string, Nonce> _nonces = new Dictionary<string, Nonce>(StringComparer.Ordinal);
        private List<Client> _clients;
        private string _code;
        private double _codeUntil;
        private int _wrongCodes;
        private string _lastRegistered = "";

        public ApiAccess(Func<string> read, Action<string> write, Func<double> clock = null, double leaseSeconds = DefaultLeaseSeconds)
        {
            _read = read; _write = write;
            _clock = clock ?? (() => MonotonicClock.Instance.Now);
            _lease = leaseSeconds;
        }

        /// <summary>
        /// Shows a code, or keeps showing the current one, for another lease.
        /// Called by the menu's polls while its pairing page is open.
        /// </summary>
        public string OpenPairing()
        {
            lock (_gate)
            {
                double now = _clock();
                // A new visit to the page: forget the previous visit's registration.
                if (now >= _codeUntil) { _lastRegistered = ""; _code = null; }
                if (_code == null) NewCode();
                _codeUntil = now + _lease;
                return _code;
            }
        }

        /// <summary>The menu left its pairing page: the code stops working.</summary>
        public void ClosePairing() { lock (_gate) { _code = null; _codeUntil = 0; _lastRegistered = ""; } }

        /// <summary>The code currently accepted, or null.</summary>
        public string Code { get { lock (_gate) return ActiveCode(); } }

        /// <summary>The device that registered during the current visit to the page, or "".</summary>
        public string LastRegistered { get { lock (_gate) return _lastRegistered; } }

        public int ClientCount { get { lock (_gate) return Clients().Count; } }
        /// <summary>For the TV's External access screen only.</summary>
        public string[] ClientNames { get { lock (_gate) return Clients().Select(c => c.Name).ToArray(); } }

        /// <summary>
        /// Exchanges the code shown on the TV for a new API key. The name becomes
        /// the Digest username and must not already be registered, ignoring case.
        /// The name is checked only after the code, so registered names can't be
        /// probed without it. A successful registration uses the code up; a bad or
        /// taken name leaves it for another try; repeated wrong codes replace it.
        /// </summary>
        public ApiRegistration Register(string code, string name, out string apiKey, out string username)
        {
            apiKey = null; username = null;
            lock (_gate)
            {
                string active = ActiveCode();
                if (active == null) return ApiRegistration.InvalidCode;
                if (!SameText(active, (code ?? "").Trim().ToUpperInvariant()))
                {
                    if (++_wrongCodes >= MaxWrongCodes) NewCode();
                    return ApiRegistration.InvalidCode;
                }
                string clean = ValidName(name);
                if (clean == null) return ApiRegistration.InvalidName;
                if (Clients().Any(c => string.Equals(c.Name, clean, StringComparison.OrdinalIgnoreCase))) return ApiRegistration.NameTaken;
                var bytes = new byte[32];
                _random.GetBytes(bytes);
                string key = Base64Url(bytes);
                var updated = new List<Client>(Clients());
                updated.Add(new Client { Name = clean, Ha1 = ApiDigest.Ha1(clean, key), Created = DateTime.UtcNow.ToString("o") });
                try { _write(JsonConvert.SerializeObject(updated)); }
                catch (Exception) { return ApiRegistration.NotSaved; }
                _clients = updated;
                _lastRegistered = clean;
                // Single use: the next poll from the open page shows a fresh code.
                _code = null;
                apiKey = key;
                username = clean;
                return ApiRegistration.Registered;
            }
        }

        /// <summary>
        /// Removes every registered device: their keys stop working at once and
        /// each must register again. False when the empty list could not be saved;
        /// the devices are then kept, as they would return after a restart.
        /// </summary>
        public bool ForgetAll() { return Remove(null); }

        public bool Forget(string name)
        {
            if (name == null || ValidName(name) != name) return false;
            return Remove(name);
        }

        private bool Remove(string name)
        {
            lock (_gate)
            {
                var updated = name == null ? new List<Client>() : Clients().Where(c => c.Name != name).ToList();
                if (name != null && updated.Count == Clients().Count) return true;
                try { _write(JsonConvert.SerializeObject(updated)); }
                catch (Exception) { return false; }
                _clients = updated;
                if (name == null) _nonces.Clear();
                if (name == null || _lastRegistered == name) _lastRegistered = "";
                if (ActiveCode() != null) NewCode();
                return true;
            }
        }

        /// <summary>A <c>WWW-Authenticate</c> value with a fresh nonce.</summary>
        public string Challenge(bool stale = false)
        {
            lock (_gate)
            {
                double now = _clock();
                foreach (string expired in _nonces.Where(n => now - n.Value.Issued >= NonceSeconds).Select(n => n.Key).ToList())
                    _nonces.Remove(expired);
                // Unauthenticated requests create nonces; bound the table.
                while (_nonces.Count >= MaxNonces) _nonces.Remove(_nonces.OrderBy(n => n.Value.Issued).First().Key);
                var bytes = new byte[18];
                _random.GetBytes(bytes);
                string nonce = Base64Url(bytes);
                _nonces[nonce] = new Nonce { Issued = now };
                return ApiDigest.Challenge(nonce, stale);
            }
        }

        /// <summary>
        /// The registered device's name when <paramref name="header"/> is a valid
        /// Digest response for this request, or null. <paramref name="stale"/> is
        /// true when the response was right but its nonce had expired or been
        /// used: the client should retry with a fresh one.
        /// </summary>
        public string Authorize(string method, string uri, string header, out bool stale)
        {
            stale = false;
            var p = ApiDigest.Parse(header);
            string username, realm, nonce, digestUri, response, qop, nc, cnonce, algorithm;
            if (p == null || !p.TryGetValue("username", out username) || !p.TryGetValue("realm", out realm)
                || !p.TryGetValue("nonce", out nonce) || !p.TryGetValue("uri", out digestUri)
                || !p.TryGetValue("response", out response) || !p.TryGetValue("qop", out qop)
                || !p.TryGetValue("nc", out nc) || !p.TryGetValue("cnonce", out cnonce)
                || !p.TryGetValue("algorithm", out algorithm)) return null;
            long count;
            if (realm != ApiDigest.Realm || qop != ApiDigest.Qop || digestUri != uri || cnonce.Length == 0
                || !string.Equals(algorithm, ApiDigest.Algorithm, StringComparison.OrdinalIgnoreCase)
                || nc.Length != 8 || !long.TryParse(nc, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out count))
                return null;
            lock (_gate)
            {
                Client client = Clients().FirstOrDefault(c => c.Name == username);
                if (client == null) return null;
                string expected = ApiDigest.Response(client.Ha1, method, uri, nonce, nc, cnonce);
                if (!SameText(expected, response.ToLowerInvariant())) return null;
                Nonce issued;
                if (!_nonces.TryGetValue(nonce, out issued) || _clock() - issued.Issued >= NonceSeconds || count <= issued.LastCount)
                {
                    // Right key, but an expired, unknown or replayed nonce.
                    stale = true;
                    return null;
                }
                issued.LastCount = count;
                return client.Name;
            }
        }

        private string ActiveCode() { return _code != null && _clock() < _codeUntil ? _code : null; }

        private void NewCode()
        {
            var bytes = new byte[CodeLength];
            var text = new StringBuilder(CodeLength);
            // 256 is a multiple of the 32-letter alphabet, so every letter is equally likely.
            _random.GetBytes(bytes);
            foreach (byte b in bytes) text.Append(CodeAlphabet[b % CodeAlphabet.Length]);
            _code = text.ToString();
            _wrongCodes = 0;
        }

        private List<Client> Clients()
        {
            if (_clients != null) return _clients;
            try
            {
                string saved = _read();
                _clients = string.IsNullOrEmpty(saved) ? new List<Client>()
                    : (JsonConvert.DeserializeObject<List<Client>>(saved) ?? new List<Client>())
                        .Where(c => c != null && ValidName(c.Name) == c.Name && !string.IsNullOrEmpty(c.Ha1)).ToList();
            }
            catch (Exception) { _clients = new List<Client>(); }
            return _clients;
        }

        /// <summary>
        /// The trimmed name, or null. Names are Digest usernames, so they are
        /// printable ASCII without the quote, backslash and colon that would need
        /// escaping or make the username:realm:key hash ambiguous.
        /// </summary>
        public static string ValidName(string name)
        {
            string trimmed = name?.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxNameLength) return null;
            foreach (char c in trimmed)
                if (c < 0x20 || c > 0x7E || c == '"' || c == '\\' || c == ':') return null;
            return trimmed;
        }

        private static string Base64Url(byte[] bytes)
        {
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>Equal-length comparison without an early exit.</summary>
        private static bool SameText(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int difference = 0;
            for (int i = 0; i < a.Length; i++) difference |= a[i] ^ b[i];
            return difference == 0;
        }

        private sealed class Nonce
        {
            public double Issued;
            public long LastCount;
        }

        private sealed class Client
        {
            [JsonProperty("name")] public string Name { get; set; }
            [JsonProperty("ha1_sha256")] public string Ha1 { get; set; }
            [JsonProperty("created")] public string Created { get; set; }
        }
    }
}

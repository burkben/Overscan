using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace TizenHueSync.Core
{
    /// <summary>
    /// HTTP Digest authentication (RFC 7616) as the local API uses it: SHA-256,
    /// qop="auth", one realm. The client proves it knows the API key without
    /// sending it; the TV keeps only HA1 = SHA-256(username:realm:key).
    /// </summary>
    public static class ApiDigest
    {
        public const string Realm = "Overscan", Algorithm = "SHA-256", Qop = "auth";

        public static string Sha256Hex(string text)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                var hex = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) hex.Append(b.ToString("x2"));
                return hex.ToString();
            }
        }

        public static string Ha1(string username, string key) { return Sha256Hex(username + ":" + Realm + ":" + key); }

        /// <summary>The value a client sends as <c>response</c> for qop="auth".</summary>
        public static string Response(string ha1, string method, string uri, string nonce, string nc, string cnonce)
        {
            string ha2 = Sha256Hex(method + ":" + uri);
            return Sha256Hex(ha1 + ":" + nonce + ":" + nc + ":" + cnonce + ":" + Qop + ":" + ha2);
        }

        /// <summary>The <c>WWW-Authenticate</c> value: a single challenge, as some clients misread several.</summary>
        public static string Challenge(string nonce, bool stale)
        {
            return "Digest realm=\"" + Realm + "\", qop=\"" + Qop + "\", algorithm=" + Algorithm
                + ", nonce=\"" + nonce + "\"" + (stale ? ", stale=true" : "");
        }

        /// <summary>
        /// The parameters of an <c>Authorization: Digest …</c> header, with names
        /// lower-cased and quoted strings unescaped; null when it is not Digest
        /// or cannot be read.
        /// </summary>
        public static Dictionary<string, string> Parse(string header)
        {
            if (header == null || header.Length > 4096) return null;
            header = header.Trim();
            if (!header.StartsWith("Digest ", StringComparison.OrdinalIgnoreCase)) return null;
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            int i = 7;
            while (true)
            {
                while (i < header.Length && (header[i] == ' ' || header[i] == '\t' || header[i] == ',')) i++;
                if (i >= header.Length) return values;
                int nameStart = i;
                while (i < header.Length && header[i] != '=' && header[i] != ' ' && header[i] != ',') i++;
                string name = header.Substring(nameStart, i - nameStart).ToLowerInvariant();
                while (i < header.Length && header[i] == ' ') i++;
                if (name.Length == 0 || i >= header.Length || header[i] != '=') return null;
                i++;
                while (i < header.Length && header[i] == ' ') i++;
                var value = new StringBuilder();
                if (i < header.Length && header[i] == '"')
                {
                    i++;
                    bool closed = false;
                    while (i < header.Length)
                    {
                        char c = header[i++];
                        if (c == '\\' && i < header.Length) value.Append(header[i++]);
                        else if (c == '"') { closed = true; break; }
                        else value.Append(c);
                    }
                    if (!closed) return null;
                }
                else
                    while (i < header.Length && header[i] != ',' && header[i] != ' ') value.Append(header[i++]);
                if (values.ContainsKey(name)) return null;
                values[name] = value.ToString();
            }
        }
    }
}

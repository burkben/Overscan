using System.Collections.Generic;

namespace TizenHueSync.Core.Tests
{
    /// <summary>Builds Digest Authorization headers for the API tests.</summary>
    internal static class DigestTestClient
    {
        public static string Nonce(string challenge)
        {
            // The challenge is "Digest ..." with the same syntax as a response header.
            return ApiDigest.Parse(challenge)["nonce"];
        }

        public static string Header(string username, string key, string method, string uri, string nonce,
            int count = 1, string cnonce = "0a4f113b", Dictionary<string, string> overrides = null)
        {
            string nc = count.ToString("x8");
            var values = new Dictionary<string, string>
            {
                ["username"] = username, ["realm"] = ApiDigest.Realm, ["nonce"] = nonce, ["uri"] = uri,
                ["algorithm"] = ApiDigest.Algorithm, ["qop"] = ApiDigest.Qop, ["nc"] = nc, ["cnonce"] = cnonce,
                ["response"] = ApiDigest.Response(ApiDigest.Ha1(username, key), method, uri, nonce, nc, cnonce),
            };
            if (overrides != null) foreach (var o in overrides) { if (o.Value == null) values.Remove(o.Key); else values[o.Key] = o.Value; }
            var parts = new List<string>();
            foreach (var v in values)
                parts.Add(v.Key == "qop" || v.Key == "nc" || v.Key == "algorithm" ? v.Key + "=" + v.Value : v.Key + "=\"" + v.Value + "\"");
            return "Digest " + string.Join(", ", parts);
        }
    }
}

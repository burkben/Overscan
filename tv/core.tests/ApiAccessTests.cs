using System.Collections.Generic;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    /// <summary>Pairing codes, API keys and Digest checks for the TV's local API.</summary>
    public class ApiAccessTests
    {
        private string _stored;
        private double _now = 100;

        private ApiAccess Access() { return new ApiAccess(() => _stored, value => _stored = value, () => _now); }

        private static string Registered(ApiAccess access, string name, out string key)
        {
            Assert.Equal(ApiRegistration.Registered, access.Register(access.OpenPairing(), name, out key, out string username));
            return username;
        }

        private static string Sign(ApiAccess access, string user, string key, string method = "POST", string uri = "/v1/start", int count = 1)
        {
            return DigestTestClient.Header(user, key, method, uri, DigestTestClient.Nonce(access.Challenge()), count);
        }

        [Fact]
        public void CodesAreSixCharactersFromTheReadableAlphabet()
        {
            var access = Access();
            for (int i = 0; i < 50; i++)
            {
                access.ClosePairing();
                string code = access.OpenPairing();
                Assert.Equal(ApiAccess.CodeLength, code.Length);
                Assert.All(code, c => Assert.Contains(c, ApiAccess.CodeAlphabet));
            }
            foreach (char confusable in "0O1I") Assert.DoesNotContain(confusable, ApiAccess.CodeAlphabet);
        }

        [Fact]
        public void TheCodeLivesOnlyWhileTheMenuKeepsRenewingIt()
        {
            var access = Access();
            Assert.Null(access.Code);
            string code = access.OpenPairing();
            _now += 5;
            Assert.Equal(code, access.OpenPairing()); // a poll renews the same code
            _now += 5;
            Assert.Equal(code, access.Code);
            _now += 1.5;
            Assert.Null(access.Code); // the menu stopped polling
            Assert.Equal(ApiRegistration.InvalidCode, access.Register(code, "Late", out _, out _));
            Assert.NotEqual(code, access.OpenPairing());
        }

        [Fact]
        public void ClosingThePageEndsTheCodeAtOnce()
        {
            var access = Access();
            string code = access.OpenPairing();
            access.ClosePairing();
            Assert.Null(access.Code);
            Assert.Equal(ApiRegistration.InvalidCode, access.Register(code, "Phone", out _, out _));
        }

        [Fact]
        public void ACodeRegistersOnceAndTheKeyIsNeverStored()
        {
            var access = Access();
            string code = access.OpenPairing();
            Assert.Equal(ApiRegistration.Registered, access.Register(" " + code.ToLowerInvariant() + " ", "  Home Assistant  ", out string key, out string user));
            Assert.Equal("Home Assistant", user);
            Assert.Equal(user, access.LastRegistered);
            Assert.Equal(43, key.Length);
            Assert.DoesNotContain(key, _stored);
            Assert.DoesNotContain(ApiDigest.Sha256Hex(key), _stored);
            Assert.Contains(ApiDigest.Ha1(user, key), _stored);
            Assert.Null(access.Code); // used up
            Assert.Equal(ApiRegistration.InvalidCode, access.Register(code, "Again", out _, out _));
            Assert.NotEqual(code, access.OpenPairing()); // a fresh code for the next device
            Assert.Equal(user, access.LastRegistered);
        }

        [Fact]
        public void AValidDigestResponseNamesTheDevice()
        {
            var access = Access();
            string user = Registered(access, "Home Assistant", out string key);
            Assert.Equal("Home Assistant", access.Authorize("POST", "/v1/start", Sign(access, user, key), out bool stale));
            Assert.False(stale);
        }

        [Fact]
        public void WrongKeysUsersMethodsOrUrisAreRefused()
        {
            var access = Access();
            string user = Registered(access, "Home Assistant", out string key);
            Assert.Null(access.Authorize("POST", "/v1/start", Sign(access, user, key + "x"), out bool stale));
            Assert.False(stale);
            Assert.Null(access.Authorize("POST", "/v1/start", Sign(access, "home assistant", key), out _));
            Assert.Null(access.Authorize("POST", "/v1/start", Sign(access, user, key, uri: "/v1/stop"), out _));
            Assert.Null(access.Authorize("POST", "/v1/stop", Sign(access, user, key, uri: "/v1/start"), out _));
            Assert.Null(access.Authorize("POST", "/v1/start", Sign(access, user, key, method: "GET"), out _));
            Assert.Null(access.Authorize("POST", "/v1/start", null, out _));
            Assert.Null(access.Authorize("POST", "/v1/start", "Bearer " + key, out _));
            Assert.Null(access.Authorize("POST", "/v1/start", "Basic SG9tZTprZXk=", out _));
        }

        [Theory]
        [InlineData("algorithm", "MD5")]
        [InlineData("algorithm", null)]
        [InlineData("qop", null)]
        [InlineData("qop", "auth-int")]
        [InlineData("realm", "Other")]
        [InlineData("nc", "1")]
        [InlineData("cnonce", "")]
        [InlineData("response", null)]
        public void DigestParametersMustMatchTheChallenge(string name, string value)
        {
            var access = Access();
            string user = Registered(access, "Home Assistant", out string key);
            string nonce = DigestTestClient.Nonce(access.Challenge());
            string header = DigestTestClient.Header(user, key, "POST", "/v1/start", nonce,
                overrides: new Dictionary<string, string> { [name] = value });
            Assert.Null(access.Authorize("POST", "/v1/start", header, out _));
        }

        [Fact]
        public void ANonceIsUsedOncePerRequestCount()
        {
            var access = Access();
            string user = Registered(access, "Home Assistant", out string key);
            string nonce = DigestTestClient.Nonce(access.Challenge());
            string first = DigestTestClient.Header(user, key, "POST", "/v1/start", nonce, 1);
            Assert.NotNull(access.Authorize("POST", "/v1/start", first, out _));
            // A captured request replayed: right key, used counter.
            Assert.Null(access.Authorize("POST", "/v1/start", first, out bool stale));
            Assert.True(stale);
            // The same nonce with the next counter is fine, as clients do.
            Assert.NotNull(access.Authorize("POST", "/v1/stop", DigestTestClient.Header(user, key, "POST", "/v1/stop", nonce, 2), out _));
        }

        [Fact]
        public void UnknownAndExpiredNoncesAreStale()
        {
            var access = Access();
            string user = Registered(access, "Home Assistant", out string key);
            Assert.Null(access.Authorize("POST", "/v1/start", DigestTestClient.Header(user, key, "POST", "/v1/start", "made-up"), out bool stale));
            Assert.True(stale);
            string nonce = DigestTestClient.Nonce(access.Challenge());
            _now += ApiAccess.NonceSeconds;
            Assert.Null(access.Authorize("POST", "/v1/start", DigestTestClient.Header(user, key, "POST", "/v1/start", nonce), out stale));
            Assert.True(stale);
            Assert.Contains("stale=true", access.Challenge(true));
        }

        [Fact]
        public void TheNonceTableIsBounded()
        {
            var access = Access();
            string user = Registered(access, "Home Assistant", out string key);
            string oldest = DigestTestClient.Nonce(access.Challenge());
            for (int i = 0; i < ApiAccess.MaxNonces; i++) { _now += .001; access.Challenge(); }
            Assert.Null(access.Authorize("POST", "/v1/start", DigestTestClient.Header(user, key, "POST", "/v1/start", oldest), out bool stale));
            Assert.True(stale);
        }

        [Fact]
        public void ATakenNameIsRefusedAndKeepsTheCodeAndTheOldKey()
        {
            var access = Access();
            Registered(access, "Home Assistant", out string first);
            string code = access.OpenPairing();
            Assert.Equal(ApiRegistration.NameTaken, access.Register(code, "home assistant", out string key, out string user));
            Assert.Null(key);
            Assert.Null(user);
            Assert.Equal(1, access.ClientCount);
            Assert.Equal(code, access.Code); // not used up: try another name
            Assert.NotNull(access.Authorize("POST", "/v1/start", Sign(access, "Home Assistant", first), out _));
            Assert.Equal(ApiRegistration.Registered, access.Register(code, "Home Assistant 2", out _, out _));
        }

        [Fact]
        public void ANameIsCheckedOnlyAfterTheCode()
        {
            var access = Access();
            Registered(access, "Home Assistant", out _);
            access.OpenPairing();
            // Without the code, a taken name looks like any other attempt.
            Assert.Equal(ApiRegistration.InvalidCode, access.Register("ZZZZZZ", "Home Assistant", out _, out _));
        }

        [Fact]
        public void AFreedNameCanRegisterAgain()
        {
            var access = Access();
            Registered(access, "Home Assistant", out _);
            Assert.True(access.ForgetAll());
            Registered(access, "Home Assistant", out _);
            Assert.Equal(1, access.ClientCount);
        }

        [Fact]
        public void KeysSurviveARestartAndEachDeviceHasItsOwn()
        {
            var first = Access();
            Registered(first, "Home Assistant", out string one);
            Registered(first, "Phone", out string two);
            Assert.NotEqual(one, two);
            var restarted = Access();
            Assert.Equal(2, restarted.ClientCount);
            Assert.Equal("Home Assistant", restarted.Authorize("POST", "/v1/start", Sign(restarted, "Home Assistant", one), out _));
            Assert.Equal("Phone", restarted.Authorize("POST", "/v1/start", Sign(restarted, "Phone", two), out _));
            Assert.Null(restarted.Authorize("POST", "/v1/start", Sign(restarted, "Phone", one), out _));
        }

        [Fact]
        public void RepeatedWrongCodesReplaceTheCode()
        {
            var access = Access();
            string code = access.OpenPairing();
            string wrong = code == "AAAAAA" ? "BBBBBB" : "AAAAAA";
            for (int i = 0; i < ApiAccess.MaxWrongCodes - 1; i++)
                Assert.Equal(ApiRegistration.InvalidCode, access.Register(wrong, "Guess", out _, out _));
            Assert.Equal(code, access.Code);
            access.Register(wrong, "Guess", out _, out _);
            Assert.NotEqual(code, access.Code);
            Assert.Equal(ApiRegistration.InvalidCode, access.Register(code, "Guess", out _, out _));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("Home\tAssistant")]
        [InlineData("Say \"hi\"")]
        [InlineData("back\\slash")]
        [InlineData("user:name")]
        [InlineData("Café")]
        public void NamesArePrintableAsciiUsernames(string name)
        {
            var access = Access();
            string code = access.OpenPairing();
            Assert.Equal(ApiRegistration.InvalidName, access.Register(code, name, out _, out _));
            Assert.Equal(ApiRegistration.InvalidName, access.Register(code, new string('x', ApiAccess.MaxNameLength + 1), out _, out _));
            Assert.Equal(ApiRegistration.Registered, access.Register(code, new string('x', ApiAccess.MaxNameLength), out _, out _));
        }

        [Fact]
        public void ForgettingRemovesEveryDeviceAndItsKey()
        {
            var access = Access();
            Registered(access, "Home Assistant", out string one);
            Registered(access, "Phone", out string two);
            string nonce = DigestTestClient.Nonce(access.Challenge());
            Assert.True(access.ForgetAll());
            Assert.Equal(0, access.ClientCount);
            Assert.Equal("", access.LastRegistered);
            Assert.Equal("[]", _stored);
            Assert.Null(access.Authorize("POST", "/v1/start", DigestTestClient.Header("Home Assistant", one, "POST", "/v1/start", nonce), out bool stale));
            Assert.False(stale);
            Assert.Null(access.Authorize("POST", "/v1/start", Sign(access, "Phone", two), out _));
            Assert.Equal(0, Access().ClientCount); // also after a restart
            Registered(access, "Home Assistant", out _); // and devices can register again
            Assert.Equal(1, access.ClientCount);
        }

        [Fact]
        public void ForgetOneKeepsTheOtherClientsAcrossARestart()
        {
            var access = Access();
            Registered(access, "Home Assistant", out string one);
            Registered(access, "HA settings", out string two);
            Assert.Equal(new[] { "Home Assistant", "HA settings" }, access.ClientNames);
            string oldCode = access.OpenPairing();
            Assert.False(access.Forget(null));
            Assert.False(access.Forget(""));
            Assert.True(access.Forget("HA settings"));
            Assert.True(access.Forget("HA settings"));
            Assert.NotEqual(oldCode, access.Code);
            Assert.Equal("", access.LastRegistered);
            Assert.NotNull(access.Authorize("POST", "/v1/start", Sign(access, "Home Assistant", one), out _));
            Assert.Null(access.Authorize("POST", "/v1/start", Sign(access, "HA settings", two), out _));
            var again = Access();
            Assert.Equal(new[] { "Home Assistant" }, again.ClientNames);
            Assert.NotNull(again.Authorize("POST", "/v1/start", Sign(again, "Home Assistant", one), out _));
            Registered(again, "HA settings", out string replacement);
            Assert.NotEqual(two, replacement);
            Assert.Null(again.Authorize("POST", "/v1/start", Sign(again, "HA settings", two), out _));
        }

        [Fact]
        public void AFailedForgetKeepsTheDevices()
        {
            bool failing = false;
            var access = new ApiAccess(() => _stored, value => { if (failing) throw new System.IO.IOException(); _stored = value; }, () => _now);
            Registered(access, "Home Assistant", out string key);
            failing = true;
            Assert.False(access.Forget("Home Assistant"));
            Assert.False(access.ForgetAll());
            Assert.Equal(1, access.ClientCount);
            Assert.NotNull(access.Authorize("POST", "/v1/start", Sign(access, "Home Assistant", key), out _));
        }

        [Fact]
        public void AFailedSaveIssuesNoKey()
        {
            var access = new ApiAccess(() => null, value => throw new System.IO.IOException(), () => _now);
            string code = access.OpenPairing();
            Assert.Equal(ApiRegistration.NotSaved, access.Register(code, "Home Assistant", out string key, out _));
            Assert.Null(key);
            Assert.Equal(0, access.ClientCount);
        }

        [Fact]
        public void ANewVisitToThePageForgetsTheLastRegistration()
        {
            var access = Access();
            Registered(access, "Home Assistant", out _);
            Assert.Equal("Home Assistant", access.LastRegistered);
            access.ClosePairing();
            access.OpenPairing();
            Assert.Equal("", access.LastRegistered);
        }

        [Fact]
        public void UnreadableOrOldStorageMeansNoDevices()
        {
            _stored = "not json";
            Assert.Equal(0, Access().ClientCount);
            // Entries from the Bearer-key build had no Digest hash.
            _stored = "[{\"name\":\"Old\",\"key_sha256\":\"00\"}]";
            var access = Access();
            Assert.Equal(0, access.ClientCount);
            Registered(access, "Home Assistant", out _);
            Assert.Equal(1, Access().ClientCount);
        }

        [Fact]
        public void TheResponseMatchesTheRfc7616Sha256Example()
        {
            // RFC 7616 section 3.9.1, SHA-256.
            string ha1 = ApiDigest.Sha256Hex("Mufasa:http-auth@example.org:Circle of Life");
            Assert.Equal("753927fa0e85d155564e2e272a28d1802ca10daf4496794697cf8db5856cb6c1",
                ApiDigest.Response(ha1, "GET", "/dir/index.html", "7ypf/xlj9XXwfDPEoM4URrv/xwf94BcCAzFZH4GiTo0v",
                    "00000001", "f2/wE4q74E6zIJEtWaHKaf5wv/H5QzzpXusqGemxURZJ"));
        }

        [Fact]
        public void HeadersWithEscapesAndOddSpacingParse()
        {
            var values = ApiDigest.Parse("digest  username=\"a\\\"b\",realm=\"Overscan\" , nc=00000001,qop=auth");
            Assert.Equal("a\"b", values["username"]);
            Assert.Equal("Overscan", values["realm"]);
            Assert.Equal("00000001", values["nc"]);
            Assert.Equal("auth", values["qop"]);
            Assert.Null(ApiDigest.Parse("Digest username=\"unterminated"));
            Assert.Null(ApiDigest.Parse("Digest a=1, a=2"));
            Assert.Null(ApiDigest.Parse("Bearer xyz"));
        }
    }
}

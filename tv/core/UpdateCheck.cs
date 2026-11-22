using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TizenHueSync.Core
{
    /// <summary>
    /// Tells the menu when a newer Overscan release can be installed. The app
    /// cannot update itself: Apps2Samsung re-signs each release for the TV it
    /// installs on, so this only suggests reinstalling.
    ///
    /// When the menu talks to the service, at most once a day (an hour after a
    /// failed attempt), it reads the public repository's release list from
    /// GitHub. Nothing is sent but that request. It picks the release
    /// Apps2Samsung's catalog would install: the newest stable release with an
    /// Overscan installer, or the newest prerelease while there is no stable
    /// one. A release is announced once it is three hours old, by GitHub's
    /// clock, so the catalog's two-hourly sync has had time to take it.
    /// </summary>
    public sealed class UpdateCheck
    {
        public const string ReleasesUrl = "https://api.github.com/repos/burkben/Overscan/releases?per_page=30";
        public static readonly TimeSpan Interval = TimeSpan.FromDays(1);
        public static readonly TimeSpan Retry = TimeSpan.FromHours(1);
        public static readonly TimeSpan CatalogDelay = TimeSpan.FromHours(3);
        private static readonly Regex Installer = new Regex(@"^Overscan-.*\.tpk$", RegexOptions.CultureInvariant);
        private static readonly Regex Tag = new Regex(@"^[vV]?(\d+(?:\.\d+){1,3})$", RegexOptions.CultureInvariant);

        private readonly object _gate = new object();
        private readonly Func<string> _read;
        private readonly Action<string> _write;
        private readonly Func<HttpMessageHandler> _handler;
        private readonly Func<DateTimeOffset> _now;
        private bool _loaded;
        private DateTimeOffset _next = DateTimeOffset.MinValue;
        private string _version;
        // Why the last attempt in this session failed, for Technical details; null after a success.
        private string _failure;
        private Task _running;

        /// <param name="read">Reads the saved state, or null; may throw.</param>
        /// <param name="write">Saves the state; may throw.</param>
        public UpdateCheck(Func<string> read, Action<string> write,
            Func<HttpMessageHandler> handler = null, Func<DateTimeOffset> now = null)
        {
            _read = read ?? throw new ArgumentNullException(nameof(read));
            _write = write ?? throw new ArgumentNullException(nameof(write));
            _handler = handler ?? (() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
            _now = now ?? (() => DateTimeOffset.UtcNow);
        }

        /// <summary>The announced release if it is newer than <paramref name="installed"/>; otherwise null.</summary>
        public string NewerThan(string installed)
        {
            lock (_gate)
            {
                Load();
                Version known = ParseVersion(_version), current = ParseVersion(installed);
                return known != null && current != null && known > current ? _version : null;
            }
        }

        /// <summary>
        /// One line for Technical details → Timings, so a TV's access to GitHub
        /// can be confirmed without waiting for a newer release.
        /// </summary>
        public string Report(string installed)
        {
            string newer = NewerThan(installed);
            lock (_gate)
            {
                string result = _next == DateTimeOffset.MinValue && _failure == null ? "not done yet"
                    : newer != null ? "v" + newer + " is available"
                    : _version != null ? "up to date (newest release v" + _version + ")"
                    : "no release found";
                return "Update check: " + result + (_failure == null ? "" : "; last attempt failed: " + _failure);
            }
        }

        /// <summary>
        /// Starts a check in the background when one is due and none is
        /// running, and returns it; otherwise returns null. Never blocks.
        /// </summary>
        public Task CheckIfDue(CancellationToken token)
        {
            lock (_gate)
            {
                Load();
                DateTimeOffset now = _now();
                // A clock set back by more than a day would otherwise postpone every check.
                bool due = now >= _next || _next - now > Interval;
                if (!due || (_running != null && !_running.IsCompleted)) return null;
                return _running = Task.Run(() => Check(token));
            }
        }

        /// <summary>
        /// Runs one check on this thread. A failure keeps the last result and
        /// tries again an hour later; nothing is recorded if it is cancelled.
        /// </summary>
        public void Check(CancellationToken token)
        {
            DateTimeOffset started = _now();
            try
            {
                Release[] releases;
                DateTimeOffset serverNow;
                using (var http = new HttpClient(_handler(), true)
                    { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 2 * 1024 * 1024 })
                using (var request = new HttpRequestMessage(HttpMethod.Get, ReleasesUrl))
                {
                    // GitHub refuses API requests without a User-Agent. Nothing in it identifies the TV.
                    request.Headers.UserAgent.ParseAdd("Overscan-TV");
                    request.Headers.Accept.ParseAdd("application/vnd.github+json");
                    using (HttpResponseMessage response = http.SendAsync(request, token).GetAwaiter().GetResult())
                    {
                        if (!response.IsSuccessStatusCode)
                            throw new HttpRequestException("GitHub answered " + (int)response.StatusCode + ".");
                        // Age a release by GitHub's clock, not the TV's.
                        serverNow = response.Headers.Date ?? started;
                        releases = Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                    }
                }
                Release ready = Pick(releases, serverNow, out DateTimeOffset? nextReady);
                lock (_gate)
                {
                    Load();
                    _version = ready?.Text;
                    _failure = null;
                    _next = started + Interval;
                    // A newer release still waiting for the catalog: look again once it is ready.
                    if (nextReady.HasValue)
                    {
                        DateTimeOffset soon = started + (nextReady.Value - serverNow) + TimeSpan.FromMinutes(1);
                        if (soon < _next) _next = soon;
                    }
                    Save();
                }
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                lock (_gate)
                {
                    Load();
                    _failure = Describe(ex);
                    _next = started + Retry;
                    Save();
                }
            }
        }

        internal sealed class Release
        {
            public string Text;
            public Version Version;
            public bool Stable;
            public DateTimeOffset Published;
        }

        /// <summary>Published releases that carry an Overscan installer and a numeric version tag.</summary>
        internal static Release[] Parse(string json)
        {
            if (!(ReadJson(json) is JArray list)) throw new FormatException("GitHub did not return a release list.");
            var releases = new List<Release>();
            foreach (JObject entry in list.OfType<JObject>())
            {
                if (entry["draft"]?.Type != JTokenType.Boolean || (bool)entry["draft"]) continue;
                string tag = entry["tag_name"]?.Type == JTokenType.String ? (string)entry["tag_name"] : null;
                string published = entry["published_at"]?.Type == JTokenType.String ? (string)entry["published_at"] : null;
                Match match = tag == null ? Match.Empty : Tag.Match(tag);
                if (!match.Success || published == null
                    || !DateTimeOffset.TryParse(published, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at))
                    continue;
                bool installer = (entry["assets"] as JArray ?? new JArray()).OfType<JObject>()
                    .Any(asset => asset["name"]?.Type == JTokenType.String && Installer.IsMatch((string)asset["name"]));
                if (!installer) continue;
                releases.Add(new Release
                {
                    Text = match.Groups[1].Value, Version = ParseVersion(match.Groups[1].Value),
                    Stable = entry["prerelease"]?.Type == JTokenType.Boolean && !(bool)entry["prerelease"], Published = at,
                });
            }
            return releases.ToArray();
        }

        /// <summary>
        /// The newest release that is ready to announce, and when the next newer
        /// one will be ready, if any is waiting.
        /// </summary>
        internal static Release Pick(IReadOnlyList<Release> releases, DateTimeOffset now, out DateTimeOffset? nextReady)
        {
            // As the catalog does: once there is a stable release, only stable releases count.
            Release[] pool = releases.Any(r => r.Stable) ? releases.Where(r => r.Stable).ToArray() : releases.ToArray();
            Release ready = pool.Where(r => now - r.Published >= CatalogDelay).OrderByDescending(r => r.Version).FirstOrDefault();
            Release[] waiting = pool.Where(r => now - r.Published < CatalogDelay && (ready == null || r.Version > ready.Version)).ToArray();
            nextReady = waiting.Length == 0 ? (DateTimeOffset?)null : waiting.Min(r => r.Published) + CatalogDelay;
            return ready;
        }

        // The innermost cause, which names a TLS or network problem, kept short.
        private static string Describe(Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            string text = ex.GetType().Name + (string.IsNullOrWhiteSpace(ex.Message) ? "" : ": " + ex.Message.Trim());
            return text.Length <= 80 ? text : text.Substring(0, 79) + "…";
        }

        /// <summary>"1.2.6" or "v1.2.6" as a comparable version; missing parts count as zero.</summary>
        internal static Version ParseVersion(string text)
        {
            Match match = text == null ? Match.Empty : Tag.Match(text);
            if (!match.Success || !Version.TryParse(match.Groups[1].Value, out Version version)) return null;
            return new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
        }

        private void Load()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                string saved = _read();
                if (string.IsNullOrEmpty(saved)) return;
                if (!(ReadJson(saved) is JObject state)) return;
                string next = state["next"]?.Type == JTokenType.String ? (string)state["next"] : null;
                if (next != null && DateTimeOffset.TryParse(next, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at))
                    _next = at;
                string version = state["version"]?.Type == JTokenType.String ? (string)state["version"] : null;
                _version = ParseVersion(version) != null ? version : null;
            }
            catch (Exception) { _next = DateTimeOffset.MinValue; _version = null; }
        }

        // Dates stay strings: Json.NET would otherwise turn them into local DateTimes.
        private static JToken ReadJson(string json)
        {
            using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None, MaxDepth = 32 })
                return JToken.ReadFrom(reader);
        }

        private void Save()
        {
            try
            {
                _write(new JObject
                {
                    ["next"] = _next.ToString("o", CultureInfo.InvariantCulture),
                    ["version"] = _version,
                }.ToString(Formatting.None));
            }
            catch (Exception) { /* The result still holds until the service restarts. */ }
        }
    }
}

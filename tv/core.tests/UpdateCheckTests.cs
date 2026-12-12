using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    /// <summary>
    /// The menu says when a newer release can be installed with Apps2Samsung.
    /// GitHub is replaced by a stand-in: nothing here touches the network.
    /// </summary>
    public class UpdateCheckTests
    {
        private static readonly DateTimeOffset GitHubNow = new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

        private sealed class FakeGitHub : HttpMessageHandler
        {
            public readonly List<HttpRequestMessage> Requests = new List<HttpRequestMessage>();
            public string Body = "[]";
            public HttpStatusCode Status = HttpStatusCode.OK;
            public DateTimeOffset? Date = GitHubNow;
            public ManualResetEventSlim Gate;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                lock (Requests) Requests.Add(request);
                Gate?.Wait(token);
                var response = new HttpResponseMessage(Status) { Content = new StringContent(Body) };
                response.Headers.Date = Date;
                return Task.FromResult(response);
            }
        }

        /// <summary>A release as GitHub lists it, published some hours before GitHub's now.</summary>
        private static JObject Release(string tag, bool prerelease, double hoursOld, string asset = null, bool draft = false)
        {
            return new JObject
            {
                ["tag_name"] = tag, ["draft"] = draft, ["prerelease"] = prerelease,
                ["published_at"] = GitHubNow.AddHours(-hoursOld).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                ["assets"] = new JArray(new JObject { ["name"] = asset ?? "Overscan-" + tag.TrimStart('v') + ".tpk" },
                    new JObject { ["name"] = "SHA256SUMS" }),
            };
        }
        private static string List(params JObject[] releases) { return new JArray(releases).ToString(); }

        private sealed class Harness
        {
            public string Saved;
            public DateTimeOffset Now = GitHubNow; // the TV's clock
            public readonly FakeGitHub GitHub = new FakeGitHub();
            public UpdateCheck Check;
            public Harness() { Restart(); }
            public void Restart() { Check = new UpdateCheck(() => Saved, s => Saved = s, () => GitHub, () => Now); }
            public void Run() { Check.Check(CancellationToken.None); }
            /// <summary>Runs a check if one is due; says whether it did.</summary>
            public bool RunIfDue()
            {
                Task task = Check.CheckIfDue(CancellationToken.None);
                if (task == null) return false;
                Assert.True(task.Wait(5000));
                return true;
            }
        }

        [Fact]
        public void AnnouncesTheReleaseTheCatalogWouldInstallOnceItIsThreeHoursOld()
        {
            var h = new Harness();
            h.GitHub.Body = List(
                Release("v1.2.7", true, 1),                     // too new for the catalog yet
                Release("v1.3.0", true, 10, draft: true),
                Release("v1.2.9", true, 6, asset: "notes.txt"), // nothing to install
                Release("v1.2.6", true, 5),
                Release("v1.2.5", true, 48));
            h.Run();
            Assert.Equal("1.2.6", h.Check.NewerThan("1.2.5"));
            Assert.Null(h.Check.NewerThan("1.2.6"));
            // It looks again once 1.2.7 has been out for three hours, two hours from now.
            h.Now = GitHubNow.AddHours(1.9);
            Assert.False(h.RunIfDue());
            h.Now = h.GitHub.Date.Value.AddHours(2.1);
            h.GitHub.Date = h.Now;
            Assert.True(h.RunIfDue());
            Assert.Equal("1.2.7", h.Check.NewerThan("1.2.5"));
            Assert.Equal(2, h.GitHub.Requests.Count);
        }

        [Fact]
        public void OnceAStableReleaseExistsOnlyStableReleasesCount()
        {
            var h = new Harness();
            h.GitHub.Body = List(Release("v1.2.6", true, 5), Release("v1.2.4", false, 48), Release("v1.2.5", true, 50));
            h.Run();
            Assert.Equal("1.2.4", h.Check.NewerThan("1.2.3"));
            Assert.Null(h.Check.NewerThan("1.2.5")); // the catalog no longer offers prereleases
        }

        [Fact]
        public void VersionsCompareAsNumbersAndOtherTagsAreSkipped()
        {
            var h = new Harness();
            h.GitHub.Body = List(Release("v1.2.9", true, 30), Release("v1.2.10", true, 20),
                Release("v1.3.0-beta", true, 10), Release("latest", true, 10, asset: "Overscan-latest.tpk"));
            h.Run();
            Assert.Equal("1.2.10", h.Check.NewerThan("1.2.9"));
            Assert.Null(h.Check.NewerThan("1.2.10"));
            Assert.Null(h.Check.NewerThan("1.3"));
            Assert.Null(h.Check.NewerThan("not a version"));
            Assert.Equal(new Version(1, 2, 0, 0), UpdateCheck.ParseVersion("v1.2"));
            Assert.Null(UpdateCheck.ParseVersion("1"));
        }

        [Fact]
        public void AFailureKeepsTheLastResultAndTriesAgainAnHourLater()
        {
            var h = new Harness();
            h.GitHub.Body = List(Release("v1.2.6", true, 5));
            h.Run();
            h.Now = GitHubNow.AddDays(1).AddMinutes(1);
            h.GitHub.Status = HttpStatusCode.Forbidden; // for example GitHub's rate limit
            Assert.True(h.RunIfDue());
            Assert.Equal("1.2.6", h.Check.NewerThan("1.2.5"));
            h.Now += TimeSpan.FromMinutes(59);
            Assert.False(h.RunIfDue());
            h.Now += TimeSpan.FromMinutes(2);
            h.GitHub.Status = HttpStatusCode.OK;
            h.GitHub.Body = "{\"message\":\"not a list\"}"; // an answer it cannot read fails the same way
            Assert.True(h.RunIfDue());
            Assert.Equal("1.2.6", h.Check.NewerThan("1.2.5"));
            Assert.Equal(3, h.GitHub.Requests.Count);
        }

        [Fact]
        public void ChecksAtMostOnceADayAndAClockSetBackDoesNotPostponeThem()
        {
            var h = new Harness();
            Assert.True(h.RunIfDue()); // never checked: due now
            Assert.Null(h.Check.NewerThan("1.2.5"));
            h.Now = GitHubNow.AddHours(23);
            Assert.False(h.RunIfDue());
            h.Now = GitHubNow.AddHours(24);
            Assert.True(h.RunIfDue());
            h.Now = GitHubNow.AddDays(-3);
            Assert.True(h.RunIfDue());
            Assert.Equal(3, h.GitHub.Requests.Count);
        }

        [Fact]
        public void TheResultAndTheScheduleSurviveARestart()
        {
            var h = new Harness();
            h.GitHub.Body = List(Release("v1.2.6", true, 5));
            h.Run();
            h.Restart();
            Assert.Equal("1.2.6", h.Check.NewerThan("1.2.5"));
            Assert.False(h.RunIfDue());
            Assert.Single(h.GitHub.Requests);
        }

        [Fact]
        public void AnUnreadableOrFailingStoreNeverBreaksTheMenu()
        {
            var gitHub = new FakeGitHub { Body = List(Release("v1.2.6", true, 5)) };
            var check = new UpdateCheck(() => "not json", _ => throw new InvalidOperationException("storage full"),
                () => gitHub, () => GitHubNow);
            Assert.Null(check.NewerThan("1.2.5"));
            Task task = check.CheckIfDue(CancellationToken.None); // nothing readable saved: due now
            Assert.NotNull(task);
            Assert.True(task.Wait(5000));
            Assert.Equal("1.2.6", check.NewerThan("1.2.5")); // kept although it could not be saved
            var noStorage = new UpdateCheck(() => throw new InvalidOperationException("no storage"), _ => { },
                () => gitHub, () => GitHubNow);
            Assert.Null(noStorage.NewerThan("1.2.5"));
            Assert.NotNull(noStorage.CheckIfDue(CancellationToken.None));
        }

        [Fact]
        public void TheRequestCarriesNothingButAGenericUserAgent()
        {
            var h = new Harness();
            h.Run();
            HttpRequestMessage request = Assert.Single(h.GitHub.Requests);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://api.github.com/repos/burkben/Overscan/releases?per_page=30", request.RequestUri.ToString());
            Assert.Equal(new[] { "Accept", "User-Agent" }, request.Headers.Select(header => header.Key).OrderBy(key => key));
            Assert.Equal("Overscan-TV", request.Headers.UserAgent.ToString());
            Assert.Null(request.Content);
        }

        [Fact]
        public void OnlyOneCheckRunsAtATime()
        {
            var h = new Harness();
            h.GitHub.Gate = new ManualResetEventSlim(false);
            Task first = h.Check.CheckIfDue(CancellationToken.None);
            Assert.NotNull(first);
            Assert.Null(h.Check.CheckIfDue(CancellationToken.None));
            h.GitHub.Gate.Set();
            Assert.True(first.Wait(5000));
            Assert.Single(h.GitHub.Requests);
        }

        [Fact]
        public void ACheckCancelledByTheServiceStoppingRecordsNothing()
        {
            var h = new Harness();
            h.GitHub.Gate = new ManualResetEventSlim(false);
            using var stop = new CancellationTokenSource();
            Task task = h.Check.CheckIfDue(stop.Token);
            stop.Cancel();
            Assert.True(task.Wait(5000));
            Assert.Null(h.Saved);
            h.GitHub.Gate = null;
            Assert.True(h.RunIfDue()); // still due
        }

        [Fact]
        public void AReleaseIsAgedByGitHubsClockWhenItGivesOne()
        {
            var late = new Harness { Now = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero) }; // TV clock years behind
            late.GitHub.Body = List(Release("v1.2.6", true, 5));
            late.Run();
            Assert.Equal("1.2.6", late.Check.NewerThan("1.2.5"));
            // Without GitHub's date the TV's own clock decides: here the release looks an hour old.
            var dateless = new Harness { Now = GitHubNow.AddHours(-4) };
            dateless.GitHub.Date = null;
            dateless.GitHub.Body = List(Release("v1.2.6", true, 5));
            dateless.Run();
            Assert.Null(dateless.Check.NewerThan("1.2.5"));
        }

        [Fact]
        public void TechnicalDetailsSayWhatTheLastCheckFound()
        {
            var h = new Harness();
            Assert.Equal("Update check: not done yet", h.Check.Report("1.2.5"));
            h.Run();
            Assert.Equal("Update check: no release found", h.Check.Report("1.2.5"));
            h.GitHub.Body = List(Release("v1.2.4", true, 30), Release("v1.2.6", true, 5));
            h.Run();
            Assert.Equal("Update check: v1.2.6 is available", h.Check.Report("1.2.5"));
            Assert.Equal("Update check: up to date (newest release v1.2.6)", h.Check.Report("1.2.6"));
            // A TLS or network failure names its innermost cause, briefly.
            var broken = new Harness();
            broken.Check = new UpdateCheck(() => broken.Saved, s => broken.Saved = s,
                () => throw new HttpRequestException("The SSL connection could not be established.",
                    new System.Security.Authentication.AuthenticationException(
                        "The remote certificate is invalid according to the validation procedure: RemoteCertificateChainErrors")),
                () => GitHubNow);
            broken.Run();
            string report = broken.Check.Report("1.2.5");
            Assert.StartsWith("Update check: no release found; last attempt failed: AuthenticationException: The remote certificate", report);
            Assert.True(report.Length <= "Update check: no release found; last attempt failed: ".Length + 80);
            h.GitHub.Status = HttpStatusCode.Forbidden;
            h.Run();
            Assert.Equal("Update check: v1.2.6 is available; last attempt failed: HttpRequestException: GitHub answered 403.",
                h.Check.Report("1.2.5"));
            h.GitHub.Status = HttpStatusCode.OK;
            h.Run();
            Assert.Equal("Update check: v1.2.6 is available", h.Check.Report("1.2.5"));
        }

        [Fact]
        public void TheStatusReplyAndTheMenuShowAnUpdateOnlyWhenThereIsOne()
        {
            var fields = new Dictionary<string, string>();
            PanelProtocol.WriteStatus(fields.Add, true, true, "streaming", "Room", "", null, null);
            Assert.False(fields.ContainsKey("update_version"));
            fields.Clear();
            PanelProtocol.WriteStatus(fields.Add, true, true, "streaming", "Room", "", null, null, updateVersion: "1.2.6");
            Assert.Equal("1.2.6", fields["update_version"]);

            var state = new PanelViewState { Reached = true, Enabled = true, ServiceState = "streaming" };
            Assert.DoesNotContain(PanelScene.Create(new PanelNavigation(), state).Elements, e => e.Id.StartsWith("update"));
            state.UpdateVersion = "1.2.6";
            var home = PanelScene.Create(new PanelNavigation(), state);
            Assert.Equal("Update available", home.Elements.Single(e => e.Id == "update-text").Text);
            // Between the remote hints and the Settings and Help buttons, touching none.
            var chip = home.Elements.Single(e => e.Id == "update-border");
            Assert.True(chip.X + chip.Width < home.Elements.Single(e => e.Id == "settings-border").X);
            Assert.True(chip.X + chip.Width < home.Elements.Single(e => e.Id == "help-border").X);
            Assert.True(home.Elements.Where(e => e.Id.StartsWith("footer") && e.Id != "footer-line").Max(e => e.X + e.Width) < chip.X);

            var nav = new PanelNavigation();
            for (int i = 0; nav.HomeFocus != PanelNavigation.Help && i < 10; i++) nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Accept, state);
            string subtitle = PanelScene.Create(nav, state).Elements.Single(e => e.Id == "page-subtitle").Text;
            Assert.StartsWith("Overscan v" + PanelProtocol.Version + " · v1.2.6 is available", subtitle);
            Assert.Contains("Apps2Samsung", subtitle);
            state.UpdateVersion = "";
            Assert.Equal("Overscan v" + PanelProtocol.Version + " · Free & open source",
                PanelScene.Create(nav, state).Elements.Single(e => e.Id == "page-subtitle").Text);
        }
    }
}

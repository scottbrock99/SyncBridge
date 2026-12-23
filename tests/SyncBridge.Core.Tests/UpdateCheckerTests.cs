using System.Net;
using System.Text.Json;
using SyncBridge.Core;

namespace SyncBridge.Core.Tests;

/// <summary>Uses canned answers; never contacts GitHub.</summary>
public class UpdateCheckerTests
{
    sealed class FakeGitHub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public HttpRequestMessage? Request;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) { Request = r; return answer(r, ct); }
    }

    static HttpResponseMessage Reply(HttpStatusCode code, string body = "{}") => new(code) { Content = new StringContent(body) };
    static string Release(string tag, string? url = null, string? notes = "Notes", bool draft = false, bool pre = false) =>
        JsonSerializer.Serialize(new { tag_name = tag, html_url = url ?? UpdateChecker.ProjectUrl + "/releases/tag/" + tag, body = notes, draft, prerelease = pre });

    static Task<UpdateResult> Check(HttpResponseMessage reply, string current = "1.0.1") => Check((_, _) => Task.FromResult(reply), current);
    static Task<UpdateResult> Check(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer, string current = "1.0.1", TimeSpan? timeout = null) =>
        new UpdateChecker(Version.Parse(current), new FakeGitHub(answer), timeout).CheckAsync();

    [Theory]
    [InlineData("v1.0.2", UpdateStatus.Newer)]
    [InlineData("1.0.10", UpdateStatus.Newer)] // numbers, not text: 10 is more than 9
    [InlineData("V2", UpdateStatus.Newer)]
    [InlineData("1.1", UpdateStatus.Newer)]
    [InlineData("v1.0.9", UpdateStatus.UpToDate)]
    [InlineData("1.0.9.0", UpdateStatus.UpToDate)]
    [InlineData("v1.0.8", UpdateStatus.UpToDate)]
    [InlineData("v0.99.99", UpdateStatus.UpToDate)]
    public async Task ComparesVersionsAsNumbers(string tag, UpdateStatus expected)
    {
        string current = expected == UpdateStatus.Newer && tag == "v1.0.2" ? "1.0.1" : "1.0.9";
        Assert.Equal(expected, (await Check(Reply(HttpStatusCode.OK, Release(tag)), current)).Status);
    }

    [Fact]
    public async Task NewerRelease_GivesVersionNotesAndPage()
    {
        var r = await Check(Reply(HttpStatusCode.OK, Release("v1.2.0", notes: "Fixes <b>things</b>")));
        Assert.Equal("1.2.0", r.Version);
        Assert.Equal("Fixes <b>things</b>", r.Notes); // passed on untouched; the page shows it as text
        Assert.Equal(UpdateChecker.ProjectUrl + "/releases/tag/v1.2.0", r.PageUrl);
    }

    [Fact]
    public async Task MissingNotes_AreFine() =>
        Assert.Equal("", (await Check(Reply(HttpStatusCode.OK, Release("v1.2.0", notes: null)))).Notes);

    [Fact]
    public async Task Request_IsHttps_AndCarriesNothingPersonal()
    {
        var gh = new FakeGitHub((_, _) => Task.FromResult(Reply(HttpStatusCode.NotFound)));
        await new UpdateChecker(new Version(1, 0, 1), gh).CheckAsync();
        Assert.Equal($"https://api.github.com/repos/{UpdateChecker.Repository}/releases/latest", gh.Request!.RequestUri!.AbsoluteUri);
        Assert.Equal("SyncBridge/1.0.1", gh.Request.Headers.UserAgent.ToString());
        Assert.Equal(["Accept", "User-Agent"], gh.Request.Headers.Select(h => h.Key).Order());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task DraftsAndPrereleases_AreIgnored(bool draft, bool pre) =>
        Assert.Equal(UpdateStatus.NoReleases, (await Check(Reply(HttpStatusCode.OK, Release("v9.0.0", draft: draft, pre: pre)))).Status);

    [Fact]
    public async Task NoRepositoryOrRelease()
    {
        var r = await Check(Reply(HttpStatusCode.NotFound));
        Assert.Equal(UpdateStatus.NoReleases, r.Status);
        Assert.Contains("No releases", r.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task RateLimited(HttpStatusCode code)
    {
        var reply = Reply(code);
        reply.Headers.Add("X-RateLimit-Remaining", "0");
        var r = await Check(reply);
        Assert.Equal(UpdateStatus.Failed, r.Status);
        Assert.Contains("too many", r.Message);
    }

    [Fact]
    public async Task ServerError()
    {
        var r = await Check(Reply(HttpStatusCode.BadGateway));
        Assert.Equal(UpdateStatus.Failed, r.Status);
        Assert.Contains("502", r.Message);
    }

    [Fact]
    public async Task Offline()
    {
        var r = await Check((_, _) => throw new HttpRequestException("No such host is known."));
        Assert.Equal(UpdateStatus.Failed, r.Status);
        Assert.Contains("internet connection", r.Message);
    }

    [Fact]
    public async Task Timeout()
    {
        var r = await Check(async (_, ct) => { await Task.Delay(Timeout_, ct); return Reply(HttpStatusCode.OK); }, timeout: TimeSpan.FromMilliseconds(100));
        Assert.Equal(UpdateStatus.Failed, r.Status);
        Assert.Contains("too long", r.Message);
    }
    static readonly TimeSpan Timeout_ = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData("<html>sign in to this wifi</html>")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"tag_name":5}""")]
    [InlineData("""{"tag_name":"nightly"}""")]
    [InlineData("""{"tag_name":"v1.2.3-beta"}""")]
    [InlineData("""{"tag_name":"v99999999999.0"}""")]
    [InlineData("""{"tag_name":"v1.2.3","html_url":7,"body":[],"draft":"no"}""")]
    public async Task OddAnswers_GiveAMessageNotACrash(string body)
    {
        var r = await Check(Reply(HttpStatusCode.OK, body));
        Assert.Equal(UpdateStatus.Failed, r.Status);
        Assert.Contains("didn't understand", r.Message);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("/releases/tag/v1.2.0", true)]
    [InlineData("/../../someone/else", false)]
    [InlineData("/%2e%2e/%2e%2e/someone/else", false)]
    [InlineData("-evil/releases", false)]
    public void OnlyThisProjectsPagesMayOpen(string rest, bool allowed) =>
        Assert.Equal(allowed, UpdateChecker.IsProjectUrl(UpdateChecker.ProjectUrl + rest));

    [Theory]
    [InlineData("http://github.com/{0}/releases")]
    [InlineData("https://github.com.evil.test/{0}/releases")]
    [InlineData("https://evil.test/https://github.com/{0}")]
    [InlineData("https://github.com@evil.test/{0}/releases")]
    [InlineData("https://user@github.com/{0}/releases")]
    [InlineData("https://github.com:8443/{0}/releases")]
    [InlineData("https://github.com/someone/else")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("calc.exe")]
    [InlineData("")]
    [InlineData(null)]
    public void OtherAddressesMayNotOpen(string? url) =>
        Assert.False(UpdateChecker.IsProjectUrl(url?.Replace("{0}", UpdateChecker.Repository)));

    [Fact]
    public async Task ForeignReleasePage_IsReplacedByOurOwn()
    {
        var r = await Check(Reply(HttpStatusCode.OK, Release("v1.2.0", "https://evil.test/setup.exe")));
        Assert.Equal(UpdateChecker.ProjectUrl + "/releases/latest", r.PageUrl);
    }

    [Fact]
    public void AutomaticCheck_IsOffByDefault_AndAtMostDaily()
    {
        var now = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        var s = new AppSettings();
        Assert.False(UpdateChecker.IsDue(s, now));
        s.CheckForUpdates = true;
        Assert.True(UpdateChecker.IsDue(s, now));
        s.LastUpdateCheckUtc = now.AddHours(-23);
        Assert.False(UpdateChecker.IsDue(s, now));
        s.LastUpdateCheckUtc = now.AddHours(-24);
        Assert.True(UpdateChecker.IsDue(s, now));
        s.LastUpdateCheckUtc = now.AddDays(3); // the clock was wrong at the time
        Assert.True(UpdateChecker.IsDue(s, now));
    }

    [Fact]
    public void SettingsFrom100_StillLoad()
    {
        string dir = Path.Combine(Path.GetTempPath(), "sbtest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "settings.json"),
                """{"startWithWindows":true,"startMinimized":true,"closeToTray":true,"notifyOnErrors":false,"schedulesPaused":false,"theme":"dark"}""");
            var s = new DataStore(dir).LoadSettings();
            Assert.Equal("dark", s.Theme); Assert.True(s.StartMinimized); Assert.False(s.NotifyOnErrors);
            Assert.False(s.CheckForUpdates); Assert.Null(s.LastUpdateCheckUtc);
        }
        finally { Directory.Delete(dir, true); }
    }
}

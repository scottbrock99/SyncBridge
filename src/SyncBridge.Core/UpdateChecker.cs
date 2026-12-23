using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SyncBridge.Core;

[JsonConverter(typeof(JsonStringEnumConverter<UpdateStatus>))]
public enum UpdateStatus { UpToDate, Newer, NoReleases, Failed }

/// <summary>What a check found, with a message to show as it is.</summary>
public sealed record UpdateResult(UpdateStatus Status, string Message, string? Version = null, string? Notes = null, string? PageUrl = null);

/// <summary>
/// Asks GitHub for the newest published release. Only reads the version and notes: nothing is downloaded or
/// installed, and nothing about the user or their files is sent.
/// </summary>
public sealed class UpdateChecker
{
    /// <summary>The GitHub owner and repository. Change it here if the project moves.</summary>
    public const string Repository = "scottbrock99/SyncBridge";
    public const string ProjectUrl = "https://github.com/" + Repository;
    const string LatestApi = "https://api.github.com/repos/" + Repository + "/releases/latest";

    readonly HttpClient http;
    readonly Version current;

    public UpdateChecker(Version current, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        this.current = Normalize(current);
        http = new HttpClient(handler ?? new HttpClientHandler()) { Timeout = timeout ?? TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 2_000_000 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SyncBridge/" + this.current.ToString(3)); // GitHub requires one
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    /// <summary>Never throws: every problem comes back as a result with a message.</summary>
    public async Task<UpdateResult> CheckAsync()
    {
        try
        {
            using var reply = await http.GetAsync(LatestApi).ConfigureAwait(false);
            if (reply.StatusCode == HttpStatusCode.NotFound) return NoReleases;
            if (reply.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                return Failed("GitHub has had too many requests from this network. Try again in an hour.");
            if (!reply.IsSuccessStatusCode) return Failed($"GitHub had a problem (error {(int)reply.StatusCode}). Try again later.");
            return Read(await reply.Content.ReadAsStringAsync().ConfigureAwait(false));
        }
        catch (OperationCanceledException) { return Failed("GitHub took too long to answer. Try again later."); }
        catch (HttpRequestException) { return Failed("Couldn't reach GitHub. Check your internet connection and try again."); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or KeyNotFoundException or IOException)
        {
            return Failed("SyncBridge didn't understand GitHub's answer. Try again later.");
        }
    }

    static UpdateResult NoReleases => new(UpdateStatus.NoReleases, "No releases have been published yet.");
    static UpdateResult Failed(string message) => new(UpdateStatus.Failed, message);

    UpdateResult Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var release = doc.RootElement;
        bool Flag(string name) => release.TryGetProperty(name, out var v) && v.GetBoolean();
        string? Text(string name) => release.TryGetProperty(name, out var v) ? v.GetString() : null;

        var latest = ParseTag(release.GetProperty("tag_name").GetString());
        if (Flag("draft") || Flag("prerelease")) return NoReleases;
        if (latest <= current) return new(UpdateStatus.UpToDate, "You have the latest version.");

        string? page = Text("html_url");
        if (!IsProjectUrl(page)) page = ProjectUrl + "/releases/latest";
        string shown = latest.ToString(latest.Revision > 0 ? 4 : 3);
        return new(UpdateStatus.Newer, $"Version {shown} is available.", shown, Text("body")?.Trim() ?? "", page);
    }

    /// <summary>"v1.2.3", "1.2" and "2" all work. Anything else, such as "1.2.3-beta", is refused.</summary>
    static Version ParseTag(string? tag)
    {
        var parts = (tag ?? "").Trim().TrimStart('v', 'V').Split('.');
        if (parts.Length > 4) throw new FormatException();
        var n = new int[4];
        for (int i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out n[i])) throw new FormatException();
        return new Version(n[0], n[1], n[2], n[3]);
    }

    /// <summary>Four parts, so 1.1, 1.1.0 and 1.1.0.0 all count as the same version.</summary>
    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    /// <summary>True only for pages of this project on github.com. Check this before opening anything in the browser.</summary>
    public static bool IsProjectUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort &&
        u.UserInfo.Length == 0 && u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
        (u.AbsolutePath + "/").StartsWith("/" + Repository + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the automatic check should run now: only if it's switched on, and at most once a day.</summary>
    public static bool IsDue(AppSettings s, DateTime nowUtc) =>
        s.CheckForUpdates && (s.LastUpdateCheckUtc is not { } last || last > nowUtc || nowUtc - last >= TimeSpan.FromDays(1));
}

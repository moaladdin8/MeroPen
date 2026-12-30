using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace MeroPen.Services;

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    Failed
}

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    string? LatestVersion = null,
    string? TagName = null,
    string? Error = null);

/// <summary>
/// Checks the public GitHub repository for the latest MeroPen release. Read-only:
/// the app never downloads or executes anything from here. It only compares version
/// numbers and, on request, opens the release page in the default browser.
/// The only network call is an HTTPS GET to api.github.com; no user data is sent.
/// </summary>
public static class UpdateService
{
    public const string ProjectUrl = "https://github.com/moaladdin8/MeroPen";
    public const string ReleasesUrl = ProjectUrl + "/releases";
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/moaladdin8/MeroPen/releases/latest";
    private const int MaxResponseBytes = 512 * 1024;

    public static string CurrentVersion { get; } = ResolveCurrentVersion();

    private static readonly HttpClient Http = CreateHttpClient();

    /// <summary>
    /// Asks GitHub for the latest release and compares it with the running version.
    /// Network failures come back as <see cref="UpdateCheckStatus.Failed"/>; only
    /// cancellation requested through <paramref name="ct"/> throws.
    /// </summary>
    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await Http
                .GetAsync(LatestReleaseApiUrl, HttpCompletionOption.ResponseContentRead, ct)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                DebugLog.Write($"[update] github api http {(int)response.StatusCode}");
                return Failed($"http {(int)response.StatusCode}");
            }

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseLatestRelease(json);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[update] check failed: {ex.GetType().Name}: {ex.Message}");
            return Failed(ex.Message);
        }
    }

    /// <summary>Parses the JSON of GitHub's "latest release" endpoint. Never throws.</summary>
    public static UpdateCheckResult ParseLatestRelease(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Failed("unexpected payload");

            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                return Failed("latest release is a draft");
            if (root.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True)
                return Failed("latest release is a prerelease");

            var tag = root.TryGetProperty("tag_name", out var tagElement) && tagElement.ValueKind == JsonValueKind.String
                ? tagElement.GetString()?.Trim()
                : null;
            if (string.IsNullOrEmpty(tag) || !IsSafeTag(tag))
                return Failed("invalid tag");
            if (!TryParseVersion(tag, out var latest))
                return Failed("unparseable version");

            var display = tag.TrimStart('v', 'V');
            var current = TryParseVersion(CurrentVersion, out var parsedCurrent)
                ? parsedCurrent
                : new Version(0, 0, 0, 0);
            if (latest > current)
                return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, display, tag);
            return new UpdateCheckResult(UpdateCheckStatus.UpToDate, display, tag);
        }
        catch (JsonException)
        {
            return Failed("invalid json");
        }
    }

    /// <summary>Release page for a validated tag, or the releases list as a fallback.</summary>
    public static string GetReleasePageUrl(string tag)
    {
        if (IsSafeTag(tag))
            return $"{ProjectUrl}/releases/tag/{Uri.EscapeDataString(tag)}";
        return ReleasesUrl;
    }

    public static bool OpenReleasePage(string tag) => OpenExternalUrl(GetReleasePageUrl(tag));

    public static bool OpenProjectPage() => OpenExternalUrl(ProjectUrl);

    /// <summary>
    /// Opens an https://github.com URL in the default browser. Only GitHub links are
    /// accepted so nothing outside the project's own pages can be launched from data
    /// we read over the network.
    /// </summary>
    public static bool OpenExternalUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!uri.IsDefaultPort)
            return false;

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[update] open url failed: {ex.Message}");
            ErrorLog.Write("open-url", ex);
            return false;
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = MaxResponseBytes
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"MeroPen/{CurrentVersion}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static UpdateCheckResult Failed(string error)
    {
        DebugLog.Write($"[update] {error}");
        return new UpdateCheckResult(UpdateCheckStatus.Failed, Error: error);
    }

    private static bool IsSafeTag(string tag)
    {
        if (tag.Length is < 1 or > 64)
            return false;
        if (!char.IsAsciiLetterOrDigit(tag[0]))
            return false;
        foreach (var ch in tag)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-'))
                return false;
        }
        return true;
    }

    /// <summary>Parses "v1.2.3", "1.2.3", "1.2.3-beta.1" into a 4-part version.</summary>
    internal static bool TryParseVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var value = text.Trim();
        if (value.StartsWith('v') || value.StartsWith('V'))
            value = value[1..];
        var cut = value.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut >= 0)
            value = value[..cut];
        var parts = value.Split('.');
        if (parts.Length is < 1 or > 4)
            return false;
        foreach (var part in parts)
        {
            if (part.Length is < 1 or > 9)
                return false;
            foreach (var ch in part)
            {
                if (!char.IsAsciiDigit(ch))
                    return false;
            }
        }
        if (!Version.TryParse(value, out var parsed))
            return false;
        version = new Version(
            parsed.Major,
            parsed.Minor,
            Math.Max(0, parsed.Build),
            Math.Max(0, parsed.Revision));
        return true;
    }

    private static string ResolveCurrentVersion()
    {
        try
        {
            var asm = typeof(UpdateService).Assembly;
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                var plus = info.IndexOf('+');
                if (plus >= 0)
                    info = info[..plus];
                if (TryParseVersion(info, out var informational))
                    return $"{informational.Major}.{informational.Minor}.{informational.Build}";
            }
            var ver = asm.GetName().Version;
            if (ver is not null)
                return $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
        }
        catch
        {
            // Fall through to a safe default.
        }
        return "0.0.0";
    }
}

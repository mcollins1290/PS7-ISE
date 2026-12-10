using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace PS7ISE;

public static class AppInfo
{
    public const string Name = "PowerShell 7 ISE";
    public const string RepoOwner = "mcollins1290";
    public const string RepoName = "PS7-ISE";
    public static string RepoUrl => $"https://github.com/{RepoOwner}/{RepoName}";

    public static Version Version { get; } =
        Assembly.GetExecutingAssembly().GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(1, 0, 0);

    public static string VersionText => $"v{Version}";

    /// <summary>True when running from the installed location (updates are installed with the setup program).</summary>
    public static bool IsInstalled =>
        File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));
}

public sealed record UpdateInfo(Version Version, string Tag, string Notes, string DownloadUrl, string AssetName, string PageUrl);

/// <summary>Checks GitHub Releases for a newer version and installs it.</summary>
public static class Updater
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"PS7ISE-Updater/{AppInfo.Version}");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    /// <summary>Returns the latest release if it is newer than this build, otherwise null.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        var url = $"https://api.github.com/repos/{AppInfo.RepoOwner}/{AppInfo.RepoName}/releases/latest";
        using var resp = await Http.GetAsync(url, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // no releases yet
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;

        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest)) return null;
        latest = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build));
        if (latest <= AppInfo.Version) return null;

        string? assetUrl = null, assetName = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            if (name.StartsWith("PS7ISE-Setup", StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                assetName = name;
                assetUrl = a.GetProperty("browser_download_url").GetString();
                break;
            }
        }
        if (assetUrl == null) return null;

        var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        var page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? AppInfo.RepoUrl : AppInfo.RepoUrl;
        return new UpdateInfo(latest, tag, notes, assetUrl, assetName!, page);
    }

    /// <summary>Downloads the setup program to a temp folder and returns its path.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken ct = default)
    {
        var dir = Path.Combine(Path.GetTempPath(), "PS7ISE-Update");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, info.AssetName);

        using var resp = await Http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long? total = resp.Content.Headers.ContentLength;
        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var dst = File.Create(path))
        {
            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                read += n;
                if (total > 0) progress?.Report((double)read / total.Value);
            }
        }
        return path;
    }

    /// <summary>
    /// Starts the setup program silently. It closes this app, installs the new version
    /// and starts it again. The caller should exit right after this returns.
    /// </summary>
    public static void LaunchInstaller(string setupPath)
    {
        Process.Start(new ProcessStartInfo(setupPath,
            "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS")
        {
            UseShellExecute = true,
        });
    }
}

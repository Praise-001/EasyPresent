using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace EasyPresent.Core;

/// <summary>A newer version that has been published.</summary>
public sealed record UpdateInfo(Version Version, string DownloadUrl, long Size, string Sha256, string NotesUrl);

/// <summary>
/// Looks for a newer EasyPresent on its GitHub Releases page, downloads the installer and starts it.
/// The download is checked against the fingerprint GitHub publishes for the file, and is thrown away if it does not match.
/// </summary>
public static class Updater
{
    private const string Project = "Praise-001/EasyPresent";
    private const string InstallerName = "EasyPresent-Setup.exe";
    private const string LatestUrl = "https://api.github.com/repos/" + Project + "/releases/latest";
    public const string HomePage = "https://github.com/" + Project;

    private static readonly HttpClient Http = MakeClient();

    private static HttpClient MakeClient()
    {
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; // each request below sets its own limit
        c.DefaultRequestHeaders.UserAgent.ParseAdd("EasyPresent/" + Current);
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public static Version Current
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    /// <summary>The newer version, or null when this is the newest. Throws when there is no internet connection.</summary>
    public static async Task<UpdateInfo> CheckAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        string json = await Http.GetStringAsync(LatestUrl, limit.Token);
        return Read(json, Current);
    }

    /// <summary>Reads GitHub's answer. Null when it is not newer, or when its installer has not been attached yet.</summary>
    public static UpdateInfo Read(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string tag = Text(root, "tag_name").TrimStart('v', 'V');
        if (!Version.TryParse(tag, out var found) || found.Build < 0) return null;
        found = new Version(found.Major, found.Minor, found.Build);
        if (found <= current) return null;
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;

        foreach (var a in assets.EnumerateArray())
        {
            if (!string.Equals(Text(a, "name"), InstallerName, StringComparison.OrdinalIgnoreCase)) continue;
            string url = Text(a, "browser_download_url");
            string digest = Text(a, "digest");
            if (!url.StartsWith("https://github.com/" + Project + "/releases/", StringComparison.OrdinalIgnoreCase)) return null;
            if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return null;
            long size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out long n) ? n : 0;
            return new UpdateInfo(found, url, size, digest.Substring(7), HomePage + "/releases/latest");
        }
        return null;
    }

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

    /// <summary>Downloads the installer (or finds the one downloaded before) and returns its path. Progress is 0 to 100.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo update, Action<int> progress)
    {
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "EasyPresent");
        Directory.CreateDirectory(folder);
        string target = System.IO.Path.Combine(folder, $"EasyPresent-Setup-{update.Version}.exe");
        if (File.Exists(target) && await MatchesAsync(target, update.Sha256)) return target;

        string part = target + ".part";
        using (var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1)))
        using (var answer = await Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, limit.Token))
        {
            answer.EnsureSuccessStatusCode();
            long total = answer.Content.Headers.ContentLength ?? update.Size;
            await using var incoming = await answer.Content.ReadAsStreamAsync();
            await using var saved = File.Create(part);
            var buffer = new byte[128 * 1024];
            long done = 0;
            int last = -1;
            while (true)
            {
                limit.CancelAfter(TimeSpan.FromMinutes(1)); // give up only when nothing at all arrives for a minute
                int n = await incoming.ReadAsync(buffer, limit.Token);
                if (n == 0) break;
                await saved.WriteAsync(buffer.AsMemory(0, n));
                done += n;
                int percent = total > 0 ? (int)Math.Min(100, done * 100 / total) : 0;
                if (percent != last) progress?.Invoke(last = percent);
            }
        }

        if (!await MatchesAsync(part, update.Sha256))
        {
            File.Delete(part);
            throw new InvalidDataException("The download was damaged on the way.");
        }
        File.Move(part, target, true);
        return target;
    }

    private static async Task<bool> MatchesAsync(string file, string sha256)
    {
        await using var s = File.OpenRead(file);
        byte[] hash = await SHA256.HashDataAsync(s);
        return string.Equals(Convert.ToHexString(hash), sha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Starts the installer. It waits for EasyPresent to close, updates it, and opens it again.</summary>
    public static void Install(string installer)
    {
        Process.Start(new ProcessStartInfo(installer)
        {
            UseShellExecute = true,
            Arguments = "/SP- /SILENT /NORESTART /CLOSEAPPLICATIONS",
        });
    }
}

using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace EasyPresent.Core;

/// <summary>
/// Turns videos Windows cannot play by itself into MP4 once, with the ffmpeg tool installed beside EasyPresent.
/// The MP4 copy is kept, so the wait only happens the first time. The original file is never changed.
/// </summary>
public static class VideoConverter
{
    /// <summary>Kinds of file Windows normally plays without help. Anything else gets its copy made ahead of time.</summary>
    private static readonly string[] PlaysAlready = { ".mp4", ".m4v", ".mov", ".wmv", ".asf", ".avi", ".mpg", ".mpeg" };

    private sealed class Job
    {
        public Task<string> Work;
        public Process Process;
        public Action<int> Progress;
        public bool Background;
    }

    private static readonly Dictionary<string, Job> Jobs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim BackgroundGate = new(1, 1);
    private static volatile bool _stopping;

    public static string FfmpegPath => System.IO.Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");

    public static bool Available => File.Exists(FfmpegPath);

    private static string CacheFolder => System.IO.Path.Combine(Storage.Folder, "converted");

    /// <summary>True for a copy that this class made (so it is never converted again).</summary>
    public static bool IsConvertedFile(string path) =>
        !string.IsNullOrEmpty(path) &&
        string.Equals(System.IO.Path.GetDirectoryName(path), CacheFolder, StringComparison.OrdinalIgnoreCase);

    /// <summary>Where a file made from this video lives. The name changes if the original file changes.</summary>
    private static string CachePathFor(string source, string extension)
    {
        var info = new FileInfo(source);
        string key = source.ToLowerInvariant() + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks;
        string hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key))).Substring(0, 10);
        string name = System.IO.Path.GetFileNameWithoutExtension(source);
        foreach (char c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Replace('#', '_').Replace('%', '_');
        if (name.Length > 60) name = name.Substring(0, 60);
        return System.IO.Path.Combine(CacheFolder, name + "-" + hash + extension);
    }

    /// <summary>The finished MP4 copy, or null if there is none.</summary>
    public static string Cached(string source)
    {
        try
        {
            string p = CachePathFor(source, ".mp4");
            return File.Exists(p) ? p : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The file that really plays: the picture or video itself, or its MP4 copy. Null while that copy has not been made yet.</summary>
    public static string ReadyToPlay(string path)
    {
        string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (MediaItem.ImageExts.Contains(ext)) return path;
        return Cached(path) ?? (PlaysAlready.Contains(ext) ? path : null);
    }

    /// <summary>
    /// Makes the MP4 copy and returns its path, or throws with a readable reason. Asking twice for the same video joins the work
    /// that is already going on. "full" ignores the quick route and any earlier copy. Progress is 0 to 100.
    /// </summary>
    public static Task<string> ConvertAsync(string source, bool full, Action<int> progress, bool background = false)
    {
        if (!Available) throw new InvalidOperationException("The video converter is not installed.");
        if (!full)
        {
            string done = Cached(source);
            if (done != null) return Task.FromResult(done);
        }

        lock (Jobs)
        {
            if (!Jobs.TryGetValue(source, out var job))
            {
                job = new Job { Background = background };
                Jobs[source] = job;
                var mine = job;
                job.Work = Task.Run(() => RunAsync(source, full, mine));
            }
            else if (!background && job.Background)
            {
                // It was being prepared quietly, and now it is wanted on the screen: hurry up.
                job.Background = false;
                try { if (job.Process != null) job.Process.PriorityClass = ProcessPriorityClass.Normal; } catch { /* it just finished */ }
            }
            if (progress != null) job.Progress = progress;
            return job.Work;
        }
    }

    /// <summary>Makes the copy ahead of time, quietly and one video at a time, for kinds of file Windows does not play.</summary>
    public static async Task PrepareAsync(string source)
    {
        string ext = System.IO.Path.GetExtension(source).ToLowerInvariant();
        if (!Available || PlaysAlready.Contains(ext) || !MediaItem.VideoExts.Contains(ext)) return;

        await BackgroundGate.WaitAsync();
        try
        {
            if (!_stopping) await ConvertAsync(source, false, null, background: true);
        }
        catch (Exception ex)
        {
            Storage.Log("Could not prepare " + source + ": " + ex.Message);
        }
        finally
        {
            BackgroundGate.Release();
        }
    }

    /// <summary>Stops any conversion still running, when the app closes.</summary>
    public static void StopAll()
    {
        _stopping = true;
        lock (Jobs)
        {
            foreach (var job in Jobs.Values)
            {
                try { job.Process?.Kill(); } catch { /* already finished */ }
            }
        }
    }

    private static async Task<string> RunAsync(string source, bool full, Job job)
    {
        string part = null;
        try
        {
            Directory.CreateDirectory(CacheFolder);
            string final = CachePathFor(source, ".mp4");
            part = final + ".part.mp4";

            string about = await DescribeAsync(source);
            double seconds = DurationOf(about);
            bool quick = !full && CanCopyPicture(source, about);

            var psi = Command();
            foreach (var a in Arguments(source, part, quick, job.Background)) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("The video converter could not start.");
            lock (Jobs) job.Process = proc;
            try { if (job.Background) proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { /* it just finished */ }

            var errors = proc.StandardError.ReadToEndAsync();
            int last = -1;
            string line;
            while ((line = await proc.StandardOutput.ReadLineAsync()) != null)
            {
                int percent = PercentOf(line, seconds);
                if (percent < 0 || percent == last) continue;
                last = percent;
                job.Progress?.Invoke(percent);
            }
            await proc.WaitForExitAsync();
            string err = await errors;

            if (proc.ExitCode != 0 || !File.Exists(part))
            {
                Storage.Log("ffmpeg failed for " + source + ": " + err);
                throw new InvalidOperationException(err.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() ?? "unknown error");
            }
            File.Move(part, final, true);
            return final;
        }
        catch
        {
            try { if (part != null && File.Exists(part)) File.Delete(part); } catch { /* left for next time */ }
            throw;
        }
        finally
        {
            lock (Jobs)
            {
                job.Process = null;
                Jobs.Remove(source);
            }
        }
    }

    private static ProcessStartInfo Command() => new(FfmpegPath)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardError = true,
        RedirectStandardOutput = true,
        StandardErrorEncoding = Encoding.UTF8,
        StandardOutputEncoding = Encoding.UTF8,
    };

    /// <summary>The ffmpeg command: the picture is H.264 (at most 1920 wide, to stay light) and the sound is AAC.</summary>
    public static List<string> Arguments(string source, string target, bool copyPicture, bool background)
    {
        var a = new List<string>
        {
            "-y", "-nostdin", "-hide_banner", "-loglevel", "error", "-nostats", "-progress", "pipe:1",
            "-fflags", "+genpts", "-i", source,
            "-map", "0:V:0", "-map", "0:a:0?", "-sn", "-dn",
        };
        if (copyPicture)
        {
            a.AddRange(new[] { "-c:v", "copy" });
        }
        else
        {
            a.AddRange(new[]
            {
                "-vf", "scale=trunc(min(1920\\,iw)/2)*2:-2,format=yuv420p",
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "21",
            });
            if (background) a.AddRange(new[] { "-threads", Math.Max(1, Environment.ProcessorCount / 2).ToString(CultureInfo.InvariantCulture) });
        }
        a.AddRange(new[] { "-c:a", "aac", "-b:a", "160k", "-ac", "2", "-movflags", "+faststart", target });
        return a;
    }

    private static async Task<string> DescribeAsync(string source)
    {
        var psi = Command();
        foreach (var a in new[] { "-nostdin", "-hide_banner", "-i", source }) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi);
        if (proc == null) return "";
        var output = proc.StandardOutput.ReadToEndAsync();
        string text = await proc.StandardError.ReadToEndAsync();
        await output;
        await proc.WaitForExitAsync();
        return text;
    }

    private static readonly Regex DurationText = new(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);

    public static double DurationOf(string about)
    {
        var m = DurationText.Match(about ?? "");
        return m.Success
            ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 3600
              + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 60
              + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)
            : 0;
    }

    /// <summary>
    /// MKV, TS, FLV and similar often hold ordinary H.264 that only needs a new wrapper, which takes a second or two.
    /// A file that is an MP4 already is always re-encoded, because its wrapper was not the problem.
    /// </summary>
    public static bool CanCopyPicture(string source, string about)
    {
        string ext = System.IO.Path.GetExtension(source).ToLowerInvariant();
        if (ext is ".mp4" or ".m4v" or ".mov" or ".qt" or ".f4v") return false;
        string video = (about ?? "").Split('\n').FirstOrDefault(l => l.Contains(": Video:") && !l.Contains("attached pic"));
        return video != null && Regex.IsMatch(video, @": Video: h264\b") && Regex.IsMatch(video, @"\byuv420p\b");
    }

    public static int PercentOf(string line, double seconds)
    {
        const string key = "out_time_us=";
        if (seconds <= 0 || line == null || !line.StartsWith(key, StringComparison.Ordinal)) return -1;
        if (!long.TryParse(line.AsSpan(key.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out long us)) return -1;
        return (int)Math.Clamp(us / 1_000_000.0 / seconds * 100, 0, 99);
    }

    /// <summary>A still picture from the video, for its tile, when Windows cannot make one. Null if there is none.</summary>
    public static string StillFrom(string source)
    {
        if (!Available) return null;
        string target = CachePathFor(source, ".jpg");
        if (File.Exists(target)) return target;
        Directory.CreateDirectory(CacheFolder);

        foreach (string at in new[] { "1", "0" }) // a very short clip has nothing at one second
        {
            var psi = new ProcessStartInfo(FfmpegPath) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "-y", "-nostdin", "-loglevel", "quiet", "-ss", at, "-i", source, "-map", "0:V:0", "-frames:v", "1", "-vf", "scale=320:-2", target })
                psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi);
            if (proc == null) return null;
            if (!proc.WaitForExit(20000))
            {
                try { proc.Kill(); } catch { /* it just finished */ }
                return null;
            }
            if (File.Exists(target)) return target;
        }
        return null;
    }
}

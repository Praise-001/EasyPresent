using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace EasyPresent.Core;

// The link between two laptops. The main laptop sends WHAT is showing (the words, the look, which background),
// never a film of its screen, and the second laptop draws it itself. That is what keeps it immediate and sharp.
// This file holds what both sides share. LinkSender.cs is the main laptop, LinkReceiver.cs the second one.

/// <summary>A picture or video that the second laptop needs its own copy of.</summary>
public sealed class LinkFile
{
    /// <summary>Made from the contents, so the same file is never copied twice.</summary>
    public string Id { get; set; } = "";
    public long Size { get; set; }
    public string Ext { get; set; } = "";
    /// <summary>One of LinkRules.Now, Soon and Later.</summary>
    public int Priority { get; set; }
}

/// <summary>Everything the audience sees at one moment. Each change sends all of it, so nothing can get lost or out of step.</summary>
public sealed class LinkScene
{
    /// <summary>Different each time the main laptop starts sending: then the numbers below start again too.</summary>
    public string Session { get; set; } = "";
    public double Width { get; set; }
    public double Height { get; set; }

    // words
    public int TextNumber { get; set; }
    public string Text { get; set; } = "";
    public string Reference { get; set; } = "";
    public bool IsScripture { get; set; }
    public bool Back { get; set; }
    public bool TextVisible { get; set; }

    // look
    public int LookNumber { get; set; }
    public int GlitchNumber { get; set; }
    public bool GlitchOn { get; set; }
    public TextStyleSettings Style { get; set; }
    public ScriptureSettings Scripture { get; set; }
    public GlitchSettings Glitch { get; set; }

    // background
    public LinkFile Background { get; set; }
    public bool BackgroundIsImage { get; set; }
    /// <summary>The main laptop is still looking at the file. The details follow in a moment.</summary>
    public bool BackgroundWaits { get; set; }
    public bool Playing { get; set; }
    public bool Loop { get; set; }
    public bool Fill { get; set; }
    public double Position { get; set; }
    public double Clock { get; set; }

    /// <summary>The PDF or PowerPoint page that covers the screen, or null.</summary>
    public string Page { get; set; }

    public LinkFile Logo { get; set; }
    public bool LogoWaits { get; set; }
    public bool LogoOn { get; set; }

    public bool Black { get; set; }
    public int BlackMs { get; set; }

    public AlertSettings Alert { get; set; }
    public bool AlertOn { get; set; }
    public int AlertNumber { get; set; }
    public string AlertText { get; set; } = "";
}

/// <summary>One message. Kind says which of the other values are used.</summary>
public sealed class LinkMessage
{
    public string Kind { get; set; } = "";

    // hello, auth, ok, no
    public int Proto { get; set; }
    public string Id { get; set; }
    public string Name { get; set; }
    public string Nonce { get; set; }
    public string Proof { get; set; }
    public string Channel { get; set; }
    public string Reason { get; set; }

    // scene, library
    public LinkScene Scene { get; set; }
    public List<LinkFile> Files { get; set; }

    // beat (where the video is) and need (please send this file, from here on)
    public string File { get; set; }
    public double Position { get; set; }
    public double Clock { get; set; }
    public bool Playing { get; set; }
    public long From { get; set; }
    public int Priority { get; set; }
}

public static class LinkRules
{
    /// <summary>Goes up when the two sides would no longer understand each other.</summary>
    public const int Proto = 1;
    public const int Port = 47621;
    public const int FindPort = 47620;
    public const string Question = "EasyPresent, who is sending?";

    // How soon a file is needed.
    public const int Now = 0;
    public const int Soon = 1;
    public const int Later = 2;

    public static string NewCode() => RandomNumberGenerator.GetInt32(100000, 1000000).ToString();

    /// <summary>The digits of a code, however it was typed ("482 913" and "482913" are the same).</summary>
    public static string Digits(string typed) => new string((typed ?? "").Where(char.IsAsciiDigit).ToArray());

    /// <summary>A steady clock in milliseconds. It has nothing to do with the time of day.</summary>
    public static double Clock => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    /// <summary>For work nobody waits for: a connection that closes in the middle of it is not an error.</summary>
    public static void Forget(Task work)
    {
        work.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    /// <summary>True for the errors that only mean "the other laptop has gone".</summary>
    public static bool IsGone(Exception ex) =>
        ex is IOException or SocketException or OperationCanceledException or InvalidOperationException or InvalidDataException or JsonException;
}

/// <summary>Both laptops prove that they know the code without ever sending it.</summary>
public static class LinkSecret
{
    public static string Nonce() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    public static byte[] Key(string code, string nonce) =>
        Rfc2898DeriveBytes.Pbkdf2(code ?? "", Encoding.UTF8.GetBytes(nonce ?? ""), 50000, HashAlgorithmName.SHA256, 32);

    public static string Proof(byte[] key, string who, string channel, string first, string second) =>
        Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(who + "|" + channel + "|" + first + "|" + second)));

    public static bool Same(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a ?? ""), Encoding.UTF8.GetBytes(b ?? ""));
}

public static class LinkJson
{
    private static readonly JsonSerializerOptions Options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static byte[] Write(LinkMessage m) => JsonSerializer.SerializeToUtf8Bytes(m, Options);

    public static LinkMessage Read(byte[] body) =>
        JsonSerializer.Deserialize<LinkMessage>(Encoding.UTF8.GetString(body), Options) ?? throw new InvalidDataException("An empty message.");
}

/// <summary>One connection. Whole messages go in at one end and come out whole at the other.</summary>
public sealed class LinkPipe : IDisposable
{
    public const byte Message = 1;
    public const byte Data = 2;
    public const byte Probe = 3;

    private const int HeadSize = 5;
    private const int Largest = 4 * 1024 * 1024;

    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly byte[] _head = new byte[HeadSize];

    public LinkPipe(TcpClient tcp)
    {
        _tcp = tcp;
        _tcp.NoDelay = true;            // a verse goes out at once, without waiting for more to send with it
        _tcp.SendBufferSize = 64 * 1024; // a big video never fills a long queue in front of anything
        _stream = tcp.GetStream();
    }

    public Task SendAsync(LinkMessage m, CancellationToken ct) => SendAsync(Message, LinkJson.Write(m), ct);

    public async Task SendAsync(byte kind, byte[] body, CancellationToken ct)
    {
        var frame = new byte[HeadSize + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        frame[4] = kind;
        Buffer.BlockCopy(body, 0, frame, HeadSize, body.Length);

        await _writing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(frame.AsMemory(), ct).ConfigureAwait(false);
        }
        finally
        {
            _writing.Release();
        }
    }

    /// <summary>The next message. Gives up when nothing at all arrives for as long as "patience".</summary>
    public async Task<(byte Kind, byte[] Body)> ReadAsync(TimeSpan patience, CancellationToken ct, int largest = Largest)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(patience);
        await _stream.ReadExactlyAsync(_head.AsMemory(), limit.Token).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(_head);
        if (length < 0 || length > largest) throw new InvalidDataException("That is not EasyPresent.");
        var body = new byte[length];
        if (length > 0) await _stream.ReadExactlyAsync(body.AsMemory(), limit.Token).ConfigureAwait(false);
        return (_head[4], body);
    }

    /// <summary>The next message while the two sides are still introducing themselves.</summary>
    public async Task<LinkMessage> ReadGreetingAsync(CancellationToken ct)
    {
        var (kind, body) = await ReadAsync(TimeSpan.FromSeconds(6), ct, 8 * 1024).ConfigureAwait(false);
        if (kind != Message) throw new InvalidDataException("That is not EasyPresent.");
        return LinkJson.Read(body);
    }

    public void Dispose()
    {
        _stream.Dispose();
        _tcp.Dispose();
    }
}

/// <summary>Recognises files by what is in them, and remembers the answer.</summary>
public static class LinkFiles
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, LinkFile> Known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> Places = new(StringComparer.Ordinal);

    private static string KeyOf(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? path + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks : null;
    }

    /// <summary>The answer from before, or null when this file has not been looked at yet. Quick.</summary>
    public static LinkFile Remembered(string path)
    {
        string key = KeyOf(path);
        if (key == null) return null;
        lock (Gate) return Known.TryGetValue(key, out var f) ? f : null;
    }

    /// <summary>Looks at a file: a few megabytes of it at most, however big it is. Null when it cannot be read or is no picture or video.</summary>
    public static LinkFile Describe(string path)
    {
        try
        {
            var before = Remembered(path);
            if (before != null) return before;

            string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (!IsMedia(ext)) return null;
            string key = KeyOf(path);
            if (key == null) return null;
            long size = new FileInfo(path).Length;
            if (size == 0) return null;
            var f = new LinkFile { Id = Fingerprint(path), Size = size, Ext = ext };
            lock (Gate)
            {
                Known[key] = f;
                Places[f.Id] = path;
            }
            return f;
        }
        catch (Exception ex)
        {
            Storage.Log("Link: could not read " + path + ": " + ex.Message);
            return null;
        }
    }

    /// <summary>Where a file is, for files this laptop has offered itself. Null for anything else.</summary>
    public static string PlaceOf(string id)
    {
        lock (Gate) return Places.TryGetValue(id ?? "", out var path) ? path : null;
    }

    public static bool IsMedia(string ext) => MediaItem.VideoExts.Contains(ext) || MediaItem.ImageExts.Contains(ext);

    public static bool IsId(string id) => id != null && id.Length == 32 && id.All(char.IsAsciiHexDigitLower);

    /// <summary>A fingerprint of the size and of the beginning, middle and end. Small files are read completely.</summary>
    public static string Fingerprint(string path)
    {
        const int part = 1024 * 1024;
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long size = s.Length;
        using var sum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sum.AppendData(Encoding.ASCII.GetBytes(size.ToString()));
        var starts = size <= 3L * part
            ? new long[] { 0, part, 2L * part }
            : new long[] { 0, size / 2, size - part };
        var buffer = new byte[part];
        foreach (long start in starts)
        {
            if (start >= size) break;
            s.Position = start;
            int filled = 0;
            while (filled < part)
            {
                int n = s.Read(buffer, filled, part - filled);
                if (n == 0) break;
                filled += n;
            }
            sum.AppendData(buffer, 0, filled);
        }
        return Convert.ToHexString(sum.GetHashAndReset()).Substring(0, 32).ToLowerInvariant();
    }
}

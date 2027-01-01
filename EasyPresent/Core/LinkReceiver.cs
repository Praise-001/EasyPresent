using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace EasyPresent.Core;

/// <summary>A main laptop that can be connected to.</summary>
public sealed class LinkPlace
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Host { get; init; } = "";
    public int Port { get; init; }
    public double Seen { get; set; }

    public override string ToString() => Name;

    /// <summary>Reads an address typed by hand: 192.168.1.20, or 192.168.1.20:47621. Null when nothing was typed.</summary>
    public static LinkPlace FromAddress(string typed)
    {
        typed = (typed ?? "").Trim();
        if (typed.Length == 0) return null;
        int port = LinkRules.Port;
        string host = typed;
        int colon = typed.LastIndexOf(':');
        if (colon > 0 && int.TryParse(typed.Substring(colon + 1), out int p) && p > 0 && p < 65536)
        {
            port = p;
            host = typed.Substring(0, colon);
        }
        return new LinkPlace { Name = host, Host = host, Port = port };
    }
}

/// <summary>Looks for main laptops on the same Wi-Fi, hotspot or network cable. No internet is needed.</summary>
public sealed class LinkFinder : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, LinkPlace> _found = new();

    /// <summary>A laptop appeared or left. Raised on a background thread.</summary>
    public event Action Changed;

    /// <summary>True while there is nothing to look for, because the link is up.</summary>
    public volatile bool Resting;

    public void Start() => LinkRules.Forget(Task.Run(() => RunAsync(_stop.Token)));

    public void Dispose() => _stop.Cancel();

    public List<LinkPlace> Found
    {
        get { lock (_gate) return _found.Values.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); }
    }

    public LinkPlace Find(string id)
    {
        lock (_gate) return _found.TryGetValue(id ?? "", out var p) ? p : null;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        byte[] question = Encoding.ASCII.GetBytes(LinkRules.Question);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var udp = new UdpClient(AddressFamily.InterNetwork);
                udp.EnableBroadcast = true;
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
                var hearing = HearAsync(udp, ct);
                LinkRules.Forget(hearing);
                while (!ct.IsCancellationRequested && !hearing.IsCompleted)
                {
                    if (!Resting)
                    {
                        foreach (var everyone in Everyone())
                        {
                            try { await udp.SendAsync(question.AsMemory(), new IPEndPoint(everyone, LinkRules.FindPort), ct); }
                            catch (SocketException) { /* this network card has no connection right now */ }
                        }
                        DropOld();
                    }
                    await Task.Delay(1000, ct);
                }
            }
            catch (SocketException)
            {
                await Task.Delay(1000, ct);
            }
        }
    }

    private async Task HearAsync(UdpClient udp, CancellationToken ct)
    {
        while (true)
        {
            var heard = await udp.ReceiveAsync(ct);
            LinkMessage m;
            try { m = LinkJson.Read(heard.Buffer); }
            catch (Exception) { continue; } // something else on the network
            if (m.Kind != "here" || string.IsNullOrEmpty(m.Id) || m.From <= 0 || m.From > 65535) continue;

            bool isNew;
            string host = heard.RemoteEndPoint.Address.ToString();
            lock (_gate)
            {
                // A laptop on Wi-Fi and on a cable answers twice: keep the address that was found first while it still answers.
                isNew = !_found.TryGetValue(m.Id, out var known);
                if (isNew || known.Host == host || LinkRules.Clock - known.Seen > 2500)
                    _found[m.Id] = new LinkPlace { Id = m.Id, Name = m.Name ?? host, Host = host, Port = (int)m.From, Seen = LinkRules.Clock };
            }
            if (isNew) Changed?.Invoke();
        }
    }

    private void DropOld()
    {
        bool any = false;
        lock (_gate)
        {
            foreach (var p in _found.Values.Where(p => LinkRules.Clock - p.Seen > 7000).ToList())
            {
                _found.Remove(p.Id);
                any = true;
            }
        }
        if (any) Changed?.Invoke();
    }

    /// <summary>The "everybody here" address of each network this laptop is on.</summary>
    private static List<IPAddress> Everyone()
    {
        var all = new List<IPAddress> { IPAddress.Broadcast };
        foreach (var (address, mask) in MyNetworks())
        {
            byte[] a = address.GetAddressBytes(), m = mask.GetAddressBytes();
            for (int i = 0; i < a.Length; i++) a[i] = (byte)(a[i] | (byte)~m[i]);
            all.Add(new IPAddress(a));
        }
        return all.Distinct().ToList();
    }

    private static List<(IPAddress Address, IPAddress Mask)> MyNetworks()
    {
        var list = new List<(IPAddress Address, IPAddress Mask)>();
        try
        {
            foreach (var card in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (card.OperationalStatus != OperationalStatus.Up || card.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var u in card.GetIPProperties().UnicastAddresses)
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork && u.IPv4Mask != null) list.Add((u.Address, u.IPv4Mask));
            }
        }
        catch (NetworkInformationException)
        {
            // The network is changing at this very moment: there is another look in a second.
        }
        return list;
    }

    /// <summary>The addresses of this laptop, to type on the other one when it cannot be found.</summary>
    public static string MyAddresses() => string.Join("   ", MyNetworks().Select(n => n.Address.ToString()).Distinct());
}

/// <summary>The second laptop's own copies of backgrounds and logos, and the pages that have arrived.</summary>
public sealed class LinkStore
{
    private const long KeepAtMost = 6L * 1024 * 1024 * 1024;
    private const long LeaveFree = 3L * 1024 * 1024 * 1024;
    private const int KeepPages = 12;

    private sealed class Arriving
    {
        public LinkFile File;
        public FileStream Stream;
    }

    private static string Folder => Storage.PathOf("linked");

    private readonly object _gate = new();
    private readonly Dictionary<string, string> _have = new();
    private readonly Dictionary<string, LinkFile> _wanted = new();
    private readonly Dictionary<string, Arriving> _arriving = new();
    private readonly Dictionary<string, MemoryStream> _pageParts = new();
    private readonly Dictionary<string, BitmapSource> _pages = new();
    private readonly Queue<string> _pageOrder = new();

    /// <summary>A file or page is complete. Raised on a background thread.</summary>
    public event Action<string> Arrived;
    /// <summary>A file did not survive the journey and has to be asked for again.</summary>
    public event Action<string> Damaged;

    /// <summary>Notes what is here already: copies from last time, the backgrounds that come with the app, and this laptop's own media.</summary>
    public void Look(List<string> ownMedia)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            TidyUp();
            foreach (var f in Directory.GetFiles(Folder))
            {
                string id = System.IO.Path.GetFileNameWithoutExtension(f);
                if (LinkFiles.IsId(id) && LinkFiles.IsMedia(System.IO.Path.GetExtension(f).ToLowerInvariant())) Note(id, f);
            }
            string starter = System.IO.Path.Combine(AppContext.BaseDirectory, "Backgrounds");
            if (Directory.Exists(starter)) foreach (var f in Directory.GetFiles(starter)) NoteFile(f);
            foreach (var f in ownMedia) if (File.Exists(f)) NoteFile(f);
        }
        catch (Exception ex)
        {
            Storage.Log("Link: " + ex.Message);
        }
    }

    private void NoteFile(string path)
    {
        var f = LinkFiles.Describe(path);
        if (f != null) Note(f.Id, path);
    }

    private void Note(string id, string path)
    {
        lock (_gate) _have.TryAdd(id, path);
        Arrived?.Invoke(id);
    }

    /// <summary>Old copies go first when there are many. Only this folder is ever touched.</summary>
    private static void TidyUp()
    {
        var files = new DirectoryInfo(Folder).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        long total = 0;
        foreach (var f in files)
        {
            total += f.Length;
            if (total <= KeepAtMost) continue;
            try { f.Delete(); } catch { /* still in use: next time */ }
        }
    }

    /// <summary>Where this laptop's copy is, or null when it has none.</summary>
    public string Find(string id)
    {
        lock (_gate)
        {
            if (id == null || !_have.TryGetValue(id, out var path)) return null;
            if (File.Exists(path)) return path;
            _have.Remove(id);
            return null;
        }
    }

    public BitmapSource Page(string id)
    {
        lock (_gate) return id != null && _pages.TryGetValue(id, out var p) ? p : null;
    }

    /// <summary>Gets ready for a file. False when it is here already, or when there is no room for it.</summary>
    public bool Expect(LinkFile f)
    {
        if (f == null || !LinkFiles.IsId(f.Id) || !LinkFiles.IsMedia(f.Ext ?? "") || f.Size <= 0) return false;
        if (Find(f.Id) != null) return false;
        try
        {
            string drive = System.IO.Path.GetPathRoot(Folder);
            if (!string.IsNullOrEmpty(drive) && new DriveInfo(drive).AvailableFreeSpace < f.Size + LeaveFree) return false;
        }
        catch (Exception)
        {
            // The free space is not known: try.
        }
        lock (_gate) _wanted[f.Id] = f;
        return true;
    }

    /// <summary>How much of a file arrived before the connection was lost, so that the rest can follow.</summary>
    public long PartSize(string id)
    {
        lock (_gate)
        {
            if (_arriving.TryGetValue(id, out var a)) return a.Stream.Length;
            if (!_wanted.TryGetValue(id, out var f)) return 0;
            var part = new FileInfo(PartOf(f));
            return part.Exists ? part.Length : 0;
        }
    }

    private static string PartOf(LinkFile f) => System.IO.Path.Combine(Folder, f.Id + ".part");

    /// <summary>Takes in one piece. LinkSender.NextPiece says how it is made up.</summary>
    public void Take(byte[] piece)
    {
        if (piece.Length < 1) return;
        int nameLength = piece[0];
        int head = 1 + nameLength + 16;
        if (piece.Length <= head) return;
        string id = Encoding.ASCII.GetString(piece, 1, nameLength);
        long offset = BinaryPrimitives.ReadInt64LittleEndian(piece.AsSpan(1 + nameLength));
        long total = BinaryPrimitives.ReadInt64LittleEndian(piece.AsSpan(9 + nameLength));
        int count = piece.Length - head;
        if (offset < 0 || total <= 0 || offset + count > total) return;

        bool done = id.StartsWith("page-", StringComparison.Ordinal)
            ? TakePage(id, offset, total, piece, head, count)
            : TakeFile(id, offset, total, piece, head, count);
        if (done) Arrived?.Invoke(id);
    }

    private bool TakePage(string id, long offset, long total, byte[] piece, int head, int count)
    {
        if (total > 32 * 1024 * 1024) return false;
        MemoryStream memory;
        lock (_gate)
        {
            if (_pages.ContainsKey(id)) return false;
            if (offset == 0) _pageParts[id] = new MemoryStream();
            if (!_pageParts.TryGetValue(id, out memory) || memory.Length != offset) return false;
            memory.Write(piece, head, count);
            if (memory.Length < total) return false;
            _pageParts.Remove(id);
        }

        memory.Position = 0;
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.StreamSource = memory;
        picture.EndInit();
        picture.Freeze();
        lock (_gate)
        {
            _pages[id] = picture;
            _pageOrder.Enqueue(id);
            while (_pageOrder.Count > KeepPages) _pages.Remove(_pageOrder.Dequeue());
        }
        return true;
    }

    private bool TakeFile(string id, long offset, long total, byte[] piece, int head, int count)
    {
        lock (_gate)
        {
            if (!_wanted.TryGetValue(id, out var file) || file.Size != total) return false;
            if (!_arriving.TryGetValue(id, out var a))
            {
                Directory.CreateDirectory(Folder);
                a = new Arriving { File = file, Stream = new FileStream(PartOf(file), FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read) };
                _arriving[id] = a;
            }
            if (offset == 0 && a.Stream.Length > 0) a.Stream.SetLength(0);
            if (offset != a.Stream.Length) return false; // a piece from an earlier try
            a.Stream.Position = offset;
            a.Stream.Write(piece, head, count);
            if (offset + count < total) return false;

            a.Stream.Dispose();
            _arriving.Remove(id);
            _wanted.Remove(id);
            string part = PartOf(file);
            if (LinkFiles.Fingerprint(part) != id)
            {
                File.Delete(part);
                Storage.Log("Link: a file arrived damaged.");
                Damaged?.Invoke(id);
                return false;
            }
            string final = System.IO.Path.Combine(Folder, id + file.Ext);
            File.Move(part, final, true);
            _have[id] = final;
            return true;
        }
    }

    /// <summary>The connection closed. Half-finished files stay, and are finished next time.</summary>
    public void Pause()
    {
        lock (_gate)
        {
            foreach (var a in _arriving.Values) a.Stream.Dispose();
            _arriving.Clear();
            _pageParts.Clear();
        }
    }
}

public enum LinkState { Looking, Connected, Lost, WrongCode, OtherVersion }

/// <summary>The second laptop's side of the link: finds the main laptop, connects, listens, and connects again by itself when it has to.</summary>
public sealed class LinkReceiver : IDisposable
{
    private sealed class RefusedException : Exception
    {
        public RefusedException(LinkState state) => State = state;
        public LinkState State { get; }
    }

    private readonly string _id;
    private readonly string _name;
    private readonly string _code;
    private readonly string _mainId;
    private readonly LinkPlace _typed;
    private readonly LinkFinder _finder;
    private readonly LinkStore _store;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _asked = new();
    private LinkPipe _files;
    private LinkPlace _last;
    private bool _wasConnected;
    private double _offset;
    private double _bestTrip = double.MaxValue;

    /// <param name="mainId">The laptop that was chosen from the list, or empty.</param>
    /// <param name="typed">The address that was typed by hand, or null.</param>
    public LinkReceiver(string id, string name, string code, string mainId, LinkPlace typed, LinkFinder finder, LinkStore store)
    {
        _id = id;
        _name = name;
        _code = code;
        _mainId = mainId ?? "";
        _typed = typed;
        _finder = finder;
        _store = store;
        _store.Damaged += file =>
        {
            lock (_gate) _asked.Remove(file);
        };
    }

    // All of these are raised on background threads.
    public event Action<LinkState> StateChanged;
    public event Action<LinkScene> SceneArrived;
    /// <summary>File, position, the main laptop's clock at that moment, and whether it is playing.</summary>
    public event Action<LinkMessage> BeatArrived;
    public event Action MainClosed;

    public LinkState State { get; private set; } = LinkState.Looking;
    public string MainName { get; private set; } = "";
    public string MainId { get; private set; } = "";

    /// <summary>What to add to this laptop's clock to get the main laptop's clock.</summary>
    public double Offset => Volatile.Read(ref _offset);

    public void Start() => LinkRules.Forget(Task.Run(() => RunAsync(_stop.Token)));

    public void Dispose()
    {
        _stop.Cancel();
        _store.Pause();
    }

    private void Report(LinkState state)
    {
        if (_stop.IsCancellationRequested) return;
        State = state;
        StateChanged?.Invoke(state);
    }

    /// <summary>Asks for a file, or hurries it up. Does nothing when it is here or on its way already.</summary>
    public void Want(LinkFile f, int priority)
    {
        if (!_store.Expect(f)) return;
        LinkPipe files;
        lock (_gate)
        {
            files = _files;
            if (files == null) return; // asked again as soon as there is a connection
            if (_asked.TryGetValue(f.Id, out int before) && before <= priority) return;
            _asked[f.Id] = priority;
        }
        var ask = new LinkMessage { Kind = "need", File = f.Id, From = _store.PartSize(f.Id), Priority = priority };
        LinkRules.Forget(files.SendAsync(ask, CancellationToken.None));
    }

    // ------------------------------------------------------------------ connecting

    /// <summary>The chosen laptop where it is now, or where it was a moment ago, or the typed address. Nothing chosen: the first one that is found.</summary>
    private LinkPlace Where()
    {
        if (_mainId.Length > 0) return _finder.Find(_mainId) ?? _last ?? _typed;
        return _last ?? _typed ?? _finder.Found.FirstOrDefault();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        string told = null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var place = Where();
                if (place != null) await FollowAsync(place, ct);
            }
            catch (RefusedException ex)
            {
                Report(ex.State);
                return; // somebody has to do something first
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) return;
                if (!LinkRules.IsGone(ex)) Storage.Log("Link: " + ex);
                else if (told != ex.Message) Storage.Log("Link: " + (told = ex.Message));
            }
            finally
            {
                _finder.Resting = false;
            }

            var now = _wasConnected ? LinkState.Lost : LinkState.Looking;
            if (State != now) Report(now);
            await Task.Delay(400, ct);
        }
    }

    private async Task FollowAsync(LinkPlace place, CancellationToken ct)
    {
        using var life = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var live = await OpenAsync(place, "live", life.Token);
        using var files = await OpenAsync(place, "files", life.Token);
        lock (_gate)
        {
            _asked.Clear();
            _files = files;
        }
        _last = place;
        _wasConnected = true;
        _bestTrip = double.MaxValue;
        _finder.Resting = true;
        Report(LinkState.Connected);
        try
        {
            var jobs = new[]
            {
                HearLiveAsync(live, life.Token),
                HearFilesAsync(files, life.Token),
                AskTimeAsync(live, 100, life.Token),
                AskTimeAsync(files, 1000, life.Token),
            };
            foreach (var j in jobs) LinkRules.Forget(j);
            await await Task.WhenAny(jobs);
        }
        finally
        {
            life.Cancel();
            lock (_gate) _files = null;
            _store.Pause();
        }
    }

    private async Task<LinkPipe> OpenAsync(LinkPlace place, string channel, CancellationToken ct)
    {
        var tcp = new TcpClient(AddressFamily.InterNetwork);
        LinkPipe pipe = null;
        try
        {
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(3));
                await tcp.ConnectAsync(place.Host, place.Port, limit.Token);
            }
            pipe = new LinkPipe(tcp);
            var hello = await pipe.ReadGreetingAsync(ct);
            if (hello.Kind != "hello") throw new InvalidDataException("That is not EasyPresent.");
            if (hello.Proto != LinkRules.Proto) throw new RefusedException(LinkState.OtherVersion);

            string nonce = LinkSecret.Nonce();
            byte[] key = LinkSecret.Key(_code, hello.Nonce);
            await pipe.SendAsync(new LinkMessage
            {
                Kind = "auth",
                Proto = LinkRules.Proto,
                Id = _id,
                Name = _name,
                Channel = channel,
                Nonce = nonce,
                Proof = LinkSecret.Proof(key, "screen", channel, hello.Nonce, nonce),
            }, ct);

            var answer = await pipe.ReadGreetingAsync(ct);
            if (answer.Kind == "no") throw new RefusedException(answer.Reason == "version" ? LinkState.OtherVersion : LinkState.WrongCode);
            // The main laptop has to know the code too. Otherwise anyone on the network could put things on this screen.
            if (answer.Kind != "ok" || !LinkSecret.Same(answer.Proof, LinkSecret.Proof(key, "main", channel, nonce, hello.Nonce)))
                throw new RefusedException(LinkState.WrongCode);

            MainId = hello.Id ?? "";
            MainName = string.IsNullOrWhiteSpace(hello.Name) ? place.Name : hello.Name;
            return pipe;
        }
        catch
        {
            pipe?.Dispose();
            tcp.Dispose();
            throw;
        }
    }

    // ------------------------------------------------------------------ listening

    private async Task HearLiveAsync(LinkPipe pipe, CancellationToken ct)
    {
        while (true)
        {
            // The main laptop answers ten times a second, so three silent seconds mean that it has gone.
            var (kind, body) = await pipe.ReadAsync(TimeSpan.FromSeconds(3), ct);
            if (kind == LinkPipe.Probe)
            {
                if (body.Length == 16) CompareClocks(body);
                continue;
            }
            if (kind != LinkPipe.Message) continue;

            var m = LinkJson.Read(body);
            switch (m.Kind)
            {
                case "scene" when m.Scene != null:
                    SceneArrived?.Invoke(m.Scene);
                    break;
                case "beat":
                    BeatArrived?.Invoke(m);
                    break;
                case "library" when m.Files != null:
                    foreach (var f in m.Files)
                        if (f != null) Want(f, Math.Clamp(f.Priority, LinkRules.Soon, LinkRules.Later));
                    break;
                case "bye":
                    MainClosed?.Invoke();
                    return;
            }
        }
    }

    private async Task HearFilesAsync(LinkPipe pipe, CancellationToken ct)
    {
        while (true)
        {
            var (kind, body) = await pipe.ReadAsync(TimeSpan.FromSeconds(10), ct);
            if (kind != LinkPipe.Data) continue;
            try
            {
                _store.Take(body);
            }
            catch (Exception ex)
            {
                Storage.Log("Link: a file could not be kept: " + ex.Message);
            }
        }
    }

    private static async Task AskTimeAsync(LinkPipe pipe, int every, CancellationToken ct)
    {
        while (true)
        {
            var ask = new byte[8];
            BinaryPrimitives.WriteDoubleLittleEndian(ask, LinkRules.Clock);
            await pipe.SendAsync(LinkPipe.Probe, ask, ct);
            await Task.Delay(every, ct);
        }
    }

    /// <summary>The quickest answers tell best how far apart the two clocks are.</summary>
    private void CompareClocks(byte[] body)
    {
        double now = LinkRules.Clock;
        double asked = BinaryPrimitives.ReadDoubleLittleEndian(body);
        double theirs = BinaryPrimitives.ReadDoubleLittleEndian(body.AsSpan(8));
        double trip = now - asked;
        if (trip < 0) return;
        _bestTrip += 0.02; // old measurements slowly count for less
        if (trip > _bestTrip) return;
        _bestTrip = trip;
        Volatile.Write(ref _offset, theirs + trip / 2 - now);
    }
}

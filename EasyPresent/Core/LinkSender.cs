using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace EasyPresent.Core;

/// <summary>
/// The main laptop's side of the link. It answers laptops that look for it, lets in those that know the code,
/// and passes on every change. Each second laptop has two connections: one only for what is showing, and one for
/// files, so a large video on its way never holds up a verse.
/// </summary>
public sealed class LinkSender : IDisposable
{
    private const int MostScreens = 8;
    private const int ChunkSize = 64 * 1024;

    private sealed class Screen
    {
        public string Id;
        public string Name;
        public LinkPipe Pipe;
        public CancellationTokenSource Life;
        /// <summary>Only the newest scene counts: when a laptop is slow, the ones in between are skipped.</summary>
        public readonly Channel<byte[]> Scenes =
            Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
    }

    private sealed class Parcel
    {
        public string Id;
        public int Priority;
        public long Offset;
        public long Total;
        public byte[] Bytes;
        public FileStream File;
    }

    private sealed class Courier
    {
        public readonly List<Parcel> Parcels = new();
        public readonly HashSet<string> Pages = new();
        public readonly SemaphoreSlim Bell = new(0);
    }

    private sealed class Page
    {
        public string Id;
        public int Priority;
        public volatile byte[] Bytes;
    }

    private readonly string _id;
    private readonly string _name;
    private volatile string _code;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _checking = new(1, 1);

    private readonly object _gate = new();
    private readonly List<Screen> _screens = new();
    private readonly List<Courier> _couriers = new();
    private readonly List<Page> _pages = new();
    private readonly ConditionalWeakTable<BitmapSource, Page> _pageOf = new();
    private byte[] _scene;
    private byte[] _library;
    private string _libraryIds = "";
    private double _lastScene;
    private int _pageCount;
    private int _port;
    private TcpListener _listener;

    public LinkSender(string id, string name, string code)
    {
        _id = id;
        _name = name;
        _code = code;
    }

    public string Session { get; } = LinkSecret.Nonce().Substring(0, 8).ToLowerInvariant();

    /// <summary>A laptop joined or left. Raised on a background thread.</summary>
    public event Action Changed;

    public List<string> Names
    {
        get { lock (_gate) return _screens.Select(s => s.Name).ToList(); }
    }

    public void UseCode(string code) => _code = code;

    public void Start()
    {
        _listener = new TcpListener(IPAddress.Any, LinkRules.Port);
        try
        {
            _listener.Start();
        }
        catch (SocketException)
        {
            _listener = new TcpListener(IPAddress.Any, 0); // another program has that number: any other will do
            _listener.Start();
        }
        _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        LinkRules.Forget(Task.Run(() => AcceptAsync(_stop.Token)));
        LinkRules.Forget(Task.Run(() => AnswerAsync(_stop.Token)));
    }

    // ------------------------------------------------------------------ what the window calls

    /// <summary>Passes on what is showing now. Never waits.</summary>
    public void Publish(LinkScene scene)
    {
        byte[] body = LinkJson.Write(new LinkMessage { Kind = "scene", Scene = scene });
        lock (_gate)
        {
            _scene = body;
            _lastScene = LinkRules.Clock;
            foreach (var s in _screens) s.Scenes.Writer.TryWrite(body);
        }
    }

    /// <summary>Tells the second laptops where the background video is, so that theirs stays in step.</summary>
    public void Beat(string file, double position, bool playing)
    {
        byte[] body = LinkJson.Write(new LinkMessage { Kind = "beat", File = file, Position = position, Playing = playing, Clock = LinkRules.Clock });
        foreach (var s in Screens()) Tell(s, body);
    }

    /// <summary>Files that will probably be wanted, so that they are there already when they are.</summary>
    public void OfferLibrary(List<LinkFile> files)
    {
        string ids = string.Join(",", files.Select(f => f.Id + f.Priority));
        byte[] body;
        lock (_gate)
        {
            if (ids == _libraryIds) return;
            _libraryIds = ids;
            _library = body = LinkJson.Write(new LinkMessage { Kind = "library", Files = files });
        }
        foreach (var s in Screens()) Tell(s, body);
    }

    /// <summary>The name of a PDF or PowerPoint page. The picture itself goes to the second laptops straight away.</summary>
    public string OfferPage(BitmapSource picture, int priority)
    {
        if (picture == null) return null;
        Page page;
        lock (_gate)
        {
            if (!_pageOf.TryGetValue(picture, out page))
            {
                page = new Page { Id = "page-" + Session + "-" + (++_pageCount), Priority = priority };
                _pageOf.Add(picture, page);
                _pages.Add(page);
                while (_pages.Count > 8) _pages.RemoveAt(0);
                var mine = page;
                LinkRules.Forget(Task.Run(() => EncodePage(picture, mine)));
                return page.Id;
            }
        }
        page.Priority = Math.Min(page.Priority, priority);
        if (page.Bytes != null) Hand(page);
        return page.Id;
    }

    private void EncodePage(BitmapSource picture, Page page)
    {
        try
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = 93 };
            encoder.Frames.Add(BitmapFrame.Create(picture));
            using var memory = new MemoryStream();
            encoder.Save(memory);
            page.Bytes = memory.ToArray();
            Hand(page);
        }
        catch (Exception ex)
        {
            Storage.Log("Link: could not pass on a page: " + ex.Message);
        }
    }

    private void Hand(Page page)
    {
        List<Courier> couriers;
        lock (_gate) couriers = _couriers.ToList();
        foreach (var c in couriers) HandTo(c, page, page.Priority);
    }

    private static void HandTo(Courier c, Page page, int priority)
    {
        lock (c.Parcels)
        {
            if (c.Pages.Add(page.Id))
                c.Parcels.Add(new Parcel { Id = page.Id, Priority = priority, Bytes = page.Bytes, Total = page.Bytes.Length });
            else
                foreach (var p in c.Parcels)
                    if (p.Id == page.Id) p.Priority = Math.Min(p.Priority, priority);
        }
        c.Bell.Release();
    }

    private static void Tell(Screen s, byte[] body)
    {
        try { LinkRules.Forget(s.Pipe.SendAsync(LinkPipe.Message, body, s.Life.Token)); }
        catch (ObjectDisposedException) { /* it left a moment ago */ }
    }

    private List<Screen> Screens()
    {
        lock (_gate) return _screens.ToList();
    }

    /// <summary>Says goodbye, so the second laptops go black instead of waiting, and closes everything.</summary>
    public void Dispose()
    {
        try
        {
            var bye = LinkJson.Write(new LinkMessage { Kind = "bye" });
            var goodbyes = Screens().Select(s => Task.Run(() => s.Pipe.SendAsync(LinkPipe.Message, bye, s.Life.Token))).ToArray();
            if (goodbyes.Length > 0) Task.WaitAll(goodbyes, 400);
        }
        catch (Exception)
        {
            // They had already gone.
        }
        _stop.Cancel();
        _listener?.Stop();
    }

    // ------------------------------------------------------------------ being found

    /// <summary>Answers "who is sending?" from laptops on the same network.</summary>
    private async Task AnswerAsync(CancellationToken ct)
    {
        byte[] answer = LinkJson.Write(new LinkMessage { Kind = "here", Proto = LinkRules.Proto, Id = _id, Name = _name, From = _port });
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var udp = new UdpClient(AddressFamily.InterNetwork);
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, LinkRules.FindPort));
                while (!ct.IsCancellationRequested)
                {
                    var asked = await udp.ReceiveAsync(ct);
                    if (Encoding.ASCII.GetString(asked.Buffer) != LinkRules.Question) continue;
                    await udp.SendAsync(answer.AsMemory(), asked.RemoteEndPoint, ct);
                }
            }
            catch (SocketException)
            {
                // The network changed, or a laptop that asked has gone: open it again.
                await Task.Delay(500, ct);
            }
        }
    }

    // ------------------------------------------------------------------ letting laptops in

    private async Task AcceptAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var tcp = await _listener.AcceptTcpClientAsync(ct);
                LinkRules.Forget(Task.Run(() => ServeAsync(tcp, ct)));
            }
            catch (SocketException ex)
            {
                Storage.Log("Link: " + ex.Message);
                await Task.Delay(300, ct);
            }
        }
    }

    private async Task ServeAsync(TcpClient tcp, CancellationToken stop)
    {
        using var life = CancellationTokenSource.CreateLinkedTokenSource(stop);
        LinkPipe pipe = null;
        try
        {
            pipe = new LinkPipe(tcp);
            string nonce = LinkSecret.Nonce();
            await pipe.SendAsync(new LinkMessage { Kind = "hello", Proto = LinkRules.Proto, Id = _id, Name = _name, Nonce = nonce }, life.Token);
            var auth = await pipe.ReadGreetingAsync(life.Token);
            if (auth.Kind != "auth") return;
            if (auth.Proto != LinkRules.Proto)
            {
                await pipe.SendAsync(new LinkMessage { Kind = "no", Reason = "version" }, life.Token);
                return;
            }

            byte[] key = await CheckAsync(auth, nonce, life.Token);
            if (key == null)
            {
                await pipe.SendAsync(new LinkMessage { Kind = "no", Reason = "code" }, life.Token);
                return;
            }
            bool files = auth.Channel == "files";
            if (!files && Screens().Count >= MostScreens) return;
            await pipe.SendAsync(new LinkMessage { Kind = "ok", Proof = LinkSecret.Proof(key, "main", auth.Channel, auth.Nonce, nonce) }, life.Token);

            if (files) await CarryAsync(pipe, life);
            else await LeadAsync(pipe, auth, life);
        }
        catch (Exception ex)
        {
            if (!LinkRules.IsGone(ex)) Storage.Log("Link: " + ex);
        }
        finally
        {
            life.Cancel();
            pipe?.Dispose();
            tcp.Dispose();
        }
    }

    /// <summary>The key when the code was right, or null. Wrong codes are answered slowly and one at a time, so guessing gets nowhere.</summary>
    private async Task<byte[]> CheckAsync(LinkMessage auth, string nonce, CancellationToken ct)
    {
        await _checking.WaitAsync(ct);
        try
        {
            byte[] key = LinkSecret.Key(_code, nonce);
            if (LinkSecret.Same(auth.Proof, LinkSecret.Proof(key, "screen", auth.Channel, nonce, auth.Nonce))) return key;
            await Task.Delay(700, ct);
            return null;
        }
        finally
        {
            _checking.Release();
        }
    }

    // ------------------------------------------------------------------ the connection for what is showing

    private async Task LeadAsync(LinkPipe pipe, LinkMessage auth, CancellationTokenSource life)
    {
        var screen = new Screen { Id = auth.Id ?? "", Name = string.IsNullOrWhiteSpace(auth.Name) ? "Laptop" : auth.Name, Pipe = pipe, Life = life };
        byte[] scene, library;
        List<Screen> old;
        lock (_gate)
        {
            old = _screens.Where(s => s.Id == screen.Id).ToList(); // it lost the connection and came back before we noticed
            foreach (var s in old) _screens.Remove(s);
            _screens.Add(screen);
            scene = _scene;
            library = _library;
        }
        foreach (var s in old) End(s.Life);
        Changed?.Invoke();
        try
        {
            if (scene != null) await pipe.SendAsync(LinkPipe.Message, scene, life.Token);
            if (library != null) await pipe.SendAsync(LinkPipe.Message, library, life.Token);
            var sending = PumpAsync(screen, life.Token);
            var hearing = HearAsync(pipe, null, life.Token);
            LinkRules.Forget(sending);
            LinkRules.Forget(hearing);
            await await Task.WhenAny(sending, hearing);
        }
        finally
        {
            lock (_gate) _screens.Remove(screen);
            Changed?.Invoke();
        }
    }

    private static void End(CancellationTokenSource life)
    {
        try { life.Cancel(); }
        catch (ObjectDisposedException) { /* it had ended already */ }
    }

    private static async Task PumpAsync(Screen screen, CancellationToken ct)
    {
        while (true)
        {
            byte[] scene = await screen.Scenes.Reader.ReadAsync(ct);
            await screen.Pipe.SendAsync(LinkPipe.Message, scene, ct);
        }
    }

    /// <summary>
    /// Listens to a second laptop. It asks for the time again and again: that keeps the two clocks compared, keeps the Wi-Fi
    /// card of that laptop from dozing off between slides, and shows that it is still there.
    /// </summary>
    private async Task HearAsync(LinkPipe pipe, Courier courier, CancellationToken ct)
    {
        while (true)
        {
            var (kind, body) = await pipe.ReadAsync(TimeSpan.FromSeconds(8), ct);
            if (kind == LinkPipe.Probe && body.Length == 8)
            {
                var reply = new byte[16];
                Buffer.BlockCopy(body, 0, reply, 0, 8);
                BinaryPrimitives.WriteDoubleLittleEndian(reply.AsSpan(8), LinkRules.Clock);
                await pipe.SendAsync(LinkPipe.Probe, reply, ct);
            }
            else if (kind == LinkPipe.Message && courier != null)
            {
                var m = LinkJson.Read(body);
                if (m.Kind == "need") Fetch(courier, m);
            }
        }
    }

    // ------------------------------------------------------------------ the connection for files

    private async Task CarryAsync(LinkPipe pipe, CancellationTokenSource life)
    {
        var courier = new Courier();
        List<Page> pages;
        lock (_gate)
        {
            _couriers.Add(courier);
            pages = _pages.Where(p => p.Bytes != null).ToList();
        }
        try
        {
            // The newest page first: it is the one that is showing, or the next one.
            for (int i = pages.Count - 1; i >= 0; i--) HandTo(courier, pages[i], i >= pages.Count - 2 ? LinkRules.Now : LinkRules.Soon);
            var carrying = DeliverAsync(pipe, courier, life.Token);
            var hearing = HearAsync(pipe, courier, life.Token);
            LinkRules.Forget(carrying);
            LinkRules.Forget(hearing);
            await await Task.WhenAny(carrying, hearing);
        }
        finally
        {
            lock (_gate) _couriers.Remove(courier);
            lock (courier.Parcels)
            {
                foreach (var p in courier.Parcels) p.File?.Dispose();
                courier.Parcels.Clear();
            }
        }
    }

    /// <summary>A second laptop asked for a file. Only files this laptop has offered can be asked for.</summary>
    private static void Fetch(Courier courier, LinkMessage m)
    {
        string path = LinkFiles.PlaceOf(m.File);
        if (path == null) return;
        int priority = Math.Clamp(m.Priority, LinkRules.Now, LinkRules.Later);
        lock (courier.Parcels)
        {
            var same = courier.Parcels.FirstOrDefault(p => p.Id == m.File);
            if (same != null)
            {
                same.Priority = Math.Min(same.Priority, priority);
            }
            else
            {
                try
                {
                    var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    long from = m.From > 0 && m.From < file.Length ? m.From : 0; // carry on where it stopped last time
                    courier.Parcels.Add(new Parcel { Id = m.File, Priority = priority, File = file, Total = file.Length, Offset = from });
                }
                catch (Exception ex)
                {
                    Storage.Log("Link: could not open " + path + ": " + ex.Message);
                    return;
                }
            }
        }
        courier.Bell.Release();
    }

    /// <summary>Sends files a piece at a time, always from the one that is needed soonest.</summary>
    private async Task DeliverAsync(LinkPipe pipe, Courier courier, CancellationToken ct)
    {
        while (true)
        {
            Parcel parcel;
            lock (courier.Parcels) parcel = courier.Parcels.OrderBy(p => p.Priority).FirstOrDefault();
            if (parcel == null)
            {
                await courier.Bell.WaitAsync(ct);
                continue;
            }

            bool calm = parcel.Priority >= LinkRules.Later;
            if (calm && LinkRules.Clock - Volatile.Read(ref _lastScene) < 400)
            {
                await courier.Bell.WaitAsync(150, ct); // something is happening on the screen: that comes first
                continue;
            }

            byte[] piece = NextPiece(parcel, out bool last);
            if (piece != null) await pipe.SendAsync(LinkPipe.Data, piece, ct);
            if (piece == null || last)
            {
                parcel.File?.Dispose();
                lock (courier.Parcels) courier.Parcels.Remove(parcel);
            }
            if (calm) await courier.Bell.WaitAsync(35, ct); // files for later never use the whole network
        }
    }

    /// <summary>One piece of a file: the length of its name, its name, where the piece belongs, the full size, and the piece.</summary>
    private static byte[] NextPiece(Parcel p, out bool last)
    {
        last = true;
        try
        {
            int count = (int)Math.Min(ChunkSize, p.Total - p.Offset);
            if (count <= 0) return null;
            byte[] name = Encoding.ASCII.GetBytes(p.Id);
            int head = 1 + name.Length + 16;
            var piece = new byte[head + count];
            piece[0] = (byte)name.Length;
            Buffer.BlockCopy(name, 0, piece, 1, name.Length);
            BinaryPrimitives.WriteInt64LittleEndian(piece.AsSpan(1 + name.Length), p.Offset);
            BinaryPrimitives.WriteInt64LittleEndian(piece.AsSpan(9 + name.Length), p.Total);
            if (p.Bytes != null)
            {
                Buffer.BlockCopy(p.Bytes, (int)p.Offset, piece, head, count);
            }
            else
            {
                p.File.Position = p.Offset;
                int filled = 0;
                while (filled < count)
                {
                    int n = p.File.Read(piece, head + filled, count - filled);
                    if (n == 0) return null; // the file became shorter
                    filled += n;
                }
            }
            p.Offset += count;
            last = p.Offset >= p.Total;
            return piece;
        }
        catch (ObjectDisposedException)
        {
            return null; // the connection closed meanwhile
        }
        catch (Exception ex)
        {
            Storage.Log("Link: a file could not be read: " + ex.Message);
            return null;
        }
    }
}

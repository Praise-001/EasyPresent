using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace EasyPresent.Core;

/// <summary>
/// Reads Bible files made for EasyWorship (.ewb): the newer ones, which are small SQLite databases,
/// and the older "EasyWorship Bible Text" files. The text is only read and converted to EasyPresent's own
/// Bible format on this computer, so you choose which of your own Bible files to bring in.
/// </summary>
public static class EwbReader
{
    public static bool LooksLikeEwb(byte[] b) =>
        StartsWith(b, "SQLite format 3") || StartsWith(b, "EasyWorship Bible Text");

    public static BibleVersion Read(byte[] bytes, string fallbackName)
    {
        if (StartsWith(bytes, "SQLite format 3")) return ReadDatabase(bytes, fallbackName);
        if (StartsWith(bytes, "EasyWorship Bible Text")) return ReadOld(bytes, fallbackName);
        throw new InvalidDataException("This is not an EasyWorship Bible file.");
    }

    private static bool StartsWith(byte[] b, string ascii)
    {
        if (b.Length < ascii.Length) return false;
        for (int i = 0; i < ascii.Length; i++)
            if (b[i] != (byte)ascii[i]) return false;
        return true;
    }

    // ------------------------------------------------------------------ newer files (SQLite)

    private static BibleVersion ReadDatabase(byte[] bytes, string fallbackName)
    {
        var db = new MiniSqlite(bytes);

        var v = new BibleVersion { Name = fallbackName, Abbr = fallbackName };
        int headerRoot = db.RootOf("header");
        if (headerRoot > 0)
        {
            foreach (var row in db.Rows(headerRoot))
            {
                if (row.Cols.Length > 4)
                {
                    if (row.Cols[3] is string n && n.Length > 0) v.Name = n;
                    if (row.Cols[4] is string a && a.Length > 0) v.Abbr = a;
                }
                break;
            }
        }

        int booksRoot = db.RootOf("books"), streamsRoot = db.RootOf("streams");
        if (booksRoot <= 0 || streamsRoot <= 0) throw new InvalidDataException("This database does not contain a Bible.");

        var streams = new Dictionary<long, byte[]>();
        foreach (var row in db.Rows(streamsRoot))
            if (row.Cols.Length > 1 && row.Cols[1] is byte[] blob) streams[row.RowId] = blob;

        var bookRows = db.Rows(booksRoot).ToList();
        foreach (var row in bookRows)
        {
            if (row.Cols.Length < 6 || row.Cols[5] is not byte[] verseInfo) continue;
            if (!streams.TryGetValue(row.RowId, out var packed)) continue;

            string name = row.Cols[1] as string ?? "Book " + row.RowId;
            string text = Encoding.UTF8.GetString(Inflate(packed, 0, packed.Length));

            // The text of a book is one long run of verses. Each 8-byte record in verse_info says how long
            // the next verse is (low 10 bits of the first number) and which chapter and verse it is.
            var chapters = new Dictionary<int, Dictionary<int, string>>();
            int pos = 2; // the text starts with two marker characters
            int count = verseInfo.Length / 8;
            for (int i = 0; i < count; i++)
            {
                uint a = BitConverter.ToUInt32(verseInfo, i * 8);
                uint r = BitConverter.ToUInt32(verseInfo, i * 8 + 4);
                int len = (int)(a & 0x3FF);
                int chapter = (int)((r >> 10) & 0xFF);
                int verse = (int)((r >> 2) & 0xFF);
                if (pos >= text.Length) break;
                if (pos + len > text.Length) len = text.Length - pos;
                string seg = text.Substring(pos, len);
                pos += len;
                if (chapter < 1 || verse < 1) continue;
                Put(chapters, chapter, verse, CleanEwb(seg));
            }

            int canon = BibleCatalog.Canon(name);
            if (canon == 0 && bookRows.Count == 66) canon = (int)row.RowId;
            v.Books.Add(MakeBook(name, canon, chapters));
        }
        return v;
    }

    // ------------------------------------------------------------------ older files ("EasyWorship Bible Text")

    private static BibleVersion ReadOld(byte[] b, string fallbackName)
    {
        // Header: a table of fixed-size records (start and size are in the header). Record k+1 holds,
        // 12 bytes in, where the compressed text of book k is (offset, size). Each book's text is lines like
        // "3:16 For God so loved...".
        long tableStart = ReadU32(b, 0x18), recSize = ReadU32(b, 0x1C);
        if (tableStart < 32 || recSize < 32 || recSize > 4096) throw new InvalidDataException("Unrecognised EasyWorship Bible file.");

        long firstOffset = ReadU64(b, tableStart + recSize + 12);
        int bookCount = 0;
        for (int k = 1; k < 200; k++)
        {
            long pos = tableStart + recSize * k;
            if (pos + 32 > b.Length) break;
            long len = ReadU32(b, pos + 28);
            if (pos + 32 + len == firstOffset) { bookCount = k; break; }
        }
        if (bookCount == 0) throw new InvalidDataException("Unrecognised EasyWorship Bible file.");

        var v = new BibleVersion { Name = fallbackName, Abbr = fallbackName };
        try
        {
            long pos = tableStart + recSize * bookCount;
            long len = ReadU32(b, pos + 28);
            var id = Encoding.UTF8.GetString(Inflate(b, (int)(pos + 32), (int)len)).Trim('\0', ' ', '\r', '\n');
            if (id.StartsWith("ezPaid", StringComparison.OrdinalIgnoreCase)) id = id.Substring(6);
            if (id.Length is > 0 and <= 20) { v.Abbr = id; v.Name = id; }
        }
        catch
        {
            // The name block is optional: the file name is used instead.
        }

        var verseLine = new Regex(@"^(\d+):(\d+) (.*?)(?=\r?\n\r?\n\d+:\d+ |\z)", RegexOptions.Multiline | RegexOptions.Singleline);
        for (int k = 0; k < bookCount; k++)
        {
            long rec = tableStart + recSize * (k + 1) + 12;
            long off = ReadU64(b, rec), size = ReadU64(b, rec + 8);
            if (off <= 0 || size <= 0 || off + size > b.Length) throw new InvalidDataException("The file is damaged (book " + (k + 1) + ").");

            string text = Encoding.UTF8.GetString(Inflate(b, (int)off, (int)size));
            var chapters = new Dictionary<int, Dictionary<int, string>>();
            foreach (Match m in verseLine.Matches(text))
            {
                int chapter = int.Parse(m.Groups[1].Value), verse = int.Parse(m.Groups[2].Value);
                if (chapter < 1 || verse < 1 || chapter > 255 || verse > 400) continue;
                Put(chapters, chapter, verse, CleanEwb(m.Groups[3].Value));
            }

            string name = bookCount == 66 ? BibleCatalog.Names[k] : "Book " + (k + 1);
            v.Books.Add(MakeBook(name, bookCount == 66 ? k + 1 : 0, chapters));
        }
        return v;
    }

    // ------------------------------------------------------------------ helpers

    private static void Put(Dictionary<int, Dictionary<int, string>> chapters, int chapter, int verse, string text)
    {
        if (!chapters.TryGetValue(chapter, out var ch)) chapters[chapter] = ch = new Dictionary<int, string>();
        // The rare verse that appears twice is joined into one.
        ch[verse] = ch.TryGetValue(verse, out var old) && old.Length > 0 ? old + " " + text : text;
    }

    private static BibleBook MakeBook(string name, int canon, Dictionary<int, Dictionary<int, string>> chapters)
    {
        var book = new BibleBook { Name = name, Canon = canon };
        int maxChapter = chapters.Count == 0 ? 0 : chapters.Keys.Max();
        for (int c = 1; c <= maxChapter; c++)
        {
            var list = new List<string>();
            if (chapters.TryGetValue(c, out var verses) && verses.Count > 0)
            {
                int max = verses.Keys.Max();
                for (int n = 1; n <= max; n++) list.Add(verses.TryGetValue(n, out var t) ? t : "");
            }
            book.Chapters.Add(list);
        }
        return book;
    }

    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    /// <summary>Removes the small markers these files carry inside the text, and tidies spaces.</summary>
    private static string CleanEwb(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace("-->", "").Replace("|", "");
        if (s.Contains('<')) s = Regex.Replace(s, "<[^>]+>", "");
        return Spaces.Replace(s, " ").Trim();
    }

    private static byte[] Inflate(byte[] data, int offset, int length)
    {
        using var input = new MemoryStream(data, offset, length);
        using var z = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        z.CopyTo(output);
        return output.ToArray();
    }

    private static long ReadU32(byte[] b, long pos) => pos + 4 <= b.Length ? BitConverter.ToUInt32(b, (int)pos) : 0;
    private static long ReadU64(byte[] b, long pos) => pos + 8 <= b.Length ? (long)BitConverter.ToUInt64(b, (int)pos) : 0;

    // ------------------------------------------------------------------ a tiny SQLite reader (tables only)

    private sealed class MiniSqlite
    {
        public readonly record struct Row(long RowId, object[] Cols);

        private readonly byte[] _d;
        private readonly int _pageSize;
        private readonly int _usable;

        public MiniSqlite(byte[] data)
        {
            _d = data;
            int ps = (data[16] << 8) | data[17];
            _pageSize = ps == 1 ? 65536 : ps;
            _usable = _pageSize - data[20];
            if (_pageSize < 512 || data.Length < _pageSize) throw new InvalidDataException("Damaged database.");
            int encoding = (data[56] << 24) | (data[57] << 16) | (data[58] << 8) | data[59];
            if (encoding > 1) throw new InvalidDataException("This database uses an unsupported text format.");
        }

        public int RootOf(string table)
        {
            foreach (var row in Rows(1))
                if (row.Cols.Length > 3 && row.Cols[0] as string == "table" && row.Cols[1] as string == table && row.Cols[3] is long root)
                    return (int)root;
            return 0;
        }

        public IEnumerable<Row> Rows(int rootPage)
        {
            foreach (var (rowId, payload) in Cells(rootPage, 0))
                yield return new Row(rowId, DecodeRecord(payload));
        }

        private int BE16(int p) => (_d[p] << 8) | _d[p + 1];
        private int BE32(int p) => (_d[p] << 24) | (_d[p + 1] << 16) | (_d[p + 2] << 8) | _d[p + 3];

        private IEnumerable<(long RowId, byte[] Payload)> Cells(int page, int depth)
        {
            if (depth > 40 || page < 1 || (long)page * _pageSize > _d.Length) throw new InvalidDataException("Damaged database.");
            int pageStart = (page - 1) * _pageSize;
            int hdr = pageStart + (page == 1 ? 100 : 0);
            byte type = _d[hdr];
            int count = BE16(hdr + 3);

            if (type == 0x0D)
            {
                for (int i = 0; i < count; i++)
                {
                    int cell = pageStart + BE16(hdr + 8 + 2 * i);
                    long payloadSize = Varint(cell, out int n1);
                    long rowId = Varint(cell + n1, out int n2);
                    yield return (rowId, ReadPayload(cell + n1 + n2, payloadSize));
                }
            }
            else if (type == 0x05)
            {
                int right = BE32(hdr + 8);
                for (int i = 0; i < count; i++)
                {
                    int cell = pageStart + BE16(hdr + 12 + 2 * i);
                    foreach (var c in Cells(BE32(cell), depth + 1)) yield return c;
                }
                foreach (var c in Cells(right, depth + 1)) yield return c;
            }
            else
            {
                throw new InvalidDataException("Unsupported database page.");
            }
        }

        private long Varint(int pos, out int length)
        {
            long v = 0;
            for (int i = 0; i < 8; i++)
            {
                byte b = _d[pos + i];
                v = (v << 7) | (uint)(b & 0x7F);
                if ((b & 0x80) == 0) { length = i + 1; return v; }
            }
            v = (v << 8) | _d[pos + 8];
            length = 9;
            return v;
        }

        private byte[] ReadPayload(int start, long size)
        {
            int u = _usable;
            long maxLocal = u - 35;
            var buf = new byte[size];
            if (size <= maxLocal)
            {
                Buffer.BlockCopy(_d, start, buf, 0, (int)size);
                return buf;
            }

            long minLocal = ((u - 12) * 32 / 255) - 23;
            long k = minLocal + ((size - minLocal) % (u - 4));
            int local = (int)(k <= maxLocal ? k : minLocal);
            Buffer.BlockCopy(_d, start, buf, 0, local);

            int got = local;
            int next = BE32(start + local);
            while (next != 0 && got < size)
            {
                int p = (next - 1) * _pageSize;
                int take = (int)Math.Min(u - 4, size - got);
                Buffer.BlockCopy(_d, p + 4, buf, got, take);
                got += take;
                next = BE32(p);
            }
            return buf;
        }

        private object[] DecodeRecord(byte[] p)
        {
            long headerSize = VarintIn(p, 0, out int pos);
            var types = new List<long>();
            while (pos < headerSize)
            {
                types.Add(VarintIn(p, pos, out int n));
                pos += n;
            }

            var cols = new object[types.Count];
            int data = (int)headerSize;
            for (int i = 0; i < types.Count; i++)
            {
                long t = types[i];
                switch (t)
                {
                    case 0: cols[i] = null; break;
                    case 1: cols[i] = Int(p, data, 1); data += 1; break;
                    case 2: cols[i] = Int(p, data, 2); data += 2; break;
                    case 3: cols[i] = Int(p, data, 3); data += 3; break;
                    case 4: cols[i] = Int(p, data, 4); data += 4; break;
                    case 5: cols[i] = Int(p, data, 6); data += 6; break;
                    case 6: cols[i] = Int(p, data, 8); data += 8; break;
                    case 7:
                        {
                            long bits = Int(p, data, 8);
                            cols[i] = BitConverter.Int64BitsToDouble(bits);
                            data += 8;
                            break;
                        }
                    case 8: cols[i] = 0L; break;
                    case 9: cols[i] = 1L; break;
                    default:
                        if (t >= 12)
                        {
                            int len = (int)((t - 12) / 2);
                            if ((t & 1) == 0)
                            {
                                var blob = new byte[len];
                                Buffer.BlockCopy(p, data, blob, 0, len);
                                cols[i] = blob;
                            }
                            else
                            {
                                len = (int)((t - 13) / 2);
                                cols[i] = Encoding.UTF8.GetString(p, data, len);
                            }
                            data += len;
                        }
                        break;
                }
            }
            return cols;
        }

        private static long VarintIn(byte[] p, int pos, out int length)
        {
            long v = 0;
            for (int i = 0; i < 8; i++)
            {
                byte b = p[pos + i];
                v = (v << 7) | (uint)(b & 0x7F);
                if ((b & 0x80) == 0) { length = i + 1; return v; }
            }
            v = (v << 8) | p[pos + 8];
            length = 9;
            return v;
        }

        private static long Int(byte[] p, int pos, int size)
        {
            long v = (sbyte)p[pos]; // sign-extend from the first byte
            for (int i = 1; i < size; i++) v = (v << 8) | p[pos + i];
            return v;
        }
    }
}

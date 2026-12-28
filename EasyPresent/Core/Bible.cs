using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace EasyPresent.Core;

public sealed class BibleBook
{
    public string Name { get; set; } = "";

    /// <summary>Place in the standard order (Genesis = 1 ... Revelation = 66), or 0 if unknown.</summary>
    public int Canon { get; set; }

    /// <summary>Chapters, each a list of verse texts. Verse 1 is item 0. An empty text means the verse is missing in this Bible.</summary>
    public List<List<string>> Chapters { get; set; } = new();
}

public sealed class BibleVersion
{
    public string Name { get; set; } = "";
    public string Abbr { get; set; } = "";
    public List<BibleBook> Books { get; set; } = new();
}

/// <summary>A Bible file found on disk (shown in the version box).</summary>
public sealed class BibleSource
{
    public string Abbr { get; init; } = "";
    public string Path { get; init; } = "";
    /// <summary>Shown when the mouse rests on the version.</summary>
    public string FullName => BibleCatalog.VersionNames.TryGetValue(Abbr, out var name) ? name : Abbr;
    public override string ToString() => Abbr;
}

/// <summary>One verse in the list on screen.</summary>
public sealed class VerseRow
{
    public int Number { get; init; }
    public string Text { get; init; } = "";
}

/// <summary>A place in the Bible typed by the user, e.g. John 3:16-18. No verses listed means the whole chapter.</summary>
public sealed record BibleRef(int BookIndex, int Chapter, List<int> Verses);

/// <summary>Book names and the short forms people type (jn, 1 cor, ps ...).</summary>
public static class BibleCatalog
{
    /// <summary>The Bibles that come with the app (see THIRD-PARTY-NOTICES.txt for where they are from).</summary>
    public static readonly Dictionary<string, string> VersionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AKJV"] = "American King James Version",
        ["ASV"] = "American Standard Version (1901)",
        ["BBE"] = "Bible in Basic English",
        ["BSB"] = "Berean Standard Bible",
        ["DARBY"] = "Darby Bible",
        ["KJV"] = "King James Version",
        ["NHEB"] = "New Heart English Bible",
        ["WBS"] = "Webster Bible (1833)",
        ["WEB"] = "World English Bible",
        ["YLT"] = "Young's Literal Translation",
    };

    private static readonly string[] Table =
    {
        "Genesis|gen ge gn", "Exodus|exo ex exod", "Leviticus|lev le lv", "Numbers|num nu nm nb",
        "Deuteronomy|deut dt de", "Joshua|josh jos jsh", "Judges|judg jdg jg jdgs", "Ruth|rth ru",
        "1 Samuel|1sam 1sa 1sm 1s", "2 Samuel|2sam 2sa 2sm 2s", "1 Kings|1ki 1kgs 1k", "2 Kings|2ki 2kgs 2k",
        "1 Chronicles|1chr 1ch", "2 Chronicles|2chr 2ch", "Ezra|ezr", "Nehemiah|neh ne",
        "Esther|est esth", "Job|jb", "Psalms|ps psa psalm pss psm", "Proverbs|prov pro prv pr",
        "Ecclesiastes|eccl ecc eccles qoh", "Song of Solomon|song sos sng songofsongs canticles",
        "Isaiah|isa is", "Jeremiah|jer je jr", "Lamentations|lam la", "Ezekiel|ezek eze ezk",
        "Daniel|dan da dn", "Hosea|hos ho", "Joel|joe jl", "Amos|amo am",
        "Obadiah|obad ob", "Jonah|jon jnh", "Micah|mic mc", "Nahum|nah na",
        "Habakkuk|hab", "Zephaniah|zeph zep zp", "Haggai|hag hg", "Zechariah|zech zec zc",
        "Malachi|mal ml", "Matthew|matt mat mt", "Mark|mrk mar mk mr", "Luke|luk lk",
        "John|joh jhn jn", "Acts|act ac", "Romans|rom ro rm", "1 Corinthians|1cor 1co",
        "2 Corinthians|2cor 2co", "Galatians|gal ga", "Ephesians|eph ephes", "Philippians|phil php pp",
        "Colossians|col", "1 Thessalonians|1thess 1th 1thes", "2 Thessalonians|2thess 2th 2thes",
        "1 Timothy|1tim 1ti", "2 Timothy|2tim 2ti", "Titus|tit", "Philemon|phlm phm",
        "Hebrews|heb", "James|jas jam jm", "1 Peter|1pet 1pe 1pt", "2 Peter|2pet 2pe 2pt",
        "1 John|1jn 1jo 1joh", "2 John|2jn 2jo 2joh", "3 John|3jn 3jo 3joh", "Jude|jud",
        "Revelation|rev re revelations",
    };

    public static readonly string[] Names = Table.Select(t => t.Split('|')[0]).ToArray();

    private static readonly string[] ShortNames =
    {
        "Gen", "Exod", "Lev", "Num", "Deut", "Josh", "Judg", "Ruth", "1 Sam", "2 Sam", "1 Kgs", "2 Kgs",
        "1 Chr", "2 Chr", "Ezra", "Neh", "Esth", "Job", "Ps", "Prov", "Eccl", "Song", "Isa", "Jer", "Lam",
        "Ezek", "Dan", "Hos", "Joel", "Amos", "Obad", "Jonah", "Mic", "Nah", "Hab", "Zeph", "Hag", "Zech",
        "Mal", "Matt", "Mark", "Luke", "John", "Acts", "Rom", "1 Cor", "2 Cor", "Gal", "Eph", "Phil", "Col",
        "1 Thess", "2 Thess", "1 Tim", "2 Tim", "Titus", "Phlm", "Heb", "Jas", "1 Pet", "2 Pet", "1 John",
        "2 John", "3 John", "Jude", "Rev",
    };

    /// <summary>"Genesis" becomes "Gen". Books outside the standard 66 keep their own name.</summary>
    public static string Abbreviate(BibleBook book) =>
        book.Canon >= 1 && book.Canon <= ShortNames.Length ? ShortNames[book.Canon - 1] : book.Name;

    public static int ShortNameCount => ShortNames.Length;

    private static readonly string[] CompactNames = Names.Select(Compact).ToArray();
    private static readonly List<(string Alias, int Canon)> Aliases = BuildAliases();

    private static List<(string, int)> BuildAliases()
    {
        var list = new List<(string, int)>();
        for (int i = 0; i < Table.Length; i++)
        {
            var parts = Table[i].Split('|');
            list.Add((Compact(parts[0]), i + 1));
            foreach (var a in parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries)) list.Add((a, i + 1));
        }
        return list;
    }

    /// <summary>Lower-case letters and digits only, without accents: "1 Cor." becomes "1cor".</summary>
    public static string Compact(string s)
    {
        var n = SongSearch.Normalize(s ?? "");
        var sb = new StringBuilder(n.Length);
        foreach (var c in n) if (char.IsLetterOrDigit(c)) sb.Append(c);
        return sb.ToString();
    }

    /// <summary>Position (1..66) of the book a typed name stands for, or 0 if it is not recognised.</summary>
    public static int Canon(string typed)
    {
        var c = Compact(typed);
        if (c.Length == 0) return 0;
        foreach (var (alias, canon) in Aliases)
            if (alias == c) return canon;
        if (c.Length < 2) return 0;
        for (int i = 0; i < CompactNames.Length; i++)
            if (CompactNames[i].StartsWith(c, StringComparison.Ordinal)) return i + 1;
        foreach (var (alias, canon) in Aliases)
            if (alias.StartsWith(c, StringComparison.Ordinal)) return canon;
        return 0;
    }
}

/// <summary>Finding, reading and importing Bible files.</summary>
public static class BibleLibrary
{
    public static string UserFolder => Storage.PathOf("Bibles");
    public static string BundledFolder => System.IO.Path.Combine(AppContext.BaseDirectory, "Bibles");

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>All Bible files: the ones that came with the app plus any the user imported.</summary>
    public static List<BibleSource> Discover()
    {
        var list = new List<BibleSource>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in new[] { UserFolder, BundledFolder })
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.GetFiles(dir, "*.json").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    var stem = System.IO.Path.GetFileNameWithoutExtension(f);
                    if (seen.Add(stem)) list.Add(new BibleSource { Abbr = stem, Path = f });
                }
            }
            catch
            {
                // An unreadable folder just means fewer Bibles in the list.
            }
        }
        return list.OrderBy(b => b.Abbr, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static BibleVersion Load(string path)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(path);
        return ParseJson(File.ReadAllBytes(path), stem);
    }

    /// <summary>
    /// Reads a Bible file (JSON, or Zefania XML) and stores a copy in the app's own Bibles folder.
    /// Throws a readable error if the file holds no Bible text.
    /// </summary>
    public static BibleSource Import(string file)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(file);
        var ext = System.IO.Path.GetExtension(file).ToLowerInvariant();
        var bytes = File.ReadAllBytes(file);

        BibleVersion version;
        if (EwbReader.LooksLikeEwb(bytes))
        {
            version = EwbReader.Read(bytes, stem);
            if (!string.IsNullOrWhiteSpace(version.Abbr)) stem = version.Abbr; // e.g. ESV, NIV
        }
        else if (ext is ".xml" or ".zef" or ".zefania")
        {
            version = ParseZefania(file, stem);
        }
        else
        {
            version = ParseJson(bytes, stem);
        }

        if (version.Books.Count == 0 || version.Books.All(b => b.Chapters.All(c => c.All(string.IsNullOrWhiteSpace))))
            throw new InvalidDataException("No Bible text was found in that file.");

        Directory.CreateDirectory(UserFolder);
        var safe = string.Concat(stem.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' ? c : '_')).Trim();
        if (safe.Length == 0) safe = "Bible";
        var name = safe;
        for (int n = 2; File.Exists(System.IO.Path.Combine(UserFolder, name + ".json")); n++) name = $"{safe} ({n})";

        version.Abbr = name;
        var target = System.IO.Path.Combine(UserFolder, name + ".json");
        File.WriteAllText(target, JsonSerializer.Serialize(version, WriteOptions), new UTF8Encoding(false));
        return new BibleSource { Abbr = name, Path = target };
    }

    // ------------------------------------------------------------------ reading JSON (several layouts)

    private static BibleVersion ParseJson(byte[] bytes, string fallbackName)
    {
        // Skip a UTF-8 byte order mark if the file has one.
        int skip = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        using var doc = JsonDocument.Parse(new ReadOnlyMemory<byte>(bytes, skip, bytes.Length - skip));
        var root = doc.RootElement;

        var v = new BibleVersion { Name = fallbackName, Abbr = fallbackName };
        JsonElement booksEl;
        if (root.ValueKind == JsonValueKind.Array)
        {
            booksEl = root;
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            v.Name = Str(root, "Name", "name", "BibleName", "biblename") ?? fallbackName;
            v.Abbr = Str(root, "Abbr", "abbr", "Abbreviation", "abbreviation") ?? fallbackName;
            if (!Prop(root, out booksEl, "Books", "books")) throw new InvalidDataException("This JSON file has no list of books.");
        }
        else
        {
            throw new InvalidDataException("This file is not a Bible in a format EasyPresent knows.");
        }
        if (booksEl.ValueKind != JsonValueKind.Array) throw new InvalidDataException("This file is not a Bible in a format EasyPresent knows.");

        int count = booksEl.GetArrayLength();
        int i = 0;
        foreach (var b in booksEl.EnumerateArray())
        {
            i++;
            var book = new BibleBook
            {
                Name = Str(b, "Name", "name", "Text", "text", "Title", "title") ?? (i <= 66 ? BibleCatalog.Names[i - 1] : "Book " + i),
            };
            int canon = Int(b, "Canon", "canon", "Id", "id", "BookNumber", "bnumber");
            book.Canon = canon is >= 1 and <= 66 ? canon : (count == 66 ? i : 0);
            if (Prop(b, out var chapters, "Chapters", "chapters") && chapters.ValueKind == JsonValueKind.Array)
                foreach (var ch in chapters.EnumerateArray()) book.Chapters.Add(ReadChapter(ch));
            v.Books.Add(book);
        }
        return v;
    }

    private static List<string> ReadChapter(JsonElement ch)
    {
        var verses = new List<string>();
        var arr = ch;
        if (ch.ValueKind == JsonValueKind.Object && !Prop(ch, out arr, "Verses", "verses")) return verses;
        if (arr.ValueKind != JsonValueKind.Array) return verses;

        foreach (var v in arr.EnumerateArray())
        {
            if (v.ValueKind == JsonValueKind.String)
            {
                verses.Add(Clean(v.GetString()));
            }
            else if (v.ValueKind == JsonValueKind.Object)
            {
                var text = Clean(Str(v, "Text", "text", "Verse", "verse") ?? "");
                int id = Int(v, "Id", "id", "Number", "number");
                if (id > 0 && id < 400)
                {
                    while (verses.Count < id - 1) verses.Add("");
                    if (verses.Count == id - 1) verses.Add(text); else verses[id - 1] = text;
                }
                else
                {
                    verses.Add(text);
                }
            }
        }
        return verses;
    }

    private static bool Prop(JsonElement e, out JsonElement value, params string[] names)
    {
        value = default;
        if (e.ValueKind != JsonValueKind.Object) return false;
        foreach (var n in names)
            if (e.TryGetProperty(n, out value)) return true;
        return false;
    }

    private static string Str(JsonElement e, params string[] names)
    {
        if (!Prop(e, out var p, names)) return null;
        return p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    }

    private static int Int(JsonElement e, params string[] names)
    {
        if (!Prop(e, out var p, names)) return 0;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n)) return n;
        if (p.ValueKind == JsonValueKind.String && int.TryParse(p.GetString(), out n)) return n;
        return 0;
    }

    private static readonly Regex Tags = new("<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    /// <summary>Removes markup left over from other programs and tidies the spaces.</summary>
    private static string Clean(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s.Contains('<')) s = Tags.Replace(s, "");
        return Spaces.Replace(s, " ").Trim();
    }

    // ------------------------------------------------------------------ reading Zefania XML

    private static BibleVersion ParseZefania(string file, string fallbackName)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var reader = XmlReader.Create(file, settings);
        var doc = XDocument.Load(reader);
        var root = doc.Root ?? throw new InvalidDataException("This XML file is empty.");

        var v = new BibleVersion
        {
            Name = root.Attribute("biblename")?.Value ?? fallbackName,
            Abbr = fallbackName,
        };

        foreach (var be in root.Descendants().Where(e => Is(e, "BIBLEBOOK")))
        {
            int.TryParse(be.Attribute("bnumber")?.Value, out var num);
            var book = new BibleBook
            {
                Name = be.Attribute("bname")?.Value ?? (num is >= 1 and <= 66 ? BibleCatalog.Names[num - 1] : "Book " + (v.Books.Count + 1)),
                Canon = num is >= 1 and <= 66 ? num : 0,
            };
            foreach (var ce in be.Elements().Where(e => Is(e, "CHAPTER")))
            {
                var verses = new List<string>();
                foreach (var ve in ce.Elements().Where(e => Is(e, "VERS")))
                {
                    int.TryParse(ve.Attribute("vnumber")?.Value, out var vn);
                    var copy = new XElement(ve);
                    copy.Descendants().Where(x => Is(x, "NOTE")).ToList().ForEach(x => x.Remove());
                    var text = Clean(copy.Value);
                    if (vn > 0 && vn < 400)
                    {
                        while (verses.Count < vn - 1) verses.Add("");
                        if (verses.Count == vn - 1) verses.Add(text); else verses[vn - 1] = text;
                    }
                    else
                    {
                        verses.Add(text);
                    }
                }
                book.Chapters.Add(verses);
            }
            v.Books.Add(book);
        }
        return v;

        static bool Is(XElement e, string name) => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ typed references

    private static readonly Regex RefPattern = new(
        @"^\s*(?<book>(?:[1-3]\s*)?[^\d:,;\-]+?)\s*(?:(?<ch>\d{1,3})(?:(?:\s*[:.]\s*|\s+)(?<vs>\d[\d\s,\-]*))?)?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Understands "John 3:16", "jn 3 16-18", "1 cor 13", "Psalm 23", "Gen 1:1,3-5" ...</summary>
    public static BibleRef ParseReference(string text, BibleVersion v)
    {
        if (v == null || string.IsNullOrWhiteSpace(text)) return null;
        text = text.Replace('–', '-').Replace('—', '-').Replace('.', ' ').Trim();
        text = Regex.Replace(text, @"\s+", " ");
        var m = RefPattern.Match(text);
        if (!m.Success) return null;

        var typed = m.Groups["book"].Value;
        var compact = BibleCatalog.Compact(typed);
        int idx = v.Books.FindIndex(b => BibleCatalog.Compact(b.Name) == compact);
        if (idx < 0)
        {
            int canon = BibleCatalog.Canon(typed);
            if (canon > 0) idx = v.Books.FindIndex(b => b.Canon == canon);
        }
        if (idx < 0 && compact.Length >= 2)
            idx = v.Books.FindIndex(b => BibleCatalog.Compact(b.Name).StartsWith(compact, StringComparison.Ordinal));
        if (idx < 0) return null;

        var book = v.Books[idx];
        int chapter = m.Groups["ch"].Success ? int.Parse(m.Groups["ch"].Value) : 1;
        if (chapter < 1 || chapter > book.Chapters.Count) return null;

        var verses = new List<int>();
        if (m.Groups["vs"].Success)
        {
            int max = book.Chapters[chapter - 1].Count;
            foreach (var part in m.Groups["vs"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = part.Trim();
                if (p.Length == 0) continue;
                var ends = p.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (ends.Length == 0 || !int.TryParse(ends[0], out var a)) continue;
                int b = a;
                if (ends.Length > 1 && !int.TryParse(ends[1], out b)) b = a;
                if (b < a) (a, b) = (b, a);
                for (int n = Math.Max(1, a); n <= Math.Min(b, max); n++)
                    if (!verses.Contains(n)) verses.Add(n);
            }
            if (verses.Count == 0) return null; // verse numbers that do not exist in this chapter
            verses.Sort();
        }
        return new BibleRef(idx, chapter, verses);
    }
}

/// <summary>Turns chosen verses into screen slides.</summary>
public static class BiblePassage
{
    /// <summary>"16", "16-18" or "16-18,20".</summary>
    public static string Range(IEnumerable<int> numbers)
    {
        var n = numbers.Distinct().OrderBy(x => x).ToList();
        if (n.Count == 0) return "";
        var parts = new List<string>();
        int start = n[0], prev = n[0];
        for (int i = 1; i <= n.Count; i++)
        {
            if (i < n.Count && n[i] == prev + 1) { prev = n[i]; continue; }
            parts.Add(start == prev ? start.ToString() : $"{start}-{prev}");
            if (i < n.Count) { start = prev = n[i]; }
        }
        return string.Join(",", parts);
    }

    /// <summary>The opposite of Range: "16-18,20" becomes 16, 17, 18, 20.</summary>
    public static List<int> ParseRange(string label)
    {
        var result = new List<int>();
        foreach (var part in (label ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var ends = part.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (ends.Length == 0 || !int.TryParse(ends[0], out var a)) continue;
            int b = ends.Length > 1 && int.TryParse(ends[1], out var x) ? x : a;
            for (int n = a; n <= b && n - a < 400; n++) result.Add(n);
        }
        return result;
    }

    public sealed class BuildOptions
    {
        public int PerSlide { get; set; } = 1;
        public bool ShowReference { get; set; } = true;
        public bool ShowVersion { get; set; } = true;
        public bool ShowNumbers { get; set; }
        public bool Abbreviate { get; set; }
        /// <summary>Every slide of the passage shows the whole range ("John 3:16-18") instead of its own verses.</summary>
        public bool CompleteReference { get; set; }
        /// <summary>Each verse starts on its own line when several verses share a slide.</summary>
        public bool BreakOnVerse { get; set; }
        /// <summary>When set, a verse that does not fit is split over several slides. Receives the text, says whether it fits.</summary>
        public Func<string, bool> Fits { get; set; }
    }

    public static string FormatReference(BibleVersion v, BibleBook book, int chapter, string range, BuildOptions o)
    {
        var sb = new StringBuilder();
        if (o.ShowReference)
        {
            sb.Append(o.Abbreviate ? BibleCatalog.Abbreviate(book) : book.Name).Append(' ').Append(chapter).Append(':').Append(range);
            if (o.ShowVersion) sb.Append(" (").Append(v.Abbr).Append(')');
        }
        else if (o.ShowVersion)
        {
            sb.Append(v.Abbr);
        }
        return sb.ToString();
    }

    public static List<Slide> Build(BibleVersion v, BibleBook book, int chapter, IReadOnlyList<VerseRow> verses, BuildOptions o)
    {
        int per = Math.Clamp(o.PerSlide, 1, 8);
        string whole = Range(verses.Select(g => g.Number));
        var parts = new List<(string Body, string Range)>();
        for (int i = 0; i < verses.Count; i += per)
        {
            var group = verses.Skip(i).Take(per).ToList();
            var pieces = group.Select(g => o.ShowNumbers ? $"{g.Number} {g.Text}" : g.Text);
            string body = string.Join(o.BreakOnVerse ? "\n" : " ", pieces);
            string range = Range(group.Select(g => g.Number));
            foreach (var chunk in Flow(body, o.Fits)) parts.Add((chunk, range));
        }

        var slides = new List<Slide>();
        for (int i = 0; i < parts.Count; i++)
        {
            var (body, range) = parts[i];
            slides.Add(new Slide
            {
                Index = i,
                Label = range,
                Text = body,
                Ref = FormatReference(v, book, chapter, o.CompleteReference ? whole : range, o),
                IsLast = i == parts.Count - 1,
            });
        }
        return slides;
    }

    /// <summary>Splits text that does not fit the screen into pieces that do, breaking between words.</summary>
    public static List<string> Flow(string body, Func<string, bool> fits)
    {
        var result = new List<string>();
        if (fits == null || string.IsNullOrWhiteSpace(body) || fits(body))
        {
            result.Add(body);
            return result;
        }

        var words = body.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // First find how many pieces are needed, then share the words evenly so the last piece is not tiny.
        int pieces = 2;
        while (pieces < words.Length && !Enumerable.Range(0, pieces).All(k => fits(Slice(words, k, pieces)))) pieces++;
        for (int k = 0; k < pieces; k++)
        {
            var s = Slice(words, k, pieces);
            if (s.Length > 0) result.Add(s);
        }
        return result;
    }

    private static string Slice(string[] words, int k, int pieces)
    {
        int from = words.Length * k / pieces;
        int to = words.Length * (k + 1) / pieces;
        return string.Join(" ", words.Skip(from).Take(to - from));
    }
}

using System.Runtime.CompilerServices;
using System.Text;

namespace EasyPresent.Core;

/// <summary>One verse that matched a search.</summary>
public sealed class BibleHit
{
    public int BookIndex { get; init; }
    public string BookName { get; init; } = "";
    public int Chapter { get; init; }
    public int Verse { get; init; }
    public string Text { get; init; } = "";
    public string Ref => $"{BookName} {Chapter}:{Verse}";
}

/// <summary>Finds verses from a few words of their text, in the Bible version that is open.</summary>
public static class BibleSearch
{
    private sealed class Index
    {
        public int[] Book = Array.Empty<int>();
        public int[] Chapter = Array.Empty<int>();
        public int[] Verse = Array.Empty<int>();
        public string[] Norm = Array.Empty<string>();
    }

    // Built the first time a version is searched, and thrown away with the version.
    private static readonly ConditionalWeakTable<BibleVersion, Index> Cache = new();

    /// <summary>
    /// Lower case, letters and digits only, one space between words ("God's" becomes "gods").
    /// Tone marks and dots are dropped, so typing "Olorun" finds "Ọlọ́run".
    /// </summary>
    public static string Normalise(string s)
    {
        s ??= "";
        if (s.Any(c => c > 127)) s = Plain(s);
        var sb = new StringBuilder(s?.Length ?? 0);
        bool space = true;
        foreach (char c in s ?? "")
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
                space = false;
            }
            else if (c == '\'' || c == '\u2019' || c == '\u2018')
            {
                // apostrophes are dropped so that "God's" and "Gods" match
            }
            else if (!space)
            {
                sb.Append(' ');
                space = true;
            }
        }
        return sb.ToString().Trim();
    }

    private static string Plain(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s.Normalize(NormalizationForm.FormD))
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            sb.Append(c switch
            {
                'ɗ' or 'Ɗ' => 'd',
                'ɓ' or 'Ɓ' => 'b',
                'ƙ' or 'Ƙ' => 'k',
                'ƴ' or 'Ƴ' => 'y',
                'ʼ' => '\'',
                _ => c,
            });
        }
        return sb.ToString();
    }

    private static Index Build(BibleVersion v)
    {
        var book = new List<int>();
        var chapter = new List<int>();
        var verse = new List<int>();
        var norm = new List<string>();
        for (int b = 0; b < v.Books.Count; b++)
        {
            var chapters = v.Books[b].Chapters;
            for (int c = 0; c < chapters.Count; c++)
            {
                var verses = chapters[c];
                for (int i = 0; i < verses.Count; i++)
                {
                    if (string.IsNullOrWhiteSpace(verses[i])) continue;
                    book.Add(b);
                    chapter.Add(c + 1);
                    verse.Add(i + 1);
                    norm.Add(Normalise(verses[i]));
                }
            }
        }
        return new Index { Book = book.ToArray(), Chapter = chapter.ToArray(), Verse = verse.ToArray(), Norm = norm.ToArray() };
    }

    /// <summary>
    /// Verses that contain the typed words in that order come first; then verses that contain all the words in any order.
    /// At most <paramref name="max"/> are returned; <paramref name="more"/> says there were others.
    /// </summary>
    public static List<BibleHit> Find(BibleVersion v, string query, int max, out bool more)
    {
        more = false;
        var result = new List<BibleHit>();
        string q = Normalise(query);
        if (v == null || q.Length < 3) return result;

        var idx = Cache.GetValue(v, Build);
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var phrase = new List<int>();
        var anyOrder = new List<int>();
        for (int i = 0; i < idx.Norm.Length; i++)
        {
            string n = idx.Norm[i];
            if (n.Contains(q, StringComparison.Ordinal)) phrase.Add(i);
            else if (words.Length > 1 && words.All(w => n.Contains(w, StringComparison.Ordinal))) anyOrder.Add(i);
        }

        var all = phrase.Concat(anyOrder).ToList();
        more = all.Count > max;
        foreach (int i in all.Take(max))
        {
            var book = v.Books[idx.Book[i]];
            result.Add(new BibleHit
            {
                BookIndex = idx.Book[i],
                BookName = book.Name,
                Chapter = idx.Chapter[i],
                Verse = idx.Verse[i],
                Text = book.Chapters[idx.Chapter[i] - 1][idx.Verse[i] - 1],
            });
        }
        return result;
    }
}

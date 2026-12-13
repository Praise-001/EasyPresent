using System.Text.RegularExpressions;

namespace EasyPresent.Core;

public sealed class Slide
{
    public int Index { get; init; }
    public string Label { get; init; } = "";
    public string Text { get; init; } = "";

    /// <summary>Bible slides only: the reference for this slide, such as "John 3:16 (KJV)". Shown by its own text layer.</summary>
    public string Ref { get; init; } = "";
    /// <summary>Bible slides only: true for the last slide of the passage.</summary>
    public bool IsLast { get; init; }
}

/// <summary>
/// Splits song lyrics into slides. A blank line starts a new slide.
/// A first line like "[Chorus]", "Chorus", "Verse 2" or "Bridge:" becomes the slide label.
/// </summary>
public static class LyricsParser
{
    private static readonly Regex BlockSplit = new(@"\n[ \t]*\n", RegexOptions.Compiled);
    private static readonly Regex Bracket = new(@"^\s*\[(.+?)\]\s*$", RegexOptions.Compiled);
    private static readonly Regex Named = new(
        @"^\s*(verse|chorus|refrain|bridge|pre-?chorus|tag|intro|outro|ending|interlude|vamp)\s*(\d+)?\s*:?\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static List<Slide> Parse(string lyrics)
    {
        var list = new List<Slide>();
        if (string.IsNullOrWhiteSpace(lyrics)) return list;

        var text = lyrics.Replace("\r\n", "\n").Replace('\r', '\n');
        int verse = 0;
        string pendingLabel = null;

        foreach (var block in BlockSplit.Split(text))
        {
            var lines = block.Split('\n').Select(l => l.Trim()).ToList();
            while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
            while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
            if (lines.Count == 0) continue;

            string label = null;
            var b = Bracket.Match(lines[0]);
            if (b.Success)
            {
                label = b.Groups[1].Value.Trim();
                lines.RemoveAt(0);
            }
            else
            {
                var n = Named.Match(lines[0]);
                if (n.Success)
                {
                    label = Abbreviate(n.Groups[1].Value, n.Groups[2].Value);
                    lines.RemoveAt(0);
                }
            }

            if (lines.Count == 0)
            {
                // A label on its own: apply it to the next block.
                pendingLabel = label;
                continue;
            }

            label ??= pendingLabel;
            pendingLabel = null;
            if (label == null) label = "V" + (++verse);
            else if (label.StartsWith('V') && int.TryParse(label.AsSpan(1), out var v)) verse = v;

            list.Add(new Slide { Index = list.Count, Label = label, Text = string.Join("\n", lines) });
        }
        return list;
    }

    private static string Abbreviate(string word, string number)
    {
        var w = word.ToLowerInvariant().Replace("-", "");
        var code = w switch
        {
            "verse" => "V",
            "chorus" => "C",
            "refrain" => "R",
            "bridge" => "B",
            "prechorus" => "PC",
            "tag" => "T",
            "intro" => "I",
            "outro" => "O",
            "ending" => "E",
            "interlude" => "IL",
            "vamp" => "VP",
            _ => w.Length > 0 ? char.ToUpperInvariant(w[0]).ToString() : "?"
        };
        return code + number;
    }
}

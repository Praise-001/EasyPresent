using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Serialization;

namespace EasyPresent.Core;

/// <summary>A song in the songbook. Every change raises PropertyChanged so the app can auto-save.</summary>
public sealed class Song : INotifyPropertyChanged
{
    private string _number = "";
    private string _title = "New song";
    private string _lyrics = "";
    private string _author = "";
    private string _searchKey;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Number { get => _number; set => Set(ref _number, value); }
    public string Title { get => _title; set => Set(ref _title, value); }
    public string Lyrics { get => _lyrics; set => Set(ref _lyrics, value); }
    public string Author { get => _author; set => Set(ref _author, value); }

    [JsonIgnore]
    public string DisplayTitle
    {
        get
        {
            var title = string.IsNullOrWhiteSpace(Title) ? "(untitled)" : Title.Trim();
            return string.IsNullOrWhiteSpace(Number) ? title : $"{Number.Trim()}. {title}";
        }
    }

    /// <summary>Lower-case text without accents or punctuation, used by the search box.</summary>
    [JsonIgnore]
    public string SearchKey => _searchKey ??= SongSearch.Normalize($"{Number} {Title} {Lyrics} {Author}");

    public event PropertyChangedEventHandler PropertyChanged;

    private void Set(ref string field, string value, [CallerMemberName] string name = null)
    {
        value ??= "";
        if (field == value) return;
        field = value;
        _searchKey = null;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        if (name is nameof(Title) or nameof(Number))
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayTitle)));
    }
}

/// <summary>A background (video or picture) in the media library. The file stays where it is on disk.</summary>
public sealed class MediaItem : INotifyPropertyChanged
{
    public static readonly string[] VideoExts = 
    {
        ".mp4", ".m4v", ".mov", ".qt", ".wmv", ".asf", ".avi", ".divx", ".mkv", ".webm", ".flv", ".f4v",
        ".mpg", ".mpeg", ".mpe", ".m1v", ".m2v", ".mpv", ".vob", ".ts", ".mts", ".m2ts", ".m2t",
        ".3gp", ".3g2", ".ogv", ".ogm", ".mxf", ".dv", ".rm", ".rmvb", ".wtv", ".hevc", ".h264", ".h265", ".av1",
    };
    public static readonly string[] ImageExts = { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff" };

    private System.Windows.Media.ImageSource _thumbnail;
    private bool _isActive;
    private bool _isLogo;

    public string Path { get; set; } = "";
    public string Name { get; set; } = "";

    [JsonIgnore] public bool Missing { get; set; }
    [JsonIgnore] public string DisplayName => Missing ? $"{Name}   (file not found)" : Name;

    [JsonIgnore]
    public bool IsImage => ImageExts.Contains(System.IO.Path.GetExtension(Path ?? "").ToLowerInvariant());

    [JsonIgnore] public string KindLabel => IsImage ? "Image" : "Video";
    [JsonIgnore] public string KindGlyph => IsImage ? "\uEB9F" : "\uE714";

    /// <summary>True for the background that is on screen right now.</summary>
    [JsonIgnore]
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;
            _isActive = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
        }
    }

    /// <summary>True for the picture or video chosen as the logo.</summary>
    [JsonIgnore]
    public bool IsLogo
    {
        get => _isLogo;
        set
        {
            if (_isLogo == value) return;
            _isLogo = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsLogo)));
        }
    }

    /// <summary>Small preview picture, filled in by the background thumbnail worker.</summary>
    [JsonIgnore]
    public System.Windows.Media.ImageSource Thumbnail
    {
        get => _thumbnail;
        set
        {
            _thumbnail = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
        }
    }

    public event PropertyChangedEventHandler PropertyChanged;
}

/// <summary>How normal lyrics look on screen.</summary>
public sealed class TextStyleSettings
{
    public string FontFamily { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 80;
    public bool Bold { get; set; } = true;
    public bool Italic { get; set; }
    public bool Uppercase { get; set; }
    public string Color { get; set; } = "#FFFFFF";

    public bool OutlineOn { get; set; } = true;
    public string OutlineColor { get; set; } = "#000000";
    public double OutlineWidth { get; set; } = 3;

    public bool ShadowOn { get; set; } = true;
    public string ShadowColor { get; set; } = "#000000";
    public double ShadowBlur { get; set; } = 16;
    public double ShadowDepth { get; set; } = 4;

    /// <summary>Left, Center or Right.</summary>
    public string HAlign { get; set; } = "Center";
    /// <summary>Top, Middle or Bottom.</summary>
    public string VAlign { get; set; } = "Middle";

    public double Margin { get; set; } = 90;
    public double LineSpacing { get; set; } = 1.15;
    public bool AutoShrink { get; set; } = true;

    public bool FadeOn { get; set; } = true;
    /// <summary>How long the change from one slide to the next takes, in milliseconds.</summary>
    public double FadeMs { get; set; } = 350;
    /// <summary>One of Transitions.All (null in settings saved by older versions, which only had FadeOn).</summary>
    public string Transition { get; set; }
}

/// <summary>The ways one slide can change to the next. Songs and scripture each have their own choice.</summary>
public static class Transitions
{
    public sealed record Kind(string Key, string Label);

    public static readonly Kind[] All =
    {
        new("Cut", "None"),
        new("Fade", "Fade"),
        new("Dissolve", "Dissolve"),
        new("Slide", "Slide"),
        new("Push", "Push"),
        new("Rise", "Rise"),
        new("Zoom", "Zoom"),
    };

    public static string Of(TextStyleSettings s) =>
        All.Any(k => k.Key == s.Transition) ? s.Transition : s.FadeOn ? "Fade" : "Cut";

    /// <summary>True when the old words and the new words are on the screen together for a moment.</summary>
    public static bool Overlaps(string key) => key is not ("Cut" or "Fade");
}

public sealed class VfxParam
{
    public bool Enabled { get; set; } = true;
    public double Value { get; set; }
}

/// <summary>Settings for the glitch text effect (ported from the glitch VFX generator).</summary>
public sealed class GlitchSettings
{
    /// <summary>GlitchInOut, Strobe, Scramble, Pulse or Static.</summary>
    public string Mode { get; set; } = "GlitchInOut";

    public string Bg { get; set; } = "#07080F";
    public string Primary { get; set; } = "#F8FAFC";
    public string Secondary { get; set; } = "#00F5D4";
    public string Accent { get; set; } = "#FF006E";

    public VfxParam Freq { get; set; } = new() { Value = 55 };
    public VfxParam Aberration { get; set; } = new() { Value = 48 };
    public VfxParam Slice { get; set; } = new() { Value = 50 };
    public VfxParam Scanlines { get; set; } = new() { Value = 32 };
    public VfxParam Noise { get; set; } = new() { Value = 28 };
    public VfxParam Vignette { get; set; } = new() { Value = 55 };
    public bool VhsTracking { get; set; }
    public bool ShakeVideo { get; set; } = true;

    /// <summary>
    /// false (default): glitch in once, then hold the lyric with small glitches until you move on.
    /// true: the original looping cycle (glitch in, hold, glitch out, blank) which makes the text disappear periodically.
    /// </summary>
    public bool AutoCycle { get; set; }

    /// <summary>Empty = use the normal text font.</summary>
    public string FontFamily { get; set; } = "Impact";
    public bool Uppercase { get; set; } = true;
    public double SizeScale { get; set; } = 1.0;
}

public sealed class SongBook
{
    public List<Song> Songs { get; set; } = new();
}

public sealed class VideoLibrary
{
    public List<MediaItem> Videos { get; set; } = new();
}

/// <summary>A folder added to the Assets tab. Pictures and videos inside it are shown; every other file type is hidden.</summary>
public sealed class AssetFolder : INotifyPropertyChanged
{
    private bool _missing;

    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IncludeSubfolders { get; set; }
    /// <summary>The backgrounds that come with EasyPresent.</summary>
    public bool BuiltIn { get; set; }
    /// <summary>Files taken off this list in the app. The files themselves are never touched.</summary>
    public List<string> Hidden { get; set; } = new();

    [JsonIgnore]
    public bool Missing
    {
        get => _missing;
        set
        {
            if (_missing == value) return;
            _missing = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Missing)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
        }
    }

    [JsonIgnore] public string DisplayName => Missing ? $"{Name}  (folder not found)" : Name;

    public event PropertyChangedEventHandler PropertyChanged;
}

public sealed class AssetLibrary
{
    public List<AssetFolder> Folders { get; set; } = new();
}

/// <summary>One scripture that was shown, remembered so it can be shown again with a double-click.</summary>
public sealed class BibleHistoryEntry
{
    public string Abbr { get; set; } = "";
    public string BookName { get; set; } = "";
    public int Canon { get; set; }
    public int Chapter { get; set; }
    public string Range { get; set; } = "";

    public string Title => $"{BookName} {Chapter}:{Range}";
    public string Key => $"{Abbr}|{BookName}|{Chapter}|{Range}";
}

/// <summary>How scripture looks on the screen: verse text and its reference are styled and placed separately.</summary>
public sealed class ScriptureSettings
{
    public TextStyleSettings Text { get; set; } = new()
    {
        FontSize = 64,
        Bold = false,
        Margin = 90,
    };

    public TextStyleSettings Reference { get; set; } = new()
    {
        FontSize = 40,
        Bold = true,
        Color = "#FFD21F",
        VAlign = "Bottom",
        HAlign = "Center",
        Margin = 50,
        LineSpacing = 1.1,
    };

    /// <summary>Top, Bottom, BottomLast (bottom, last slide of the passage only) or Inline (part of the verse text).</summary>
    public string RefLocation { get; set; } = "Bottom";

    public bool Abbreviate { get; set; }
    public bool CompleteReference { get; set; }
    public bool BreakOnVerse { get; set; }
    public bool RefOnly { get; set; }
    public bool AutoFlow { get; set; } = true;
}

/// <summary>The moving announcement bar.</summary>
public sealed class AlertSettings
{
    /// <summary>What was typed last.</summary>
    public string Text { get; set; } = "";
    /// <summary>Top or Bottom.</summary>
    public string Place { get; set; } = "Bottom";
    public string BarColor { get; set; } = "#C62828";
    public string TextColor { get; set; } = "#FFFFFF";
    public string FontFamily { get; set; } = "Segoe UI";
    public bool Bold { get; set; } = true;
    /// <summary>Height of the bar, as a percentage of the screen's height.</summary>
    public double Size { get; set; } = 8;
    /// <summary>1 (slow) to 10 (fast).</summary>
    public double Speed { get; set; } = 4;
    /// <summary>How many times the words go by. 0 = until it is turned off.</summary>
    public int Times { get; set; }
}

/// <summary>Showing the same thing on a second laptop.</summary>
public sealed class LinkSettings
{
    /// <summary>Send (the main laptop), Receive (the second one), or empty until it has been chosen.</summary>
    public string Role { get; set; } = "";
    /// <summary>Tells this laptop from others that have the same name.</summary>
    public string Id { get; set; } = "";
    /// <summary>The code this laptop shows when it sends.</summary>
    public string Code { get; set; } = "";
    /// <summary>True: the second screen goes black while sending is off. False: it keeps the last slide.</summary>
    public bool BlackWhenOff { get; set; }
    /// <summary>Turn the link on when the app opens.</summary>
    public bool AtStart { get; set; }

    // The main laptop that this one received from last time.
    public string MainId { get; set; } = "";
    public string MainName { get; set; } = "";
    public string MainCode { get; set; } = "";
    /// <summary>The main laptop's address, typed by hand when it cannot be found.</summary>
    public string Address { get; set; } = "";
}

public sealed class AppSettings
{
    public LinkSettings Link { get; set; } = new();
    public AlertSettings Alert { get; set; } = new();
    /// <summary>True once the starter backgrounds have been added to Assets (so that removing them is remembered).</summary>
    public bool StarterAdded { get; set; }
    /// <summary>Bible versions left out of the list in the Bible tab.</summary>
    public List<string> HiddenBibles { get; set; } = new();

    public bool CheckForUpdates { get; set; } = true;
    public DateTime LastUpdateCheck { get; set; }
    /// <summary>The version that ran last time, to say so once after an update.</summary>
    public string LastVersion { get; set; }
    public TextStyleSettings Style { get; set; } = new();
    public ScriptureSettings Scripture { get; set; } = new();

    /// <summary>When a picture is chosen as the background, hide the lyrics / verse so the picture covers the whole screen.</summary>
    public bool ImageHidesText { get; set; } = true;

    /// <summary>Picture or video that goes behind scripture whenever a verse is put on the screen (empty = keep the current background).</summary>
    public string ScriptureBackground { get; set; }

    /// <summary>Picture or video that goes behind songs by default (empty = keep the current background).</summary>
    public string SongBackground { get; set; }
    public GlitchSettings Glitch { get; set; } = new();

    public double Volume { get; set; } = 0.8;
    public bool Muted { get; set; } = true;
    public bool Loop { get; set; } = true;
    public bool VideoFill { get; set; } = true;
    /// <summary>Path of the last background used (video or image).</summary>
    public string LastVideo { get; set; }

    /// <summary>Light, Dark or System.</summary>
    public string Appearance { get; set; } = "Light";

    /// <summary>Picture or video shown full-screen by the Logo button (Ctrl+L).</summary>
    public string LogoPath { get; set; }

    // Bible tab
    public string BibleAbbr { get; set; }
    public int BibleBook { get; set; } = 1;          // position in the standard order (John = 43)
    public int BibleChapter { get; set; } = 1;
    public int BibleVersesPerSlide { get; set; } = 1;
    public bool BibleShowReference { get; set; } = true;
    public bool BibleShowVersion { get; set; } = true;
    public bool BibleShowNumbers { get; set; }

    /// <summary>Scriptures that were put on the screen, newest first, so they can be picked again later.</summary>
    public List<BibleHistoryEntry> BibleHistory { get; set; } = new();

    /// <summary>Folder (in the Assets tab) that was open last time.</summary>
    public string LastAssetFolder { get; set; }

    /// <summary>Device name of the chosen output screen, or empty for "first external screen".</summary>
    public string OutputDevice { get; set; } = "";

    public double WindowWidth { get; set; } = 1440;
    public double WindowHeight { get; set; } = 880;
    public bool WindowMaximized { get; set; } = true;
    public double LeftColumn { get; set; } = 270;
    public double RightColumn { get; set; } = 440;

    /// <summary>How long Fade to black takes, in milliseconds.</summary>
    public double BlackMs { get; set; } = 800;
}

public static class SongSearch
{
    /// <summary>Lower-cases, strips accents/tone marks (ẹ→e, ọ́→o) and punctuation, so "dalailagbara" finds "d'àìlágbára".</summary>
    public static string Normalize(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        bool lastSpace = false;
        foreach (var c in d)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark) continue;
            if (char.IsPunctuation(c) || char.IsSymbol(c)) continue;
            if (char.IsWhiteSpace(c))
            {
                if (!lastSpace) sb.Append(' ');
                lastSpace = true;
                continue;
            }
            sb.Append(char.ToLowerInvariant(c));
            lastSpace = false;
        }
        return sb.ToString();
    }

    public static string[] Terms(string query) =>
        Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public static bool Matches(string key, string[] terms)
    {
        foreach (var t in terms)
            if (!key.Contains(t, StringComparison.Ordinal)) return false;
        return true;
    }
}

public static class GlitchPresets
{
    public sealed record Effect(string Name, double Freq, double Aberration, double Slice,
                                double Scanlines, double Noise, double Vignette, bool Vhs);

    public sealed record Palette(string Name, string Bg, string Primary, string Secondary, string Accent);

    public sealed record ModeInfo(string Key, string Label)
    {
        public override string ToString() => Label;
    }

    public static readonly Effect[] Effects =
    {
        new("Cyber Glitch",    55, 48, 50, 32, 28, 55, false),
        new("VHS Tracking",    42, 68, 35, 70, 55, 72, true),
        new("Chromatic Split", 22, 88, 14, 12, 15, 45, false),
        new("CRT Scanlines",   30, 36, 20, 92, 38, 82, false),
        new("Digital Slicing", 82, 52, 92, 20, 32, 48, false),
        new("Neon Pulse",      14, 28,  8, 15, 14, 65, false),
    };

    public static readonly Palette[] Palettes =
    {
        new("Cyber",   "#07080F", "#F8FAFC", "#00F5D4", "#FF006E"),
        new("Crimson", "#0B0406", "#FFF1F2", "#FF2A55", "#FFD166"),
        new("Matrix",  "#040B06", "#ECFDF5", "#39FF14", "#00B4D8"),
        new("Vapor",   "#11071F", "#FDF4FF", "#70D6FF", "#FF70A6"),
        new("Solar",   "#120802", "#FFFBEB", "#FF9F1C", "#FF4D00"),
        new("Arctic",  "#060C14", "#F0F9FF", "#7DD3FC", "#38BDF8"),
    };

    public static readonly ModeInfo[] Modes =
    {
        new("GlitchInOut", "Glitch In & Out"),
        new("Strobe",      "Strobe Flicker"),
        new("Scramble",    "Scramble Decode"),
        new("Pulse",       "Neon Pulse"),
        new("Static",      "Static Hold"),
    };

    public static void Apply(GlitchSettings g, Effect e)
    {
        Set(g.Freq, e.Freq);
        Set(g.Aberration, e.Aberration);
        Set(g.Slice, e.Slice);
        Set(g.Scanlines, e.Scanlines);
        Set(g.Noise, e.Noise);
        Set(g.Vignette, e.Vignette);
        g.VhsTracking = e.Vhs;

        static void Set(VfxParam p, double v) { p.Value = v; p.Enabled = v > 0; }
    }

    public static void Apply(GlitchSettings g, Palette p)
    {
        g.Bg = p.Bg; g.Primary = p.Primary; g.Secondary = p.Secondary; g.Accent = p.Accent;
    }
}

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using EasyPresent.Core;

namespace EasyPresent;

// Default backgrounds for songs and for scripture, and the right-click menu on pictures / videos.
public partial class MainWindow
{
    private TextBlock _scrBgLabel;
    private TextBlock _songBgLabel;

    // While verses are on the screen, the scripture background is always the one behind them.
    private bool _scriptureMode;
    private string _bgBeforeScripture;   // the background to bring back for songs (null = none)
    private string _bgOfScripture;       // what was behind the verse when a picture or video took its place

    private readonly Dictionary<ListBox, MediaItem> _menuTarget = new();

    private string DefaultBgPath(bool scripture)
    {
        var p = scripture ? _settings.ScriptureBackground : _settings.SongBackground;
        return !string.IsNullOrWhiteSpace(p) && File.Exists(p) ? p : null;
    }

    private MediaItem MediaItemFor(string path) =>
        _media.Concat(_assetItems).FirstOrDefault(m => IsSamePath(m.Path, path))
        ?? new MediaItem { Path = path, Name = System.IO.Path.GetFileNameWithoutExtension(path) };

    // ------------------------------------------------------------------ choosing the defaults

    private void AddBackgroundPicker(Panel host, bool scripture)
    {
        var label = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        if (scripture) _scrBgLabel = label; else _songBgLabel = label;
        AddRow(host, "File", label);

        var buttons = new WrapPanel();
        buttons.Children.Add(MakeButton("Choose...", () => ChooseDefaultBackground(scripture), "Btn"));
        buttons.Children.Add(MakeButton("Use current", () => SetDefaultBackground(scripture, _activePath, "There is no background on the screen right now."), "Btn"));
        buttons.Children.Add(MakeButton("None", () => SetDefaultBackground(scripture, null, null), "BtnQuiet"));
        AddRow(host, "", buttons);
        ShowDefaultBackgroundNames();
    }

    private void ShowDefaultBackgroundNames()
    {
        void Describe(TextBlock label, string p)
        {
            if (label == null) return;
            label.Text = string.IsNullOrWhiteSpace(p) ? "None (keeps whatever is playing)"
                : System.IO.Path.GetFileName(p) + (File.Exists(p) ? "" : "  (file not found)");
            label.ToolTip = string.IsNullOrWhiteSpace(p) ? null : p;
        }
        Describe(_scrBgLabel, _settings.ScriptureBackground);
        Describe(_songBgLabel, _settings.SongBackground);
    }

    private void ChooseDefaultBackground(bool scripture)
    {
        var exts = MediaItem.ImageExts.Concat(MediaItem.VideoExts).Select(e => "*" + e).ToList();
        var dlg = new OpenFileDialog
        {
            Title = scripture ? "Choose the background for scripture" : "Choose the background for songs",
            Filter = "Pictures and videos|" + string.Join(";", exts) + "|All files|*.*",
        };
        if (dlg.ShowDialog(this) == true) SetDefaultBackground(scripture, dlg.FileName, null);
    }

    /// <summary>Sets (or, with null, clears) the default background for scripture or for songs.</summary>
    private void SetDefaultBackground(bool scripture, string path, string missingMessage)
    {
        if (path != null && !File.Exists(path))
        {
            Status(missingMessage ?? "That file could not be found.");
            return;
        }
        if (path == null && missingMessage != null)
        {
            Status(missingMessage); // "Use current" with nothing on the screen
            return;
        }

        if (scripture) _settings.ScriptureBackground = path; else _settings.SongBackground = path;
        MarkSettingsDirty();
        ShowDefaultBackgroundNames();

        // Show the change straight away if that kind of slide is on the screen now.
        if (scripture == _scriptureMode)
        {
            if (path != null) ApplyBackgroundPath(path);
            else if (scripture) ApplyBackgroundPath(DefaultBgPath(scripture: false) ?? _bgBeforeScripture); // scripture default removed: go back
        }
    }

    private void SetScriptureBgMedia_Click(object sender, RoutedEventArgs e) => SetDefaultFrom(ListFor(sender).SelectedItem as MediaItem, true);

    private void SetScriptureBgAsset_Click(object sender, RoutedEventArgs e) => SetDefaultFrom(AssetList.SelectedItem as MediaItem, true);

    private void SetSongBgMedia_Click(object sender, RoutedEventArgs e) => SetDefaultFrom(ListFor(sender).SelectedItem as MediaItem, false);

    private void SetSongBgAsset_Click(object sender, RoutedEventArgs e) => SetDefaultFrom(AssetList.SelectedItem as MediaItem, false);

    private void SetDefaultFrom(MediaItem v, bool scripture)
    {
        if (v == null)
        {
            Status("Click a picture or video first.");
            return;
        }
        if (!File.Exists(v.Path))
        {
            Status("That file could not be found. It may have been moved or deleted.");
            return;
        }
        SetDefaultBackground(scripture, v.Path, null);
        Status($"{v.Name} is now the {(scripture ? "scripture" : "song")} background.");
    }

    // ------------------------------------------------------------------ switching with the slides

    /// <summary>Called whenever a slide goes live. Scripture slides always get the scripture background; songs get the song default.</summary>
    private void UpdateScriptureBackground(bool bible)
    {
        if (bible)
        {
            if (!_scriptureMode)
            {
                _scriptureMode = true;
                _bgBeforeScripture = _activePath;
            }
            // The scripture background always wins. Without one, a verse that was taken off for a picture
            // comes back on the background it had, not on that picture.
            var path = DefaultBgPath(scripture: true) ?? _bgOfScripture;
            if (path != null) ApplyBackgroundPath(path);
            _bgOfScripture = null;
            return;
        }

        _bgOfScripture = null;
        if (!_scriptureMode) return;
        _scriptureMode = false;

        var before = _bgBeforeScripture;
        _bgBeforeScripture = null;
        var songBg = DefaultBgPath(scripture: false);
        bool changedByScripture = DefaultBgPath(scripture: true) != null;
        ApplyBackgroundPath(songBg ?? (changedByScripture ? before : _activePath));
    }

    /// <summary>Puts a background on the screen (null = none) without treating it as the user's own choice.</summary>
    private void ApplyBackgroundPath(string path)
    {
        if (path == null && _activePath == null) return;
        if (IsSamePath(path, _activePath)) return;
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            UseMediaItem(MediaItemFor(path), fromUser: false, temporary: true);
            return;
        }
        _stage.ClearVideo();
        _activePath = null;
        MarkActiveTiles();
    }

    // ------------------------------------------------------------------ right-click menu

    private void BuildMediaMenus()
    {
        foreach (var list in new[] { VideoList, ImageList, AssetList })
        {
            var l = list;
            bool isAsset = ReferenceEquals(l, AssetList);
            var menu = new ContextMenu();

            void Add(string header, Action<MediaItem> act)
            {
                var mi = new MenuItem { Header = header };
                mi.Click += (_, _) =>
                {
                    if (_menuTarget.TryGetValue(l, out var t) && t != null) act(t);
                };
                menu.Items.Add(mi);
            }

            Add("Use", v => UseMediaItem(v));
            Add("Set as song background", v => SetDefaultFrom(v, false));
            Add("Set as scripture background", v => SetDefaultFrom(v, true));
            Add("Set as logo", v => SetLogoFrom(v));
            menu.Items.Add(new Separator());
            // Only ever takes it off the list: EasyPresent never deletes a file from the computer.
            if (isAsset) Add("Remove from this list", HideAsset);
            else Add("Remove from this list", RemoveFromList);

            l.ContextMenu = menu;
            l.PreviewMouseRightButtonDown += (_, e) =>
            {
                var c = ItemsControl.ContainerFromElement(l, e.OriginalSource as DependencyObject) as ListBoxItem;
                _menuTarget[l] = c?.DataContext as MediaItem;
                if (c != null) c.IsSelected = true;
            };
            l.ContextMenuOpening += (_, e) =>
            {
                if (!_menuTarget.TryGetValue(l, out var t) || t == null) e.Handled = true; // right-click on empty space
            };
        }
    }

    /// <summary>Takes a picture or video off the Media list. The file stays, and so does any job it has (logo, song or scripture background).</summary>
    private void RemoveFromList(MediaItem v)
    {
        _media.Remove(v);
        MarkVideosDirty();
        UpdateMediaCount();
    }
}

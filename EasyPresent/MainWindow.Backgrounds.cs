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

    private readonly Dictionary<ListBox, MediaItem> _menuTarget = new();

    private void InitBackgrounds()
    {
        BuildSongBackgroundUi();
        BuildMediaMenus();
    }

    private void BuildSongBackgroundUi()
    {
        SongBgPanel.Children.Add(Heading("BACKGROUND FOR SONGS", 14));
        AddBackgroundPicker(SongBgPanel, scripture: false);
    }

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
        var label = new TextBlock { Margin = new Thickness(2, 0, 0, 4), TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
        if (scripture) _scrBgLabel = label; else _songBgLabel = label;
        host.Children.Add(label);

        var row = new WrapPanel();
        var choose = new Button { Content = "Choose a picture or video...", Margin = new Thickness(2) };
        choose.Click += (_, _) => ChooseDefaultBackground(scripture);
        var useCurrent = new Button { Content = "Use the current background", Margin = new Thickness(2) };
        useCurrent.Click += (_, _) => SetDefaultBackground(scripture, _activePath, "There is no background playing right now. Start one first, or choose a file.");
        var none = new Button { Content = "None", ToolTip = "Keep whatever background is playing", Margin = new Thickness(2) };
        none.Click += (_, _) => SetDefaultBackground(scripture, null, null);
        row.Children.Add(choose);
        row.Children.Add(useCurrent);
        row.Children.Add(none);
        host.Children.Add(row);

        host.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("Hint"),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 520,
            Margin = new Thickness(2, 2, 0, 0),
            Text = scripture
                ? "Whenever scripture is on the screen, this is the background behind it, even if a video was playing. " +
                  "You can also right-click any picture or video in the Media or Assets tab."
                : "Songs use this background (it is also the one the app starts with, and the one songs return to after scripture). " +
                  "You can still pick another background for a song. Right-click any picture or video in the Media or Assets tab to set it.",
        });
        ShowDefaultBackgroundNames();
    }

    private void ShowDefaultBackgroundNames()
    {
        string Describe(string kind, string p) => string.IsNullOrWhiteSpace(p)
            ? $"Default {kind} background: none (it uses whatever background is playing)."
            : $"Default {kind} background: " + System.IO.Path.GetFileName(p) + (File.Exists(p) ? "" : "  (file not found)");
        if (_scrBgLabel != null) _scrBgLabel.Text = Describe("scripture", _settings.ScriptureBackground);
        if (_songBgLabel != null) _songBgLabel.Text = Describe("song", _settings.SongBackground);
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

        if (scripture) _settings.ScriptureBackground = path; else _settings.SongBackground = path;
        MarkSettingsDirty();
        ShowDefaultBackgroundNames();

        string kind = scripture ? "scripture" : "song";
        Status(path == null
            ? $"No default {kind} background any more."
            : $"Default {kind} background: {System.IO.Path.GetFileName(path)}");

        // Show the change straight away if that kind of slide is on the screen now.
        if (scripture == _scriptureMode)
        {
            if (path != null) ApplyBackgroundPath(path);
            else if (scripture) ApplyBackgroundPath(DefaultBgPath(scripture: false) ?? _bgBeforeScripture); // scripture default removed: go back
        }
    }

    private void SetScriptureBgMedia_Click(object sender, RoutedEventArgs e) => SetScriptureBgFrom(ListFor(sender).SelectedItem as MediaItem);

    private void SetScriptureBgAsset_Click(object sender, RoutedEventArgs e) => SetScriptureBgFrom(AssetList.SelectedItem as MediaItem);

    private void SetScriptureBgFrom(MediaItem v)
    {
        if (v == null)
        {
            Status("Click a picture or video first, then press Scripture background.");
            return;
        }
        SetDefaultFrom(v, true);
    }

    // Right-click menu items on a tile.
    private void SetDefaultFrom(MediaItem v, bool scripture) =>
        SetDefaultBackground(scripture, v.Path, "That file could not be found. It may have been moved or deleted.");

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
            var path = DefaultBgPath(scripture: true);
            if (path != null) ApplyBackgroundPath(path);
            return;
        }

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

            Add("Use as background", v => UseMediaItem(v));
            Add("Set as default song background", v => SetDefaultFrom(v, false));
            Add("Set as default scripture background", v => SetDefaultFrom(v, true));
            Add("Set as logo", v => SetLogoFrom(v));
            menu.Items.Add(new Separator());
            if (!isAsset)
                Add("Remove from list", v =>
                {
                    ForgetMedia(v);
                    Status("Removed from the library (the file itself was not deleted).");
                });
            Add("Delete file...", DeleteMediaFile);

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

    private void DeleteMediaFile(MediaItem v)
    {
        var answer = MessageBox.Show(this,
            $"Move this file to the Recycle Bin?\n\n{v.Path}\n\nIt will also disappear from EasyPresent.",
            "Delete file", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            if (File.Exists(v.Path))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(v.Path,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        catch (Exception ex)
        {
            Storage.Log("Could not delete " + v.Path + ": " + ex.Message);
            Status("Could not delete that file: " + ex.Message);
            return;
        }
        ForgetMedia(v);
        Status("Moved to the Recycle Bin: " + v.Name);
    }

    /// <summary>Takes a picture / video out of every list and stops using it as logo, background or default.</summary>
    private void ForgetMedia(MediaItem v)
    {
        string path = v.Path;
        var inLibrary = _media.Where(m => IsSamePath(m.Path, path)).ToList();
        foreach (var m in inLibrary) _media.Remove(m);
        if (inLibrary.Count > 0)
        {
            MarkVideosDirty();
            UpdateMediaCount();
        }
        foreach (var a in _assetItems.Where(a => IsSamePath(a.Path, path)).ToList()) _assetItems.Remove(a);

        if (IsSamePath(path, _settings.LogoPath)) ClearLogo_Click(this, new RoutedEventArgs());
        if (IsSamePath(path, _settings.ScriptureBackground)) { _settings.ScriptureBackground = null; MarkSettingsDirty(); }
        if (IsSamePath(path, _settings.SongBackground)) { _settings.SongBackground = null; MarkSettingsDirty(); }
        if (IsSamePath(path, _settings.LastVideo)) { _settings.LastVideo = null; MarkSettingsDirty(); }
        if (IsSamePath(path, _bgBeforeScripture)) _bgBeforeScripture = null;
        ShowDefaultBackgroundNames();

        if (IsSamePath(path, _activePath))
        {
            _stage.ClearVideo();
            _activePath = null;
            MarkActiveTiles();
        }
        UpdateAssetUi();
    }
}

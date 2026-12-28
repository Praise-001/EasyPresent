using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using EasyPresent.Core;

namespace EasyPresent;

// Assets tab (folders of pictures and videos) and the Logo button.
public partial class MainWindow
{
    private const int MaxAssets = 800;

    private readonly ObservableCollection<AssetFolder> _assetFolders = new();
    private readonly ObservableCollection<MediaItem> _assetItems = new();
    private ICollectionView _assetView;
    private bool _assetsDirty;
    private bool _assetScanning;
    private bool _assetTruncated;
    private int _assetTicket;
    private string _activePath;       // the picture or video that is the background right now

    // =====================================================================
    // Assets
    // =====================================================================
    private void InitAssets()
    {
        string starter = System.IO.Path.Combine(AppContext.BaseDirectory, "Backgrounds");
        foreach (var f in Storage.Load<AssetLibrary>("assets.json").Folders.Where(f => f != null && !string.IsNullOrWhiteSpace(f.Path)))
        {
            f.Hidden ??= new List<string>();
            if (f.BuiltIn) f.Path = starter; // the app may have been installed somewhere else since
            if (string.IsNullOrWhiteSpace(f.Name)) f.Name = FolderName(f.Path);
            f.Missing = !Directory.Exists(f.Path);
            _assetFolders.Add(f);
        }
        if (!_settings.StarterAdded && Directory.Exists(starter))
        {
            // The pictures and videos that come with the app. Taking the folder off the list is remembered.
            if (!_assetFolders.Any(f => f.BuiltIn))
                _assetFolders.Add(new AssetFolder { Path = starter, Name = "EasyPresent backgrounds", BuiltIn = true });
            _settings.StarterAdded = true;
            _settingsDirty = true;
            MarkAssetsDirty();
        }
        AssetFolderList.ItemsSource = _assetFolders;

        _assetView = new CollectionViewSource { Source = _assetItems }.View;
        _assetView.SortDescriptions.Add(new SortDescription(nameof(MediaItem.Name), ListSortDirection.Ascending));
        _assetView.Filter = o =>
        {
            var m = (MediaItem)o;
            if (AssetVideoRadio.IsChecked == true) return !m.IsImage;
            if (AssetImageRadio.IsChecked == true) return m.IsImage;
            return true;
        };
        AssetList.ItemsSource = _assetView;
        AssetAllRadio.IsChecked = true;

        // Look in the folder again whenever the Assets tab is opened or the window comes back to the front.
        MainTabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, MainTabs)) return; // ignore lists / inner tabs
            if (AssetsTab.IsSelected) RescanAssets();
        };

        var last = _settings.LastAssetFolder;
        var start = _assetFolders.FirstOrDefault(f => string.Equals(f.Path, last, StringComparison.OrdinalIgnoreCase))
                    ?? _assetFolders.FirstOrDefault();
        if (start != null) AssetFolderList.SelectedItem = start;
        UpdateAssetUi();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (!_loading && AssetsTab != null && AssetsTab.IsSelected) RescanAssets();
    }

    private static string FolderName(string path)
    {
        var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(name) ? path : name;
    }

    private void MarkAssetsDirty() { _assetsDirty = true; RestartSaveTimer(); }

    private void AddAssetFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Choose folders with pictures and videos", Multiselect = true };
        if (dlg.ShowDialog(this) == true) AddAssetFolders(dlg.FolderNames);
    }

    private void AddAssetFolders(IEnumerable<string> paths)
    {
        int added = 0;
        AssetFolder last = null;
        foreach (var p in paths)
        {
            if (string.IsNullOrWhiteSpace(p) || !Directory.Exists(p)) continue;
            var full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(p));
            var existing = _assetFolders.FirstOrDefault(f =>
                string.Equals(System.IO.Path.TrimEndingDirectorySeparator(f.Path), full, StringComparison.OrdinalIgnoreCase));
            if (existing != null) { last = existing; continue; }

            last = new AssetFolder { Path = full, Name = FolderName(full) };
            _assetFolders.Add(last);
            added++;
        }
        if (added > 0) MarkAssetsDirty();
        if (last != null)
        {
            AssetFolderList.SelectedItem = last;
            MainTabs.SelectedItem = AssetsTab;
        }
        if (added == 0) Status(last != null ? "That folder is already in the list." : "No folder was added.");
    }

    private void RemoveAssetFolder_Click(object sender, RoutedEventArgs e)
    {
        if (AssetFolderList.SelectedItem is not AssetFolder f) return;
        int idx = AssetFolderList.SelectedIndex;
        _assetFolders.Remove(f);
        MarkAssetsDirty();
        if (_assetFolders.Count > 0) AssetFolderList.SelectedIndex = Math.Min(idx, _assetFolders.Count - 1);
        else { _assetItems.Clear(); UpdateAssetUi(); }
    }

    private void AssetFolder_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (AssetList == null) return; // still loading the window
        _assetItems.Clear();
        _assetTruncated = false;
        if (AssetFolderList.SelectedItem is AssetFolder f)
        {
            _settings.LastAssetFolder = f.Path;
            MarkSettingsDirty();
        }
        UpdateAssetUi();
        RescanAssets();
    }

    private void AssetSub_Click(object sender, RoutedEventArgs e)
    {
        if (AssetFolderList.SelectedItem is not AssetFolder f) return;
        f.IncludeSubfolders = AssetSubChk.IsChecked == true;
        MarkAssetsDirty();
        RescanAssets();
    }

    private void RemoveAsset_Click(object sender, RoutedEventArgs e)
    {
        if (AssetList.SelectedItem is MediaItem v) HideAsset(v);
    }

    /// <summary>Takes a picture or video off this list only. The file in the folder on the computer is not touched.</summary>
    private void HideAsset(MediaItem v)
    {
        if (AssetFolderList.SelectedItem is not AssetFolder folder) return;
        folder.Hidden.Add(System.IO.Path.GetRelativePath(folder.Path, v.Path));
        MarkAssetsDirty();
        _assetItems.Remove(v);
        UpdateAssetUi();
        Status("Removed from this list only. To bring it back, right-click the folder.");
    }

    private void AssetUnhide_Click(object sender, RoutedEventArgs e)
    {
        if (AssetFolderList.SelectedItem is not AssetFolder folder) return;
        folder.Hidden.Clear();
        MarkAssetsDirty();
        RescanAssets();
    }

    private void AssetFolderList_RightDown(object sender, MouseButtonEventArgs e)
    {
        // Right-click also selects the folder, so the menu is about the one under the mouse.
        if (ItemsControl.ContainerFromElement(AssetFolderList, e.OriginalSource as DependencyObject) is ListBoxItem row) row.IsSelected = true;
    }

    private void RefreshAssets_Click(object sender, RoutedEventArgs e) => RescanAssets();

    private void AssetFilter_Click(object sender, RoutedEventArgs e)
    {
        _assetView.Refresh();
        UpdateAssetUi();
    }

    private async void RescanAssets()
    {
        if (AssetsTab == null || !AssetsTab.IsSelected) return;
        int ticket = ++_assetTicket;

        if (AssetFolderList.SelectedItem is not AssetFolder folder)
        {
            _assetItems.Clear();
            UpdateAssetUi();
            return;
        }

        folder.Missing = !Directory.Exists(folder.Path);
        if (folder.Missing)
        {
            _assetItems.Clear();
            UpdateAssetUi();
            return;
        }

        string dir = folder.Path;
        bool sub = folder.IncludeSubfolders;
        var hidden = new HashSet<string>(folder.Hidden, StringComparer.OrdinalIgnoreCase);
        _assetScanning = true;
        UpdateAssetUi();

        (List<string> Files, bool Truncated) result;
        try
        {
            result = await Task.Run(() => ScanFolder(dir, sub, hidden));
        }
        catch (Exception ex)
        {
            Storage.Log("Folder scan failed for " + dir + ": " + ex.Message);
            if (ticket == _assetTicket) { _assetScanning = false; UpdateAssetUi(); Status("Could not read that folder: " + ex.Message); }
            return;
        }
        if (ticket != _assetTicket) return; // another folder was chosen meanwhile

        _assetScanning = false;
        _assetTruncated = result.Truncated;
        MergeAssets(result.Files);
        UpdateAssetUi();
    }

    /// <summary>Lists only pictures and videos. Every other kind of file is ignored, so it never appears in the app.</summary>
    private static (List<string> Files, bool Truncated) ScanFolder(string dir, bool subfolders, HashSet<string> hidden)
    {
        var files = new List<string>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = subfolders,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };
        foreach (var f in Directory.EnumerateFiles(dir, "*", options))
        {
            var name = System.IO.Path.GetFileName(f);
            if (name.StartsWith("._", StringComparison.Ordinal)) continue; // junk files created by Mac computers
            var ext = System.IO.Path.GetExtension(f).ToLowerInvariant();
            if (!MediaItem.VideoExts.Contains(ext) && !MediaItem.ImageExts.Contains(ext)) continue;
            if (hidden.Contains(System.IO.Path.GetRelativePath(dir, f))) continue;
            if (files.Count >= MaxAssets) return (files, true);
            files.Add(f);
        }
        return (files, false);
    }

    /// <summary>Adds new files and drops vanished ones without disturbing the tiles that stay (so nothing flickers).</summary>
    private void MergeAssets(List<string> files)
    {
        var found = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _assetItems.Where(i => !found.Contains(i.Path)).ToList())
            _assetItems.Remove(gone);

        var have = new HashSet<string>(_assetItems.Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            if (have.Contains(f)) continue;
            var item = new MediaItem
            {
                Path = f,
                Name = System.IO.Path.GetFileNameWithoutExtension(f),
                IsActive = IsSamePath(f, _activePath),
                IsLogo = IsSamePath(f, _settings.LogoPath),
            };
            _assetItems.Add(item);
            Thumbnails.Request(item);
        }
    }

    private static bool IsSamePath(string a, string b) =>
        !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void UpdateAssetUi()
    {
        if (AssetCountText == null) return;
        var folder = AssetFolderList.SelectedItem as AssetFolder;
        AssetSubChk.IsEnabled = folder != null;
        AssetSubChk.IsChecked = folder?.IncludeSubfolders == true;

        string empty = null;
        if (_assetFolders.Count == 0)
            empty = "Drop a folder of pictures and videos here, or press + to add one.";
        else if (folder == null)
            empty = "Choose a folder.";
        else if (folder.Missing)
            empty = "This folder could not be found. It may have been moved, or its drive is not connected.";
        else if (_assetScanning && _assetItems.Count == 0)
            empty = "Looking inside the folder…";
        else if (_assetItems.Count == 0)
            empty = folder.Hidden.Count > 0 ? "Everything in this folder was removed from the list. Right-click the folder to bring it back." : "This folder has no pictures or videos.";

        AssetEmptyText.Text = empty ?? "";
        AssetEmptyText.Visibility = empty == null ? Visibility.Collapsed : Visibility.Visible;

        int videos = _assetItems.Count(i => !i.IsImage);
        int images = _assetItems.Count - videos;
        AssetCountText.Text = folder == null || folder.Missing
            ? ""
            : $"{Count(videos, "video")}, {Count(images, "image")}" + (_assetTruncated ? $" (first {MaxAssets} only)" : "");
    }

    private void UseAsset_Click(object sender, RoutedEventArgs e)
    {
        if (AssetList.SelectedItem is MediaItem v) UseMediaItem(v);
        else Status("Click a picture or video first.");
    }

    private void Asset_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Asset_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] items) return;
        var folders = items.Where(Directory.Exists).ToList();
        if (folders.Count == 0)
        {
            Status("Drop a folder here. To add single files, use the Media tab.");
            return;
        }
        AddAssetFolders(folders);
    }

    /// <summary>Green "ON SCREEN" frame on whichever tile (in Media or Assets) is the current background.</summary>
    private void MarkActiveTiles()
    {
        foreach (var m in _media.Concat(_assetItems)) m.IsActive = IsSamePath(m.Path, _activePath);
    }

    // =====================================================================
    // Logo (Ctrl+L): covers the whole screen with a chosen picture or video
    // =====================================================================
    private void MarkLogoTiles()
    {
        foreach (var m in _media.Concat(_assetItems)) m.IsLogo = IsSamePath(m.Path, _settings.LogoPath);
    }

    private void SetLogoMedia_Click(object sender, RoutedEventArgs e) => SetLogoFrom(ListFor(sender).SelectedItem as MediaItem);

    private void SetLogoAsset_Click(object sender, RoutedEventArgs e) => SetLogoFrom(AssetList.SelectedItem as MediaItem);

    private void SetLogoFrom(MediaItem v)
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
        try
        {
            _stage.SetLogo(v.Path);
        }
        catch (Exception ex)
        {
            Storage.Log("Could not use logo " + v.Path + ": " + ex.Message);
            Status("Could not use that file as the logo: " + ex.Message);
            return;
        }
        _settings.LogoPath = v.Path;
        MarkSettingsDirty();
        MarkLogoTiles();
        SyncToggles();
        Status($"{v.Name} is now the logo.");
    }

    private void ClearLogo_Click(object sender, RoutedEventArgs e)
    {
        _stage.SetLogoActive(false);
        _stage.SetLogo(null);
        _settings.LogoPath = null;
        MarkSettingsDirty();
        MarkLogoTiles();
        SyncToggles();
    }

    private void Logo_Click(object sender, RoutedEventArgs e) => SetLogoOn(LogoBtn.IsChecked == true);

    private void ToggleLogo() => SetLogoOn(!_stage.LogoActive);

    private void SetLogoOn(bool on)
    {
        if (on && !_stage.SetLogoActive(true))
        {
            SyncToggles();
            Status("No logo yet. In Media or Assets, click a picture and choose Set as, Logo.");
            return;
        }
        if (!on) _stage.SetLogoActive(false);
        SyncToggles();
    }
}

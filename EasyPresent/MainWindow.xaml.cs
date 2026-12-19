using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using EasyPresent.Core;
using EasyPresent.Rendering;

namespace EasyPresent;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly ObservableCollection<Song> _songs = new();
    private readonly ObservableCollection<MediaItem> _media = new();
    private ICollectionView _videoView;
    private ICollectionView _imageView;
    private readonly ObservableCollection<Slide> _slides = new();
    private readonly ICollectionView _songView;
    private readonly StageState _stage;
    private readonly StageView _preview;
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _slideTimer;
    private readonly List<Action> _glitchRefresh = new();
    private readonly List<ToggleButton> _posButtons = new();

    private bool _songsDirty, _videosDirty, _settingsDirty;
    private bool _loading = true;
    private string[] _searchTerms = Array.Empty<string>();
    private List<MonitorInfo> _monitors = new();
    private OutputWindow _output;
    private string _outputDevice;
    private Song _liveSong;
    private int _liveIndex = -1;

    public MainWindow()
    {
        InitializeComponent();

        _settings = Storage.Load<AppSettings>("settings.json");

        _stage = new StageState(_settings.Style, _settings.Glitch, _settings.Scripture)
        {
            Loop = _settings.Loop,
            VideoFill = _settings.VideoFill,
        };
        _stage.Player.IsMuted = _settings.Muted;
        _stage.Player.Volume = Math.Clamp(_settings.Volume, 0, 1);
        _stage.VideoChanged += UpdateVideoUi;
        _stage.MediaError += msg =>
        {
            Status("Video problem: " + msg);
            // The status bar is easy to miss, so say it out loud once for each kind of file.
            string key = System.IO.Path.GetExtension(_stage.VideoPath ?? "").ToLowerInvariant();
            if (_shownVideoHelp.Add(key))
                MessageBox.Show(this, msg, "This video will not play", MessageBoxButton.OK, MessageBoxImage.Information);
        };

        _preview = new StageView(_stage);
        PreviewBox.Child = _preview;

        // ----- data -----
        LoadSongs();
        LoadVideos();
        _songView = CollectionViewSource.GetDefaultView(_songs);
        _songView.Filter = o => _searchTerms.Length == 0 || SongSearch.Matches(((Song)o).SearchKey, _searchTerms);
        SongList.ItemsSource = _songView;
        SongList.ItemContainerStyle = CompactItemStyle(5); // slimmer song rows, so more songs fit in view
        // One shared library, shown as two separate tabs: videos and images.
        _videoView = new CollectionViewSource { Source = _media }.View;
        _videoView.Filter = o => !((MediaItem)o).IsImage;
        _imageView = new CollectionViewSource { Source = _media }.View;
        _imageView.Filter = o => ((MediaItem)o).IsImage;
        VideoList.ItemsSource = _videoView;
        ImageList.ItemsSource = _imageView;
        SlideList.ItemsSource = _slides;
        SongSearchBox.TextChanged += (_, _) =>
        {
            _searchTerms = SongSearch.Terms(SongSearchBox.Text);
            _songView.Refresh();
            UpdateSongCount();
        };

        // ----- timers -----
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveAll(); };
        _slideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _slideTimer.Tick += (_, _) => { _slideTimer.Stop(); RefreshSlides(); };

        // ----- window size from last time -----
        Width = Math.Max(MinWidth, _settings.WindowWidth);
        Height = Math.Max(MinHeight, _settings.WindowHeight);
        if (_settings.WindowMaximized) WindowState = WindowState.Maximized;
        SongbookCol.Width = new GridLength(Math.Clamp(_settings.LeftColumn, 200, 600));
        RightCol.Width = new GridLength(Math.Clamp(_settings.RightColumn, 400, 900));

        // ----- controls -----
        BuildPositionGrid();
        BuildStyleTab();
        BuildGlitchTab();
        BuildQuickGlitchBoxes();
        LoadLiveControls();
        InitPresentations();
        InitAssets();
        InitBible();
        BuildScriptureTab();
        InitBackgrounds();
        InitAppearanceUi();
        RefreshMonitors();

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        _loading = false;
        UpdateSongCount();
        UpdateMediaCount();
        UpdateVideoUi();
        if (_songs.Count > 0) SongList.SelectedIndex = 0;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        // The logo chosen last time (it only appears when you press Ctrl+L).
        var logo = _settings.LogoPath;
        if (!string.IsNullOrWhiteSpace(logo) && File.Exists(logo))
        {
            try { _stage.SetLogo(logo); MarkLogoTiles(); }
            catch (Exception ex) { Storage.Log("Could not load logo " + logo + ": " + ex.Message); }
        }

        // Start with the background you used last time.
        var last = DefaultBgPath(scripture: false) ?? _settings.LastVideo;
        if (!string.IsNullOrWhiteSpace(last) && File.Exists(last))
        {
            var item = _media.FirstOrDefault(m => string.Equals(m.Path, last, StringComparison.OrdinalIgnoreCase))
                       ?? new MediaItem { Path = last, Name = System.IO.Path.GetFileNameWithoutExtension(last) };
            UseMediaItem(item, fromUser: false);
        }
    }

    // =====================================================================
    // Loading and saving
    // =====================================================================
    private void LoadSongs()
    {
        bool existed = Storage.Exists("songs.json");
        var list = Storage.Load<SongBook>("songs.json").Songs
            .Where(s => s != null)
            .OrderBy(s => s.Title ?? "", StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (!existed)
        {
            list.Add(new Song
            {
                Title = "Welcome to EasyPresent (sample)",
                Lyrics =
                    "[Verse 1]\nType or paste your lyrics here\nLeave a blank line to start a new slide\n\n" +
                    "[Chorus]\nClick a slide on the right to put it on the screen\nUse the arrow keys to go to the next one\n\n" +
                    "[Bridge]\nPress Ctrl+G to glitch the line that is showing",
            });
        }

        foreach (var s in list)
        {
            s.PropertyChanged += Song_Changed;
            _songs.Add(s);
        }
    }

    private void LoadVideos()
    {
        foreach (var v in Storage.Load<VideoLibrary>("videos.json").Videos.Where(v => v != null && !string.IsNullOrWhiteSpace(v.Path)))
        {
            v.Missing = !File.Exists(v.Path);
            if (string.IsNullOrWhiteSpace(v.Name)) v.Name = System.IO.Path.GetFileNameWithoutExtension(v.Path);
            _media.Add(v);
            if (!v.Missing) Thumbnails.Request(v);
        }
    }

    private void Song_Changed(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Song.DisplayTitle)) return;
        MarkSongsDirty();
        if (e.PropertyName == nameof(Song.Lyrics) && sender == SongList.SelectedItem)
        {
            _slideTimer.Stop();
            _slideTimer.Start();
        }
    }

    private void MarkSongsDirty() { _songsDirty = true; RestartSaveTimer(); }
    private void MarkVideosDirty() { _videosDirty = true; RestartSaveTimer(); }
    private void MarkSettingsDirty() { if (_loading) return; _settingsDirty = true; RestartSaveTimer(); }

    private void RestartSaveTimer()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveAll()
    {
        try
        {
            if (_songsDirty) { _songsDirty = false; Storage.Save("songs.json", new SongBook { Songs = _songs.ToList() }); }
            if (_videosDirty) { _videosDirty = false; Storage.Save("videos.json", new VideoLibrary { Videos = _media.ToList() }); }
            if (_presDirty) { _presDirty = false; Storage.Save("presentations.json", new PresentationLibrary { Items = _presentations.ToList() }); }
            if (_assetsDirty) { _assetsDirty = false; Storage.Save("assets.json", new AssetLibrary { Folders = _assetFolders.ToList() }); }
            if (_settingsDirty) { _settingsDirty = false; Storage.Save("settings.json", _settings); }
        }
        catch (Exception ex)
        {
            Storage.Log("Save failed: " + ex);
            Status("Could not save: " + ex.Message);
        }
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        _settings.WindowMaximized = WindowState == WindowState.Maximized;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (bounds.Width > 100) { _settings.WindowWidth = bounds.Width; _settings.WindowHeight = bounds.Height; }
        _settings.LeftColumn = SongbookCol.ActualWidth;
        _settings.RightColumn = RightCol.ActualWidth;
        _songsDirty = _videosDirty = _settingsDirty = _presDirty = _assetsDirty = true;
        SaveAll();

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _output?.Close();
        _stage.Glitch.SetRunning(false);
        _stage.Player.Close();
    }

    private void Status(string text) => StatusText.Text = text;

    // =====================================================================
    // Songbook
    // =====================================================================
    private void UpdateSongCount()
    {
        int shown = _songView.Cast<object>().Count();
        SongCountText.Text = _searchTerms.Length == 0 ? $"{_songs.Count} songs" : $"{shown} of {_songs.Count}";
    }

    private void NewSong_Click(object sender, RoutedEventArgs e)
    {
        SongSearchBox.Clear(); // otherwise the new song could be hidden by the current search
        var s = new Song { Title = "New song" };
        s.PropertyChanged += Song_Changed;
        _songs.Insert(0, s);
        MarkSongsDirty();
        UpdateSongCount();
        SongList.SelectedItem = s;
        SongList.ScrollIntoView(s);
        MainTabs.SelectedIndex = 0; // Songs tab
        TitleBox.Focus();
        TitleBox.SelectAll();
    }

    private void DeleteSong_Click(object sender, RoutedEventArgs e)
    {
        if (SongList.SelectedItem is not Song s) return;
        var answer = MessageBox.Show(this, $"Delete \"{s.DisplayTitle}\" from the songbook?", "Delete song",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        int idx = SongList.SelectedIndex;
        s.PropertyChanged -= Song_Changed;
        _songs.Remove(s);
        if (_liveSong == s) { _liveSong = null; _liveIndex = -1; }
        MarkSongsDirty();
        UpdateSongCount();
        if (SongList.Items.Count > 0) SongList.SelectedIndex = Math.Min(idx, SongList.Items.Count - 1);
    }

    private void SongList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RefreshSlides();
    }

    private void RefreshSlides()
    {
        _slideSource = SlideSource.Song;
        _slides.Clear();
        if (SongList.SelectedItem is Song song)
        {
            foreach (var sl in LyricsParser.Parse(song.Lyrics)) _slides.Add(sl);
            if (_liveSong == song && _liveIndex >= 0 && _liveIndex < _slides.Count)
                SlideList.SelectedIndex = _liveIndex;
            Status(_slides.Count == 0
                ? "This song has no lyrics yet. Type them in the Song tab."
                : $"{_slides.Count} slides. Click one to put it on the screen. Arrow keys move between slides.");
        }
    }

    private void InsertLabel(string tag)
    {
        if (SongList.SelectedItem == null) return;
        int pos = LyricsBox.SelectionStart;
        string before = LyricsBox.Text.Substring(0, Math.Min(pos, LyricsBox.Text.Length)).Replace("\r", "");
        string lead = before.Length == 0 || before.EndsWith("\n\n") ? "" : (before.EndsWith("\n") ? "\n" : "\n\n");
        LyricsBox.SelectedText = lead + tag + "\n";
        LyricsBox.CaretIndex = LyricsBox.SelectionStart + LyricsBox.SelectionLength;
        LyricsBox.Focus();
    }

    private void InsertVerse_Click(object sender, RoutedEventArgs e) => InsertLabel("[Verse]");
    private void InsertChorus_Click(object sender, RoutedEventArgs e) => InsertLabel("[Chorus]");
    private void InsertBridge_Click(object sender, RoutedEventArgs e) => InsertLabel("[Bridge]");

    // =====================================================================
    // Slides: putting lyrics on the screen
    // =====================================================================
    private void Slide_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem item && item.DataContext is Slide s) GoToSlide(s.Index);
    }

    private void GoToSlide(int index)
    {
        if (index < 0 || index >= _slides.Count) return;
        var slide = _slides[index];
        if (_stage.HasSlide) CloseSlide(); // choosing a lyric slide takes the PDF / PowerPoint page off the screen
        _liveSong = _slideSource == SlideSource.Song ? SongList.SelectedItem as Song : null;
        _liveIndex = index;

        SlideList.SelectedIndex = index;
        SlideList.ScrollIntoView(slide);

        bool changed = slide.Text != _stage.DisplayedText;
        if (changed && OneShotChk.IsChecked == true && _stage.GlitchEnabled)
            SetGlitch(false); // glitch was only meant for the previous slide

        UpdateScriptureBackground(_slideSource == SlideSource.Bible);
        var (stageText, stageRef) = StageTextFor(slide);
        _stage.SetText(stageText, stageRef, _slideSource == SlideSource.Bible);
        if (!_stage.TextVisible) _stage.SetTextVisible(true);
        SyncToggles();
        Status($"On screen: {(_slideSource == SlideSource.Bible ? _passageTitle : _liveSong?.DisplayTitle)}  ·  {slide.Label}");
    }

    private void NextSlide() => GoToSlide(Math.Max(0, SlideList.SelectedIndex + 1));
    private void PrevSlide() => GoToSlide(Math.Max(0, SlideList.SelectedIndex - 1));

    // =====================================================================
    // Keyboard shortcuts
    // =====================================================================
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.N: NewSong_Click(this, new RoutedEventArgs()); e.Handled = true; break;
                case Key.P: TogglePresent(); e.Handled = true; break;
                case Key.T: ToggleText(); e.Handled = true; break;
                case Key.G: ToggleGlitch(); e.Handled = true; break;
                case Key.M: ToggleMute(); e.Handled = true; break;
                case Key.L: ToggleLogo(); e.Handled = true; break;
                case Key.B:
                    MainTabs.SelectedItem = BibleTab;
                    BibleRefBox.Focus();
                    BibleRefBox.SelectAll();
                    e.Handled = true;
                    break;
                case Key.F when BibleTab.IsSelected:
                    BibleSearchBox.Focus();
                    BibleSearchBox.SelectAll();
                    e.Handled = true;
                    break;
            }
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.None) return;

        var focus = Keyboard.FocusedElement as DependencyObject;
        if (focus is TextBoxBase) return;                                // typing
        if (focus is ComboBox { IsDropDownOpen: true }) return;
        bool inLists = focus != null && (SongList.IsAncestorOf(focus) || VideoList.IsAncestorOf(focus) || ImageList.IsAncestorOf(focus) || PresList.IsAncestorOf(focus) || MediaCategoryList.IsAncestorOf(focus) || AssetList.IsAncestorOf(focus) || AssetFolderList.IsAncestorOf(focus) || BibleBookList.IsAncestorOf(focus) || BibleChapterList.IsAncestorOf(focus) || BibleVerseList.IsAncestorOf(focus) || BibleVersionList.IsAncestorOf(focus) || BibleHistoryList.IsAncestorOf(focus) || BibleSearchList.IsAncestorOf(focus));

        if (e.Key == Key.Enter && focus != null && SongList.IsAncestorOf(focus))
        {
            GoToSlide(0);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter && focus != null && BibleVerseList.IsAncestorOf(focus))
        {
            ShowSelectedVerses();
            e.Handled = true;
            return;
        }
        if (inLists) return; // let the arrow keys move through songs / videos / files

        // A PDF / PowerPoint page is on screen: the keys turn its pages.
        if (_stage.HasSlide)
        {
            switch (e.Key)
            {
                case Key.Right:
                case Key.Down:
                case Key.PageDown:
                case Key.Space:
                    PresStep(+1); e.Handled = true; break;
                case Key.Left:
                case Key.Up:
                case Key.PageUp:
                    PresStep(-1); e.Handled = true; break;
                case Key.Home: PresGoTo(false); e.Handled = true; break;
                case Key.End: PresGoTo(true); e.Handled = true; break;
                case Key.Escape: CloseSlide(); e.Handled = true; break;
            }
            return;
        }
        if (focus != null && PageList.IsAncestorOf(focus)) return; // just browsing thumbnails

        switch (e.Key)
        {
            case Key.Right:
            case Key.Down:
            case Key.PageDown:
                NextSlide(); e.Handled = true; break;
            case Key.Left:
            case Key.Up:
            case Key.PageUp:
                PrevSlide(); e.Handled = true; break;
            case Key.Home:
                GoToSlide(0); e.Handled = true; break;
            case Key.End:
                GoToSlide(_slides.Count - 1); e.Handled = true; break;
        }
    }

    // =====================================================================
    // Live toggles: present / text / glitch / mute
    // =====================================================================
    private void Present_Click(object sender, RoutedEventArgs e) => TogglePresent();
    private void Text_Click(object sender, RoutedEventArgs e) => ToggleText(fromButton: true);
    private void Glitch_Click(object sender, RoutedEventArgs e) => ToggleGlitch(fromButton: true);
    private void Mute_Click(object sender, RoutedEventArgs e) => ToggleMute(fromButton: true);

    private void ToggleText(bool fromButton = false)
    {
        _stage.SetTextVisible(!_stage.TextVisible);
        SyncToggles();
        Status(_stage.TextVisible ? "Text is showing." : "Text hidden. Only the video is on the screen.");
    }

    private void ToggleGlitch(bool fromButton = false)
    {
        SetGlitch(!_stage.GlitchEnabled);
        Status(_stage.GlitchEnabled ? "Glitch effect on." : "Glitch effect off.");
    }

    private void SetGlitch(bool on)
    {
        _stage.SetGlitchEnabled(on);
        if (on) _stage.Glitch.Restart();
        SyncToggles();
    }

    private void ToggleMute(bool fromButton = false)
    {
        _stage.Player.IsMuted = !_stage.Player.IsMuted;
        _settings.Muted = _stage.Player.IsMuted;
        MarkSettingsDirty();
        SyncToggles();
        Status(_stage.Player.IsMuted ? "Video sound muted." : "Video sound on.");
    }

    private void SyncToggles()
    {
        PresentBtn.IsChecked = _output != null;
        TextBtn.IsChecked = _stage.TextVisible;
        GlitchBtn.IsChecked = _stage.GlitchEnabled;
        MuteBtn.IsChecked = _stage.Player.IsMuted;
        LogoBtn.IsChecked = _stage.LogoActive;
        MuteBtn.Content = _stage.Player.IsMuted ? "Muted  (Ctrl+M)" : "Sound on  (Ctrl+M)";
    }

    private void OneShot_Click(object sender, RoutedEventArgs e) { }

    // =====================================================================
    // Projector output
    // =====================================================================
    private void TogglePresent()
    {
        if (_output != null)
        {
            _output.Close(); // the Closed handler resets everything
            return;
        }

        RefreshMonitors();
        var m = ScreenBox.SelectedItem as MonitorInfo ?? _monitors.FirstOrDefault();
        if (m == null)
        {
            Status("No screen was found.");
            SyncToggles();
            return;
        }

        bool windowed = m.IsPrimary; // never cover the control panel
        _stage.SetStageSize(windowed ? 1920 : m.Width, windowed ? 1080 : m.Height);

        _outputDevice = m.Device;
        var win = new OutputWindow(_stage, m, windowed);
        _output = win;
        win.Closed += (_, _) =>
        {
            if (_output == win) _output = null;
            SyncToggles();
            Status("Output closed.");
        };
        win.Show();
        Activate(); // keep keyboard focus here, not on the projector

        SyncToggles();
        Status(windowed
            ? "Only one screen found, so the output opened in a window. Connect a projector and press Ctrl+P twice to use it."
            : $"Presenting on screen {m.Number}. Ctrl+P again to stop.");
    }

    private void RefreshMonitors()
    {
        bool wasLoading = _loading;
        _loading = true;
        _monitors = Monitors.GetAll();
        ScreenBox.ItemsSource = null;
        ScreenBox.ItemsSource = _monitors;

        MonitorInfo pick = _monitors.FirstOrDefault(x => x.Device == _settings.OutputDevice)
                           ?? _monitors.FirstOrDefault(x => !x.IsPrimary)
                           ?? _monitors.FirstOrDefault();
        ScreenBox.SelectedItem = pick;
        _loading = wasLoading;
    }

    private void RefreshScreens_Click(object sender, RoutedEventArgs e)
    {
        RefreshMonitors();
        Status(_monitors.Count > 1 ? $"{_monitors.Count} screens found." : "Only one screen found.");
    }

    private void ScreenBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ScreenBox.SelectedItem is not MonitorInfo m) return;
        _settings.OutputDevice = m.Device;
        MarkSettingsDirty();
        if (_output != null)
        {
            _output.Close();
            TogglePresent(); // reopen on the newly chosen screen
        }
    }

    private void OnDisplaySettingsChanged(object sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            RefreshMonitors();
            if (_output == null) return;
            bool stillThere = _monitors.Any(x => x.Device == _outputDevice);
            _output.Close();
            if (stillThere) TogglePresent();     // resolution changed: reopen on the same screen
            else Status("The projector was disconnected. Output closed.");
        }));
    }

    // =====================================================================
    // Videos
    // =====================================================================
    private bool ImagesSelected => MediaCategoryList.SelectedIndex == 1;

    private bool IsImageTag(object sender) => ImagesSelected;

    private void MediaCategory_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (VideoList == null || ImageList == null || AddMediaBtn == null) return; // still loading the window
        bool images = ImagesSelected;
        VideoList.Visibility = images ? Visibility.Collapsed : Visibility.Visible;
        ImageList.Visibility = images ? Visibility.Visible : Visibility.Collapsed;
        AddMediaBtn.Content = images ? "+ Add images" : "+ Add videos";
        UpdateMediaCount();
    }

    private ListBox ListFor(object sender) => IsImageTag(sender) ? ImageList : VideoList;

    private void AddMedia_Click(object sender, RoutedEventArgs e)
    {
        bool images = IsImageTag(sender);
        var exts = images ? MediaItem.ImageExts : MediaItem.VideoExts;
        var pattern = string.Join(";", exts.Select(x => "*" + x));
        var dlg = new OpenFileDialog
        {
            Title = images ? "Add background images" : "Add background videos",
            Multiselect = true,
            Filter = $"{(images ? "Images" : "Videos")}|{pattern}|All files|*.*",
        };
        if (dlg.ShowDialog(this) == true) AddMediaFiles(dlg.FileNames, images);
    }

    private void AddMediaFiles(IEnumerable<string> files, bool images)
    {
        var wanted = images ? MediaItem.ImageExts : MediaItem.VideoExts;
        int added = 0, wrongTab = 0;
        foreach (var f in files)
        {
            if (!File.Exists(f)) continue;
            var ext = System.IO.Path.GetExtension(f).ToLowerInvariant();
            if (!wanted.Contains(ext))
            {
                if (MediaItem.VideoExts.Contains(ext) || MediaItem.ImageExts.Contains(ext)) wrongTab++;
                continue;
            }
            if (_media.Any(v => string.Equals(v.Path, f, StringComparison.OrdinalIgnoreCase))) continue;
            var item = new MediaItem { Path = f, Name = System.IO.Path.GetFileNameWithoutExtension(f) };
            _media.Add(item);
            Thumbnails.Request(item);
            added++;
        }
        if (added > 0) MarkVideosDirty();
        UpdateMediaCount();

        string kind = images ? "image" : "video";
        string other = images ? "Videos" : "Images";
        var msg = added > 0 ? $"Added {added} {kind}(s)." : $"No new {kind}s were added.";
        if (wrongTab > 0) msg += $" {wrongTab} file(s) were the other type: add those in the {other} tab.";
        Status(msg);
    }

    private void MediaList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void MediaList_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddMediaFiles(files, ReferenceEquals(sender, ImageList));
    }

    private void UpdateMediaCount()
    {
        if (MediaCountText == null) return;
        int videos = _media.Count(m => !m.IsImage);
        int images = _media.Count - videos;
        MediaCountText.Text = ImagesSelected
            ? $"{images} image{(images == 1 ? "" : "s")}"
            : $"{videos} video{(videos == 1 ? "" : "s")}";
    }

    private void RemoveMedia_Click(object sender, RoutedEventArgs e)
    {
        if (ListFor(sender).SelectedItem is not MediaItem v) return;
        _media.Remove(v);
        MarkVideosDirty();
        UpdateMediaCount();
        Status("Removed from the library (the file itself was not deleted).");
    }

    private void UseMedia_Click(object sender, RoutedEventArgs e)
    {
        if (ListFor(sender).SelectedItem is MediaItem v) UseMediaItem(v);
    }

    private void MediaList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox list) return;
        var item = ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) as ListBoxItem;
        if (item?.DataContext is MediaItem v) UseMediaItem(v);
    }

    private readonly HashSet<string> _shownVideoHelp = new();

    private void UseMediaItem(MediaItem v, bool fromUser = true, bool temporary = false)
    {
        if (!File.Exists(v.Path))
        {
            v.Missing = true;
            VideoList.Items.Refresh();
            ImageList.Items.Refresh();
            AssetList.Items.Refresh();
            Status("That file could not be found. It may have been moved or deleted.");
            return;
        }
        v.Missing = false;

        // You chose a picture or video yourself while scripture was up: the scripture comes off the screen
        // and your choice is shown. (Putting a verse up again brings the scripture background back.)
        bool scriptureTakenOff = false;
        if (fromUser && !temporary && (_scriptureMode || _stage.IsScripture))
        {
            _scriptureMode = false;
            _bgBeforeScripture = null;
            if (_stage.TextVisible)
            {
                _stage.SetTextVisible(false);
                SyncToggles();
                scriptureTakenOff = true;
            }
        }

        try
        {
            if (v.IsImage) _stage.ShowImage(v.Path);
            else _stage.PlayVideo(v.Path);
        }
        catch (Exception ex)
        {
            Storage.Log("Could not open background " + v.Path + ": " + ex.Message);
            Status("Could not open that file: " + ex.Message);
            return;
        }
        _activePath = v.Path;
        MarkActiveTiles();
        if (temporary) return; // a default background is applied automatically: it is not remembered as "the last background"
        _settings.LastVideo = v.Path;
        MarkSettingsDirty();

        // A picture covers the whole screen: the lyrics / verse are taken off so they do not sit on top of it.
        if (fromUser && v.IsImage && _settings.ImageHidesText && _stage.TextVisible)
        {
            _stage.SetTextVisible(false);
            SyncToggles();
            Status("Picture on screen: " + v.Name + ". The text is hidden. Click a slide or press Ctrl+T to bring it back.");
            return;
        }
        Status(scriptureTakenOff
            ? "Showing " + v.Name + ". The scripture was taken off the screen. Click a verse to bring it back."
            : "Background: " + v.Name);
    }

    private void NoBackground_Click(object sender, RoutedEventArgs e)
    {
        _scriptureMode = false; // you chose "no background" yourself, so the scripture background no longer applies
        _bgBeforeScripture = null;
        _stage.ClearVideo();
        _activePath = null;
        MarkActiveTiles();
        _settings.LastVideo = null;
        MarkSettingsDirty();
        Status("Background cleared (black).");
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e) => _stage.TogglePlay();

    private void Loop_Click(object sender, RoutedEventArgs e)
    {
        _stage.Loop = LoopChk.IsChecked == true;
        _settings.Loop = _stage.Loop;
        MarkSettingsDirty();
    }

    private void Fill_Click(object sender, RoutedEventArgs e)
    {
        _stage.SetVideoFill(FillChk.IsChecked == true);
        _settings.VideoFill = _stage.VideoFill;
        MarkSettingsDirty();
    }

    private void UpdateVideoUi()
    {
        PlayBtn.IsEnabled = _stage.HasVideo;
        PlayBtn.Content = _stage.IsPlaying ? "Pause" : "Play";
    }

    private void LoadLiveControls()
    {
        LoopChk.IsChecked = _settings.Loop;
        FillChk.IsChecked = _settings.VideoFill;
        VolumeSlider.Value = _settings.Volume;
        VolumeSlider.ValueChanged += (_, _) =>
        {
            _stage.Player.Volume = VolumeSlider.Value;
            _settings.Volume = VolumeSlider.Value;
            MarkSettingsDirty();
        };
        SyncToggles();
    }

    // =====================================================================
    // Text style tab
    // =====================================================================
    private static readonly string[] PosNames = { "Top|Left", "Top|Center", "Top|Right", "Middle|Left", "Middle|Center", "Middle|Right", "Bottom|Left", "Bottom|Center", "Bottom|Right" };
    private static readonly string[] PosArrows = { "↖", "↑", "↗", "←", "●", "→", "↙", "↓", "↘" };

    private static List<string> InstalledFonts() =>
        Fonts.SystemFontFamilies.Select(f => f.Source).Distinct().OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();

    private void BuildPositionGrid()
    {
        for (int i = 0; i < 9; i++)
        {
            var b = new ToggleButton { Style = (Style)FindResource("GridToggle"), Content = PosArrows[i], Tag = PosNames[i] };
            b.Click += (s, _) =>
            {
                var parts = ((string)((ToggleButton)s).Tag).Split('|');
                _settings.Style.VAlign = parts[0];
                _settings.Style.HAlign = parts[1];
                SyncPositionButtons();
                _stage.NotifyStyleChanged();
                MarkSettingsDirty();
            };
            _posButtons.Add(b);
            PosGrid.Children.Add(b);
        }
    }

    private void SyncPositionButtons()
    {
        string cur = _settings.Style.VAlign + "|" + _settings.Style.HAlign;
        foreach (var b in _posButtons) b.IsChecked = (string)b.Tag == cur;
    }

    private void BuildStyleTab()
    {
        var s = _settings.Style;
        var fonts = InstalledFonts();
        if (!fonts.Contains(s.FontFamily)) fonts.Insert(0, s.FontFamily);
        FontBox.ItemsSource = fonts;
        FontBox.SelectedItem = s.FontFamily;

        SizeSlider.Value = s.FontSize;
        MarginSlider.Value = s.Margin;
        SpacingSlider.Value = s.LineSpacing;
        BoldChk.IsChecked = s.Bold;
        ItalicChk.IsChecked = s.Italic;
        UpperChk.IsChecked = s.Uppercase;
        AutoShrinkChk.IsChecked = s.AutoShrink;
        OutlineChk.IsChecked = s.OutlineOn;
        OutlineSlider.Value = s.OutlineWidth;
        ShadowChk.IsChecked = s.ShadowOn;
        ShadowSlider.Value = s.ShadowBlur;
        FadeChk.IsChecked = s.FadeOn;
        FadeSlider.Value = s.FadeMs;
        ImageHidesChk.IsChecked = _settings.ImageHidesText;
        ImageHidesChk.Click += (_, _) => { _settings.ImageHidesText = ImageHidesChk.IsChecked == true; MarkSettingsDirty(); };
        TextColorBtn.Value = s.Color;
        OutlineColorBtn.Value = s.OutlineColor;
        ShadowColorBtn.Value = s.ShadowColor;
        SyncPositionButtons();
        UpdateStyleLabels();

        FontBox.SelectionChanged += (_, _) => StyleControlChanged();
        foreach (var sl in new[] { SizeSlider, MarginSlider, SpacingSlider, OutlineSlider, ShadowSlider, FadeSlider })
            sl.ValueChanged += (_, _) => StyleControlChanged();
        foreach (var cb in new[] { BoldChk, ItalicChk, UpperChk, AutoShrinkChk, OutlineChk, ShadowChk, FadeChk })
            cb.Click += (_, _) => StyleControlChanged();
        foreach (var cbtn in new[] { TextColorBtn, OutlineColorBtn, ShadowColorBtn })
            cbtn.ColorChanged += _ => StyleControlChanged();
    }

    private void UpdateStyleLabels()
    {
        SizeLabel.Text = ((int)SizeSlider.Value).ToString();
        MarginLabel.Text = ((int)MarginSlider.Value).ToString();
        SpacingLabel.Text = SpacingSlider.Value.ToString("0.00");
        FadeLabel.Text = ((int)FadeSlider.Value) + " ms";
    }

    private void StyleControlChanged()
    {
        if (_loading) return;
        var s = _settings.Style;
        if (FontBox.SelectedItem is string f) s.FontFamily = f;
        s.FontSize = SizeSlider.Value;
        s.Margin = MarginSlider.Value;
        s.LineSpacing = SpacingSlider.Value;
        s.Bold = BoldChk.IsChecked == true;
        s.Italic = ItalicChk.IsChecked == true;
        s.Uppercase = UpperChk.IsChecked == true;
        s.AutoShrink = AutoShrinkChk.IsChecked == true;
        s.OutlineOn = OutlineChk.IsChecked == true;
        s.OutlineWidth = OutlineSlider.Value;
        s.ShadowOn = ShadowChk.IsChecked == true;
        s.ShadowBlur = ShadowSlider.Value;
        s.FadeOn = FadeChk.IsChecked == true;
        s.FadeMs = FadeSlider.Value;
        s.Color = TextColorBtn.Value;
        s.OutlineColor = OutlineColorBtn.Value;
        s.ShadowColor = ShadowColorBtn.Value;
        UpdateStyleLabels();
        _stage.NotifyStyleChanged();
        MarkSettingsDirty();
    }

    // =====================================================================
    // Glitch: quick boxes next to the preview
    // =====================================================================
    private void BuildQuickGlitchBoxes()
    {
        ModeBox.ItemsSource = GlitchPresets.Modes;
        ModeBox.DisplayMemberPath = "Label";
        ModeBox.SelectedValuePath = "Key";
        ModeBox.SelectedValue = _settings.Glitch.Mode;
        if (ModeBox.SelectedIndex < 0) ModeBox.SelectedIndex = 0;

        EffectBox.ItemsSource = new[] { "Effect preset…" }.Concat(GlitchPresets.Effects.Select(x => x.Name)).ToList();
        EffectBox.SelectedIndex = 0;
        PaletteBox.ItemsSource = new[] { "Palette…" }.Concat(GlitchPresets.Palettes.Select(x => x.Name)).ToList();
        PaletteBox.SelectedIndex = 0;
    }

    private void ModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ModeBox.SelectedValue is not string key) return;
        _settings.Glitch.Mode = key;
        _stage.NotifyGlitchSettingsChanged(false);
        _stage.Glitch.Restart();
        MarkSettingsDirty();
    }

    private void EffectBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || EffectBox.SelectedIndex <= 0) return;
        GlitchPresets.Apply(_settings.Glitch, GlitchPresets.Effects[EffectBox.SelectedIndex - 1]);
        RefreshGlitchControls();
        _stage.NotifyGlitchSettingsChanged(false);
        _stage.Glitch.Restart();
        MarkSettingsDirty();
        Status("Effect: " + GlitchPresets.Effects[EffectBox.SelectedIndex - 1].Name);
        _loading = true; EffectBox.SelectedIndex = 0; _loading = false;
    }

    private void PaletteBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PaletteBox.SelectedIndex <= 0) return;
        GlitchPresets.Apply(_settings.Glitch, GlitchPresets.Palettes[PaletteBox.SelectedIndex - 1]);
        RefreshGlitchControls();
        _stage.NotifyGlitchSettingsChanged(false);
        MarkSettingsDirty();
        Status("Palette: " + GlitchPresets.Palettes[PaletteBox.SelectedIndex - 1].Name);
        _loading = true; PaletteBox.SelectedIndex = 0; _loading = false;
    }

    // =====================================================================
    // Glitch tuning tab (built in code: many near-identical slider rows)
    // =====================================================================
    private void RefreshGlitchControls()
    {
        bool was = _loading;
        _loading = true;
        foreach (var r in _glitchRefresh) r();
        _loading = was;
    }

    private void GlitchChanged(bool layout = false)
    {
        if (_loading) return;
        _stage.NotifyGlitchSettingsChanged(layout);
        MarkSettingsDirty();
    }

    private void BuildGlitchTab()
    {
        var g = _settings.Glitch;
        var host = GlitchPanel;

        host.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("Hint"),
            Margin = new Thickness(0, 0, 0, 10),
            Text = "Turn the glitch on or off with Ctrl+G. Pick the animation, effect and palette in the boxes next to the preview. " +
                   "Everything here fine-tunes how it looks, and is remembered.",
        });

        // --- colours ---
        host.Children.Add(Heading("COLOURS"));
        var colours = new WrapPanel();
        AddColour(colours, "Background", () => g.Bg, v => g.Bg = v);
        AddColour(colours, "Text", () => g.Primary, v => g.Primary = v);
        AddColour(colours, "Glitch A", () => g.Secondary, v => g.Secondary = v);
        AddColour(colours, "Glitch B / glow", () => g.Accent, v => g.Accent = v);
        host.Children.Add(colours);

        var fromVideo = new Button { Content = "Take colours from the current background", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2, 6, 0, 12) };
        fromVideo.Click += (_, _) => ColorsFromVideoFrame();
        host.Children.Add(fromVideo);

        // --- sliders ---
        host.Children.Add(Heading("EFFECT STRENGTH  (tick to switch an effect on or off)"));
        AddVfxRow(host, "Glitch frequency", g.Freq);
        AddVfxRow(host, "RGB colour split", g.Aberration);
        AddVfxRow(host, "Slice shift", g.Slice);
        AddVfxRow(host, "Scanlines", g.Scanlines);
        AddVfxRow(host, "Grain", g.Noise);
        AddVfxRow(host, "Vignette and glow", g.Vignette);

        // --- toggles ---
        host.Children.Add(Heading("OPTIONS", 14));
        AddCheck(host, "VHS tracking band", () => g.VhsTracking, v => g.VhsTracking = v, false);
        AddCheck(host, "Shake the background video during glitches", () => g.ShakeVideo, v => g.ShakeVideo = v, false);
        AddCheck(host, "Loop in / out cycle (the text disappears and comes back every few seconds)", () => g.AutoCycle, v => g.AutoCycle = v, false);
        AddCheck(host, "ALL CAPS", () => g.Uppercase, v => g.Uppercase = v, true);

        // --- font ---
        host.Children.Add(Heading("GLITCH FONT", 14));
        var fonts = InstalledFonts();
        fonts.Insert(0, "(same as lyrics)");
        if (!string.IsNullOrWhiteSpace(g.FontFamily) && !fonts.Contains(g.FontFamily)) fonts.Add(g.FontFamily);
        var fontBox = new ComboBox { ItemsSource = fonts, Width = 280, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2) };
        Action loadFont = () => fontBox.SelectedItem = string.IsNullOrWhiteSpace(g.FontFamily) ? "(same as lyrics)" : g.FontFamily;
        loadFont();
        fontBox.SelectionChanged += (_, _) =>
        {
            if (_loading || fontBox.SelectedItem is not string f) return;
            g.FontFamily = f == "(same as lyrics)" ? "" : f;
            GlitchChanged(true);
        };
        _glitchRefresh.Add(loadFont);
        host.Children.Add(fontBox);

        var size = new Grid { Margin = new Thickness(2, 6, 0, 0) };
        size.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        size.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        size.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
        size.Children.Add(new TextBlock { Text = "Glitch text size", VerticalAlignment = VerticalAlignment.Center });
        var sizeSlider = new Slider { Minimum = 0.5, Maximum = 2, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        var sizeLabel = new TextBlock { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(sizeSlider, 1);
        Grid.SetColumn(sizeLabel, 2);
        size.Children.Add(sizeSlider);
        size.Children.Add(sizeLabel);
        Action loadSize = () => { sizeSlider.Value = g.SizeScale; sizeLabel.Text = g.SizeScale.ToString("0.00") + "×"; };
        loadSize();
        sizeSlider.ValueChanged += (_, _) =>
        {
            sizeLabel.Text = sizeSlider.Value.ToString("0.00") + "×";
            if (_loading) return;
            g.SizeScale = sizeSlider.Value;
            GlitchChanged(true);
        };
        _glitchRefresh.Add(loadSize);
        host.Children.Add(size);
    }

    private TextBlock Heading(string text, double top = 0) =>
        new() { Text = text, Style = (Style)FindResource("SectionTitle"), Margin = new Thickness(0, top, 0, 4) };

    private void AddColour(Panel host, string label, Func<string> get, Action<string> set)
    {
        var btn = new ColorButton { Value = get() };
        btn.ColorChanged += c => { set(c); GlitchChanged(false); };
        _glitchRefresh.Add(() => btn.Value = get());
        host.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 0) });
        host.Children.Add(btn);
        host.Children.Add(new Border { Width = 14 });
    }

    private void AddCheck(Panel host, string label, Func<bool> get, Action<bool> set, bool layout)
    {
        var cb = new CheckBox { Content = label, IsChecked = get(), Margin = new Thickness(2, 3, 2, 3) };
        cb.Click += (_, _) => { set(cb.IsChecked == true); GlitchChanged(layout); };
        _glitchRefresh.Add(() => cb.IsChecked = get());
        host.Children.Add(cb);
    }

    private void AddVfxRow(Panel host, string label, VfxParam p)
    {
        var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });

        var cb = new CheckBox { Content = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 3, 2, 3) };
        var sl = new Slider { Minimum = 0, Maximum = 100, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        var val = new TextBlock { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(sl, 1);
        Grid.SetColumn(val, 2);
        row.Children.Add(cb);
        row.Children.Add(sl);
        row.Children.Add(val);

        Action load = () => { cb.IsChecked = p.Enabled; sl.Value = p.Value; val.Text = ((int)p.Value).ToString(); };
        load();
        _glitchRefresh.Add(load);

        cb.Click += (_, _) => { p.Enabled = cb.IsChecked == true; GlitchChanged(); };
        sl.ValueChanged += (_, _) =>
        {
            val.Text = ((int)sl.Value).ToString();
            if (_loading) return;
            p.Value = sl.Value;
            GlitchChanged();
        };
        host.Children.Add(row);
    }

    private void ColorsFromVideoFrame()
    {
        if (!_stage.HasBackground || (_stage.HasVideo && _stage.Player.NaturalVideoWidth <= 0))
        {
            Status("Choose a background video or image first, then try again.");
            return;
        }
        try
        {
            const int n = 96;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                if (_stage.HasImage) dc.DrawImage(_stage.Image, new Rect(0, 0, n, n));
                else dc.DrawVideo(_stage.Player, new Rect(0, 0, n, n));
            }
            var rtb = new RenderTargetBitmap(n, n, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var px = new byte[n * n * 4];
            rtb.CopyPixels(px, n * 4, 0);

            var pal = PaletteMath.FromPixels(px, n, n, n * 4);
            if (pal == null)
            {
                Status("Couldn't read colours from this frame (it may be black). Try again a moment later, or pick a palette.");
                return;
            }
            var g = _settings.Glitch;
            g.Bg = pal[0]; g.Primary = pal[1]; g.Secondary = pal[2]; g.Accent = pal[3];
            RefreshGlitchControls();
            _stage.NotifyGlitchSettingsChanged(false);
            MarkSettingsDirty();
            Status("Glitch colours taken from the video.");
        }
        catch (Exception ex)
        {
            Storage.Log("Palette from video failed: " + ex.Message);
            Status("Couldn't read colours from the video. Pick a palette instead.");
        }
    }
}

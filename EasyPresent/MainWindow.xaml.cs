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

    private bool _songsDirty, _videosDirty, _settingsDirty;
    private bool _loading = true;
    private string[] _searchTerms = Array.Empty<string>();
    private List<MonitorInfo> _monitors = new();
    private OutputWindow _output;
    private string _outputDevice;
    private bool _outputOverWindow; // it covers this window (only on a second laptop that receives)
    private Song _liveSong;
    private int _liveIndex = -1;

    public MainWindow()
    {
        InitializeComponent();

        _settings = Storage.Load<AppSettings>("settings.json");
        TidyTransitions();

        _stage = new StageState(_settings.Style, _settings.Glitch, _settings.Scripture, _settings.Alert)
        {
            Loop = _settings.Loop,
            VideoFill = _settings.VideoFill,
            BlackMs = (int)Math.Clamp(_settings.BlackMs, 100, 5000),
        };
        _stage.Player.IsMuted = _settings.Muted;
        _stage.Player.Volume = Math.Clamp(_settings.Volume, 0, 1);
        _stage.VideoChanged += UpdateVideoUi;
        _stage.MediaError += msg =>
        {
            // The full explanation comes once for each video; after that a short message is enough.
            if (!_shownVideoHelp.Add(msg)) Status("That video could not be played.");
            else
                MessageBox.Show(this, msg, "This video will not play", MessageBoxButton.OK, MessageBoxImage.Information);
        };

        _stage.ConvertRequested += (path, full) => _ = ConvertAndPlayAsync(path, full);
        _stage.LogoConvertRequested += path => _ = ConvertLogoAsync(path);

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
        RightCol.Width = new GridLength(Math.Clamp(_settings.RightColumn, 380, 900));

        // ----- controls -----
        BuildQuickGlitchBoxes();
        LoadLiveControls();
        InitPresentations();
        InitAssets();
        InitBible();
        InitAlert();
        InitLink();
        BuildStyleTab();
        BuildMediaMenus();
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

        LinkAtStart();
        _ = LookForUpdateQuietlyAsync();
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
                    "[Bridge]\nPress Ctrl+P to show it on the projector",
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
        _saveTimer.Interval = TimeSpan.FromMilliseconds(800);
        _saveTimer.Start();
    }

    private void SaveAll()
    {
        try
        {
            bool offer = _videosDirty || _settingsDirty;
            if (_songsDirty) { Storage.Save("songs.json", new SongBook { Songs = _songs.ToList() }); _songsDirty = false; }
            if (_videosDirty) { Storage.Save("videos.json", new VideoLibrary { Videos = _media.ToList() }); _videosDirty = false; }
            if (_presDirty) { Storage.Save("presentations.json", new PresentationLibrary { Items = _presentations.ToList() }); _presDirty = false; }
            if (_assetsDirty) { Storage.Save("assets.json", new AssetLibrary { Folders = _assetFolders.ToList() }); _assetsDirty = false; }
            if (_settingsDirty) { Storage.Save("settings.json", _settings); _settingsDirty = false; }
            if (offer) OfferLinkLibrary(); // new media or backgrounds: the second laptop gets them ahead of time
        }
        catch (Exception ex)
        {
            Storage.Log("Save failed: " + ex);
            Status("Could not save: " + ex.Message + " EasyPresent will try again.");
            _saveTimer.Interval = TimeSpan.FromSeconds(10); // what was not saved is still marked, so this tries it again
            _saveTimer.Start();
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
        EndLink();
        _output?.Close();
        _stage.Glitch.SetRunning(false);
        _stage.Player.Close();
        VideoConverter.StopAll();
    }

    private DispatcherTimer _toastTimer;

    /// <summary>Shows a short message for a few seconds. "keep" leaves it up until the next message or HideStatus.</summary>
    private void Status(string text, bool keep = false)
    {
        if (_loading) return; // the window is still being built: nobody has asked for anything yet
        StatusText.Text = text;
        Toast.Visibility = Visibility.Visible;
        if (_toastTimer == null)
        {
            _toastTimer = new DispatcherTimer();
            _toastTimer.Tick += (_, _) => HideStatus();
        }
        _toastTimer.Stop();
        if (keep) return;
        _toastTimer.Interval = TimeSpan.FromMilliseconds(2200 + 45 * text.Length); // longer messages stay longer
        _toastTimer.Start();
    }

    private void HideStatus()
    {
        _toastTimer?.Stop();
        Toast.Visibility = Visibility.Collapsed;
    }

    /// <summary>"1 song", "2 songs".</summary>
    private static string Count(int n, string one) => $"{n} {one}{(n == 1 ? "" : "s")}";

    // The preview gives way on small laptop screens, so the slides always have room.
    private void Window_SizeChanged(object sender, SizeChangedEventArgs e) =>
        PreviewBox.MaxHeight = Math.Clamp(ActualHeight * 0.34, 150, 460);

    /// <summary>Opens the choices of a drop-down button.</summary>
    private void Menu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } b) return;
        menu.PlacementTarget = b;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // =====================================================================
    // Songbook
    // =====================================================================
    private void UpdateSongCount()
    {
        bool searching = _searchTerms.Length > 0;
        SongSearchBox.Tag = "Search " + Count(_songs.Count, "song");
        SongCountText.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        if (searching) SongCountText.Text = $"{_songView.Cast<object>().Count()} of {_songs.Count}";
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
        bool back = _liveIndex >= 0 && index < _liveIndex; // transitions that move go the other way
        _liveSong = _slideSource == SlideSource.Song ? SongList.SelectedItem as Song : null;
        _liveIndex = index;

        SlideList.SelectedIndex = index;
        SteadyScroll.Show(SlideList, index);

        bool changed = slide.Text != _stage.DisplayedText;
        if (changed && OneShotChk.IsChecked == true && _stage.GlitchEnabled)
            SetGlitch(false); // glitch was only meant for the previous slide

        UpdateScriptureBackground(_slideSource == SlideSource.Bible);
        var (stageText, stageRef) = StageTextFor(slide);
        _stage.SetText(stageText, stageRef, _slideSource == SlideSource.Bible, back);
        if (!_stage.TextVisible) _stage.SetTextVisible(true);
        SyncToggles();
    }

    private void NextSlide() => GoToSlide(Math.Max(0, SlideList.SelectedIndex + 1));
    private void PrevSlide() => GoToSlide(Math.Max(0, SlideList.SelectedIndex - 1));

    // Back and Next above the slides: they turn PDF / PowerPoint pages too, when that is what you are showing.
    private void Back_Click(object sender, RoutedEventArgs e) => LiveStep(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => LiveStep(+1);

    private void LiveStep(int delta)
    {
        if (_stage.HasSlide || (PresTab.IsSelected && _browseSource != null)) PresStep(delta);
        else if (delta > 0) NextSlide();
        else PrevSlide();
    }

    // =====================================================================
    // Keyboard shortcuts
    // =====================================================================
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_remote != null)
        {
            FollowKey(e); // the main laptop is in charge
            return;
        }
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
                case Key.K: ToggleBlack(); e.Handled = true; break;
                case Key.E: ToggleAlert(); e.Handled = true; break;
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
        bool inLists = focus != null && (SongList.IsAncestorOf(focus) || VideoList.IsAncestorOf(focus) || ImageList.IsAncestorOf(focus) || PresList.IsAncestorOf(focus) || MediaCategoryList.IsAncestorOf(focus) || AssetList.IsAncestorOf(focus) || AssetFolderList.IsAncestorOf(focus) || BibleBookList.IsAncestorOf(focus) || BibleChapterList.IsAncestorOf(focus) || BibleVerseList.IsAncestorOf(focus) || BibleVersionList.IsAncestorOf(focus) || BibleHistoryList.IsAncestorOf(focus) || BibleSearchList.IsAncestorOf(focus) || StyleNav.IsAncestorOf(focus));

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
        // Scripture that was taken off for a picture comes back with its own background, not with that picture.
        if (!_stage.TextVisible && _stage.IsScripture) UpdateScriptureBackground(true);
        _stage.SetTextVisible(!_stage.TextVisible);
        SyncToggles();
    }

    private void ToggleGlitch(bool fromButton = false)
    {
        SetGlitch(!_stage.GlitchEnabled);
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
        if (_remote != null) _remote.Player.IsMuted = _stage.Player.IsMuted;
        _settings.Muted = _stage.Player.IsMuted;
        MarkSettingsDirty();
        SyncToggles();
    }

    private void Black_Click(object sender, RoutedEventArgs e) => SetBlack(BlackBtn.IsChecked == true);

    private void ToggleBlack() => SetBlack(!_stage.Blackout);

    private void SetBlack(bool on)
    {
        _stage.SetBlackout(on);
        SyncToggles();
    }

    private void SyncToggles()
    {
        PresentBtn.IsChecked = _output != null;
        PresentBtn.Content = _output != null ? "Presenting" : "Present";
        PreviewFrame.SetResourceReference(Border.BorderBrushProperty, _output != null ? "Live" : "ControlBorder");
        var shown = _remote ?? _stage;
        TextBtn.IsChecked = shown.TextVisible;
        GlitchBtn.IsChecked = shown.GlitchEnabled;
        MuteBtn.IsChecked = _stage.Player.IsMuted;
        LogoBtn.IsChecked = shown.LogoActive;
        BlackBtn.IsChecked = shown.Blackout;
        AlertBtn.IsChecked = shown.Alert.On;
        LinkBtn.IsChecked = _sending || _receiver != null;
        Monitors.KeepAwake(_output != null || _sending || _receiver != null);
    }

    private void GlitchMore_Click(object sender, RoutedEventArgs e) =>
        GlitchMorePanel.Visibility = GlitchMoreBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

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

        // Never cover the control panel. A second laptop that only receives has no need for it: there the picture fills its screen.
        bool following = _remote != null;
        bool windowed = m.IsPrimary && !following;
        if (!following) _stage.SetStageSize(windowed ? 1920 : m.Width, windowed ? 1080 : m.Height);

        _outputDevice = m.Device;
        _outputOverWindow = following && m.IsPrimary;
        var win = new OutputWindow(_remote ?? _stage, m, windowed);
        _output = win;
        win.Closed += (_, _) =>
        {
            if (_output == win) _output = null;
            SyncToggles();
        };
        win.Show();
        Activate(); // keep keyboard focus here, not on the projector

        SyncToggles();
        if (windowed) Status("Only one screen was found, so the output opened in a window. Connect a projector, then press Present twice.");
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
            else Status("The projector was disconnected.");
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
        AddMediaBtn.Content = images ? "Add images" : "Add videos";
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
            _ = VideoConverter.PrepareAsync(f); // kinds of video Windows cannot play get their MP4 copy made now, quietly
            added++;
        }
        if (added > 0) MarkVideosDirty();
        UpdateMediaCount();

        string kind = images ? "image" : "video";
        string other = images ? "Videos" : "Images";
        if (wrongTab > 0) Status($"{Count(wrongTab, "file")} skipped. Add {(wrongTab == 1 ? "it" : "them")} under {other}.");
        else if (added == 0) Status($"No new {kind}s were added.");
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
        MediaCountText.Text = ImagesSelected ? Count(images, "image") : Count(videos, "video");
        bool empty = (ImagesSelected ? images : videos) == 0;
        MediaEmptyText.Text = ImagesSelected ? "Drop images here, or press Add images." : "Drop videos here, or press Add videos.";
        MediaEmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RemoveMedia_Click(object sender, RoutedEventArgs e)
    {
        if (ListFor(sender).SelectedItem is MediaItem v) RemoveFromList(v);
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

    private static bool SameFile(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Windows could not play this video itself: make an MP4 copy once (kept for next time) and play that.
    /// </summary>
    private async Task ConvertAndPlayAsync(string source, bool full)
    {
        string name = System.IO.Path.GetFileNameWithoutExtension(source);
        try
        {
            Status($"Preparing {name}...", keep: true);
            await VideoConverter.ConvertAsync(source, full, percent => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (SameFile(_activePath, source)) Status($"Preparing {name}... {percent}%", keep: true);
            })));

            // Only play it if that is still the background you chose while the copy was being made.
            if (StatusText.Text.StartsWith("Preparing " + name, StringComparison.Ordinal)) HideStatus();
            if (!SameFile(_activePath, source)) return;
            _stage.PlayVideo(source); // plays the finished copy
        }
        catch (Exception ex)
        {
            Storage.Log("Could not convert " + source + ": " + ex.Message);
            if (StatusText.Text.StartsWith("Preparing " + name, StringComparison.Ordinal)) HideStatus();
            if (!SameFile(_activePath, source)) return;
            _stage.RaiseMediaError(StageState.DescribeFailure(source, ex.Message));
        }
    }

    private async Task ConvertLogoAsync(string source)
    {
        try
        {
            Status("Preparing the logo video...", keep: true);
            await VideoConverter.ConvertAsync(source, false, null);
            HideStatus();
            _stage.LogoCopyReady(source);
        }
        catch (Exception ex)
        {
            Storage.Log("Could not convert logo " + source + ": " + ex.Message);
            HideStatus();
            _stage.RaiseMediaError(StageState.DescribeFailure(source, ex.Message));
        }
    }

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
            if (_scriptureMode) _bgOfScripture = _activePath ?? ""; // what was behind the verse (empty = black), for when it comes back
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
            Status("The words are hidden while the picture shows. Click a slide to bring them back.");
            return;
        }
        if (scriptureTakenOff) Status("The scripture was taken off the screen. Click a verse to bring it back.");
    }

    private void NoBackground_Click(object sender, RoutedEventArgs e)
    {
        _scriptureMode = false; // you chose "no background" yourself, so the scripture background no longer applies
        _bgBeforeScripture = null;
        _bgOfScripture = null;
        _stage.ClearVideo();
        _activePath = null;
        MarkActiveTiles();
        _settings.LastVideo = null;
        MarkSettingsDirty();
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
        PlayBtn.IsEnabled = _stage.HasVideo && _remote == null;
        PlayBtn.Content = _stage.IsPlaying ? "\uE769" : "\uE768"; // pause / play
    }

    private void LoadLiveControls()
    {
        LoopChk.IsChecked = _settings.Loop;
        FillChk.IsChecked = _settings.VideoFill;
        VolumeSlider.Value = _settings.Volume;
        VolumeSlider.ValueChanged += (_, _) =>
        {
            _stage.SetVolume(VolumeSlider.Value);
            _remote?.SetVolume(VolumeSlider.Value);
            _settings.Volume = VolumeSlider.Value;
            MarkSettingsDirty();
        };
        SyncToggles();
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

        EffectBox.ItemsSource = new[] { "Effect" }.Concat(GlitchPresets.Effects.Select(x => x.Name)).ToList();
        EffectBox.SelectedIndex = 0;
        PaletteBox.ItemsSource = new[] { "Palette" }.Concat(GlitchPresets.Palettes.Select(x => x.Name)).ToList();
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
        _loading = true; EffectBox.SelectedIndex = 0; _loading = false;
    }

    private void PaletteBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PaletteBox.SelectedIndex <= 0) return;
        GlitchPresets.Apply(_settings.Glitch, GlitchPresets.Palettes[PaletteBox.SelectedIndex - 1]);
        RefreshGlitchControls();
        _stage.NotifyGlitchSettingsChanged(false);
        MarkSettingsDirty();
        _loading = true; PaletteBox.SelectedIndex = 0; _loading = false;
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
        }
        catch (Exception ex)
        {
            Storage.Log("Palette from video failed: " + ex.Message);
            Status("Couldn't read colours from the video. Pick a palette instead.");
        }
    }
}

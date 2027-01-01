using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EasyPresent.Core;
using EasyPresent.Rendering;

namespace EasyPresent;

// Two laptops, one person: everything the main laptop shows also appears on a second laptop, at the same moment.
// The Link button and its box are here, the sending side, the receiving side, and the page in the Settings tab.
// How the laptops talk to each other is in Core/LinkShared.cs, LinkSender.cs and LinkReceiver.cs.
public partial class MainWindow
{
    // sending
    private LinkSender _sender;
    private bool _sending;
    private bool _sceneQueued;
    private DispatcherTimer _beatTimer;
    private readonly HashSet<string> _looking = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _unreadable = new(StringComparer.OrdinalIgnoreCase);

    // receiving
    private LinkFinder _finder;
    private LinkReceiver _receiver;
    private LinkStore _store;
    private StageState _remote;     // what the main laptop shows. This laptop's own stage waits meanwhile, untouched.
    private StageView _remoteView;
    private LinkScene _scene;       // the last one that was put on the screen
    private LinkScene _nextScene;   // the newest one that arrived
    private readonly object _sceneGate = new();
    private bool _ownWasPlaying;
    private bool _followShown;
    private bool _placesBusy;
    private string _linkProblem;

    // the background video on the second laptop, kept in step with the main one
    private string _bgShown;
    private string _logoShown;
    private int _alertShown = -1;
    private string _alertShownText;
    private DispatcherTimer _bgLate;
    private bool _whereKnown;
    private double _where, _whereClock;
    private bool _wherePlaying;
    private int _jumps;
    private double _jumpedAt, _jumpLead;
    private bool _jumpUnchecked;

    private bool Receiving => _receiver != null;

    private void InitLink()
    {
        var l = _settings.Link;
        if (string.IsNullOrEmpty(l.Id) || LinkRules.Digits(l.Code).Length != 6)
        {
            if (string.IsNullOrEmpty(l.Id)) l.Id = Guid.NewGuid().ToString("N");
            if (LinkRules.Digits(l.Code).Length != 6) l.Code = LinkRules.NewCode();
            _settingsDirty = true;
            RestartSaveTimer();
        }

        _stage.Sent += QueueScene;
        _stage.Player.MediaOpened += (_, _) => SendBeat();
        _beatTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _beatTimer.Tick += (_, _) => SendBeat();

        _bgLate = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _bgLate.Tick += (_, _) =>
        {
            // The new background is large and still on its way: black behind the words, rather than the wrong picture.
            _bgLate.Stop();
            if (_remote == null || _scene?.Background == null || _scene.Background.Id == _bgShown) return;
            _bgShown = null;
            _remote.ClearVideo();
        };

        LinkCodeBox.Text = l.MainCode ?? "";
        UpdateLinkUi();
    }

    /// <summary>When the app opens, for laptops that always have the same job.</summary>
    private void LinkAtStart()
    {
        var l = _settings.Link;
        if (!l.AtStart) return;
        if (l.Role == "Send") StartSending();
        else if (l.Role == "Receive" && LinkRules.Digits(l.MainCode).Length == 6) StartReceiving();
    }

    // =====================================================================
    // The Link button and its box
    // =====================================================================

    /// <summary>One press turns it on or off. The box opens by itself while there is still something to choose or type.</summary>
    private void Link_Click(object sender, RoutedEventArgs e)
    {
        var l = _settings.Link;
        _linkProblem = null;
        if (_sending) StopSending();
        else if (Receiving) StopReceiving();
        else if (l.Role == "Send")
        {
            StartSending();
            if (_sender == null || _sender.Names.Count == 0) LinkPanel.Visibility = Visibility.Visible;
        }
        else if (l.Role == "Receive" && LinkRules.Digits(l.MainCode).Length == 6) StartReceiving();
        else OpenLinkPanel();
        SyncToggles();
        UpdateLinkUi();
    }

    private void OpenLinkPanel()
    {
        LinkPanel.Visibility = Visibility.Visible;
        if (_settings.Link.Role != "Receive") return;
        StartLooking();
        LinkCodeBox.Focus();
    }

    private void LinkClose_Click(object sender, RoutedEventArgs e)
    {
        LinkPanel.Visibility = Visibility.Collapsed;
        if (!Receiving) StopLooking();
    }

    private void LinkRole_Click(object sender, RoutedEventArgs e)
    {
        string role = LinkReceiveRadio.IsChecked == true ? "Receive" : "Send";
        if (role == _settings.Link.Role) return;
        _settings.Link.Role = role;
        _linkProblem = null;
        MarkSettingsDirty();
        if (role == "Send")
        {
            StopReceiving();
            StopLooking();
            StartSending();
        }
        else
        {
            EndSending();
            OpenLinkPanel();
        }
        SyncToggles();
        UpdateLinkUi();
    }

    private void LinkGo_Click(object sender, RoutedEventArgs e)
    {
        _linkProblem = null;
        if (_sending) StopSending();
        else if (Receiving) StopReceiving();
        else if (_settings.Link.Role == "Receive") ReceiveFromBox();
        else StartSending();
        SyncToggles();
        UpdateLinkUi();
    }

    private void LinkCodeBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        LinkGo_Click(sender, e);
    }

    private void LinkFrom_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_placesBusy || _loading || LinkFromBox.SelectedItem is not LinkPlace place) return;
        _settings.Link.MainId = place.Id;
        _settings.Link.MainName = place.Name;
        MarkSettingsDirty();
    }

    private void ReceiveFromBox()
    {
        var l = _settings.Link;
        string code = LinkRules.Digits(LinkCodeBox.Text);
        if (code.Length != 6)
        {
            _linkProblem = "Type the 6-digit code that the main laptop shows.";
            LinkCodeBox.Focus();
            return;
        }
        if (LinkFromBox.SelectedItem is LinkPlace place)
        {
            l.MainId = place.Id;
            l.MainName = place.Name;
        }
        l.MainCode = code;
        MarkSettingsDirty();
        StartReceiving();
    }

    /// <summary>The main laptops that were found, and the address that was typed by hand if there is one.</summary>
    private void ShowPlaces()
    {
        if (_finder == null) return;
        var l = _settings.Link;
        var places = _finder.Found;
        var typed = LinkPlace.FromAddress(l.Address);
        if (typed != null) places.Add(typed);
        _placesBusy = true;
        LinkFromBox.ItemsSource = places;
        LinkFromBox.SelectedItem = places.FirstOrDefault(p => p.Id.Length > 0 && p.Id == l.MainId) ?? places.FirstOrDefault();
        LinkFromBox.IsEnabled = places.Count > 0;
        _placesBusy = false;
        UpdateLinkUi();
    }

    private void StartLooking()
    {
        if (_finder == null)
        {
            _finder = new LinkFinder();
            _finder.Changed += () => Dispatcher.BeginInvoke(new Action(ShowPlaces));
            _finder.Start();
        }
        ShowPlaces();
    }

    private void StopLooking()
    {
        _finder?.Dispose();
        _finder = null;
    }

    private void UpdateLinkUi()
    {
        var l = _settings.Link;
        bool send = l.Role == "Send", receive = l.Role == "Receive";
        LinkSendRadio.IsChecked = send;
        LinkReceiveRadio.IsChecked = receive;
        LinkSendBox.Visibility = send ? Visibility.Visible : Visibility.Collapsed;
        LinkReceiveBox.Visibility = receive ? Visibility.Visible : Visibility.Collapsed;
        LinkReceiveBox.IsEnabled = !Receiving;
        LinkGoBtn.Visibility = send || receive ? Visibility.Visible : Visibility.Collapsed;
        LinkGoBtn.Content = _sending || Receiving ? "Stop" : send ? "Send" : "Receive";
        string code = LinkRules.Digits(l.Code);
        LinkCodeText.Text = code.Length == 6 ? code.Substring(0, 3) + " " + code.Substring(3) : code;
        LinkSays.Text = _linkProblem ?? (send ? SendingWords() : receive ? ReceivingWords() : "Shows the same thing on a second laptop. Press Link there too.");

        bool cover = _remote != null;
        FollowCover.Visibility = cover ? Visibility.Visible : Visibility.Collapsed;
        if (cover)
        {
            FollowTitle.Text = ReceivingWords();
            FollowHint.Text = _monitors.Count < 2 ? "The picture fills this screen. Press Esc to come back here." : "";
        }
    }

    private string SendingWords()
    {
        string names = _sender == null ? "" : string.Join(", ", _sender.Names);
        if (_sending) return names.Length > 0 ? "Also showing on " + names + "." : "On the other laptop press Link, choose Receives and type this code.";
        if (names.Length == 0) return "Both laptops have to be on the same Wi-Fi, hotspot or network cable. No internet is needed.";
        return "Off. " + names + (_settings.Link.BlackWhenOff ? " is black." : " keeps the last slide.");
    }

    private string ReceivingWords()
    {
        string main = string.IsNullOrWhiteSpace(_settings.Link.MainName) ? "the main laptop" : _settings.Link.MainName;
        if (_receiver == null)
            return _finder != null && _finder.Found.Count == 0 && string.IsNullOrWhiteSpace(_settings.Link.Address)
                ? "Looking for the main laptop. Both have to be on the same Wi-Fi, hotspot or network cable."
                : "Type the code that the main laptop shows.";
        return _receiver.State switch
        {
            LinkState.Connected => "Showing what " + main + " sends",
            LinkState.Lost => "Connection lost. Trying again",
            _ => "Looking for " + main,
        };
    }

    // =====================================================================
    // The main laptop: sending
    // =====================================================================
    private void StartSending()
    {
        StopReceiving();
        if (_sender == null)
        {
            var l = _settings.Link;
            var fresh = new LinkSender(l.Id, Environment.MachineName, LinkRules.Digits(l.Code));
            fresh.Changed += () => Dispatcher.BeginInvoke(new Action(UpdateLinkUi));
            try
            {
                fresh.Start();
            }
            catch (Exception ex)
            {
                Storage.Log("Link: could not start: " + ex);
                fresh.Dispose();
                _linkProblem = "The link could not start: " + ex.Message;
                return;
            }
            _sender = fresh;
        }
        _sending = true;
        _beatTimer.Start();
        PublishScene();
        OfferLinkLibrary();
        SyncToggles();
        UpdateLinkUi();
    }

    /// <summary>Off for now. The second laptop stays connected, so that turning it on again works at once.</summary>
    private void StopSending()
    {
        if (!_sending) return;
        if (_settings.Link.BlackWhenOff)
        {
            var last = MakeScene();
            last.Black = true;
            _sender.Publish(last);
        }
        _sending = false;
        _beatTimer.Stop();
        SyncToggles();
        UpdateLinkUi();
    }

    private void EndSending()
    {
        _sending = false;
        _beatTimer.Stop();
        _sender?.Dispose();
        _sender = null;
    }

    /// <summary>Several things often change together (background, words, visibility). They go out as one, right after this click or key press.</summary>
    private void QueueScene()
    {
        if (!_sending || _sceneQueued) return;
        _sceneQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(PublishScene));
    }

    private void PublishScene()
    {
        _sceneQueued = false;
        if (!_sending || _sender == null) return;
        try
        {
            _sender.Publish(MakeScene());
        }
        catch (Exception ex)
        {
            Storage.Log("Link: " + ex); // the link must never get in the way of the service
        }
    }

    private LinkScene MakeScene()
    {
        var s = _stage;
        var background = ForLink(s.HasVideo ? s.VideoPath : s.HasImage ? s.ImagePath : null, out bool backgroundWaits);
        var logo = ForLink(s.LogoPath == null ? null : s.LogoIsVideo ? VideoConverter.Cached(s.LogoPath) ?? s.LogoPath : s.LogoPath, out bool logoWaits);
        return new LinkScene
        {
            Session = _sender.Session,
            Width = s.StageWidth,
            Height = s.StageHeight,
            TextNumber = s.TextNumber,
            Text = s.WantedText,
            Reference = s.WantedRef,
            IsScripture = s.WantedScripture,
            Back = s.WentBack,
            TextVisible = s.TextVisible,
            LookNumber = s.LookNumber,
            GlitchNumber = s.GlitchNumber,
            GlitchOn = s.GlitchEnabled,
            Style = s.Style,
            Scripture = s.Scripture,
            Glitch = s.GlitchSettings,
            Background = background,
            BackgroundIsImage = s.HasImage,
            BackgroundWaits = backgroundWaits,
            Playing = s.IsPlaying,
            Loop = s.Loop,
            Fill = s.VideoFill,
            Position = s.HasVideo && s.VideoReady ? s.Player.Position.TotalMilliseconds : -1,
            Clock = LinkRules.Clock,
            Page = s.Slide is BitmapSource page ? _sender.OfferPage(page, LinkRules.Now) : null,
            Logo = logo,
            LogoWaits = logoWaits,
            LogoOn = s.LogoActive,
            Black = s.Blackout,
            BlackMs = s.BlackMs,
            Alert = s.Alert.Settings,
            AlertOn = s.Alert.On,
            AlertNumber = s.Alert.Number,
            AlertText = s.Alert.Text,
        };
    }

    /// <summary>
    /// What the second laptop needs to know about a file. The very first time, the file has to be looked at: that happens
    /// in the background ("waits"), and the scene goes out again with the answer, so the words never wait for it.
    /// </summary>
    private LinkFile ForLink(string path, out bool waits)
    {
        waits = false;
        if (string.IsNullOrEmpty(path) || _unreadable.Contains(path)) return null;
        var known = LinkFiles.Remembered(path);
        if (known != null) return known;

        waits = true;
        if (_looking.Add(path))
        {
            LinkRules.Forget(Task.Run(() =>
            {
                var found = LinkFiles.Describe(path);
                Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
                {
                    _looking.Remove(path);
                    if (found == null) _unreadable.Add(path);
                    QueueScene();
                }));
            }));
        }
        return null;
    }

    /// <summary>A PDF or PowerPoint page that will probably be next: it goes ahead, so that Next is immediate on both laptops.</summary>
    private void SendPageAhead(BitmapSource page)
    {
        if (_sending && _sender != null) _sender.OfferPage(page, LinkRules.Soon);
    }

    private void SendBeat()
    {
        if (!_sending || _sender == null || !_stage.HasVideo || !_stage.VideoReady) return;
        var file = LinkFiles.Remembered(_stage.VideoPath);
        if (file != null) _sender.Beat(file.Id, _stage.Player.Position.TotalMilliseconds, _stage.IsPlaying);
    }

    /// <summary>
    /// Copies the backgrounds and the logo to the second laptop ahead of time, and then, slowly, what is in the Media tab.
    /// A video only has to travel once: after that it starts there as quickly as here.
    /// </summary>
    private void OfferLinkLibrary()
    {
        if (!_sending || _sender == null) return;
        const long mostEach = 800L * 1024 * 1024;
        const long mostTogether = 3L * 1024 * 1024 * 1024;
        var soon = new[] { _settings.ScriptureBackground, _settings.SongBackground, _settings.LogoPath };
        var later = _media.Where(m => !m.Missing).Select(m => m.Path).ToList();
        var to = _sender;
        LinkRules.Forget(Task.Run(() =>
        {
            var files = new List<LinkFile>();
            var seen = new HashSet<string>();
            long together = 0;

            void Add(string path, int priority)
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
                string ready = VideoConverter.ReadyToPlay(path);
                var f = ready == null ? null : LinkFiles.Describe(ready);
                if (f == null || seen.Contains(f.Id)) return;
                if (priority == LinkRules.Later)
                {
                    if (f.Size > mostEach || together + f.Size > mostTogether) return;
                    together += f.Size;
                }
                seen.Add(f.Id);
                files.Add(new LinkFile { Id = f.Id, Size = f.Size, Ext = f.Ext, Priority = priority });
            }

            foreach (var path in soon) Add(path, LinkRules.Soon);
            foreach (var path in later) Add(path, LinkRules.Later);
            to.OfferLibrary(files);
        }));
    }

    // =====================================================================
    // The second laptop: receiving
    // =====================================================================
    private void StartReceiving()
    {
        if (_receiver != null) return;
        var l = _settings.Link;
        EndSending();
        _output?.Close();
        StartLooking();

        if (_store == null)
        {
            _store = new LinkStore();
            _store.Arrived += id => Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() => FollowArrived(id)));
        }
        var store = _store;
        var own = _media.Where(m => !m.Missing).Select(m => m.Path).ToList();
        LinkRules.Forget(Task.Run(() => store.Look(own)));

        StartFollowStage();

        var r = new LinkReceiver(l.Id, Environment.MachineName, LinkRules.Digits(l.MainCode), l.MainId, LinkPlace.FromAddress(l.Address), _finder, _store);
        r.StateChanged += state => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (ReferenceEquals(_receiver, r)) LinkStateChanged(state);
        }));
        r.SceneArrived += scene =>
        {
            bool first;
            lock (_sceneGate)
            {
                first = _nextScene == null;
                _nextScene = scene; // only the newest counts
            }
            if (first) Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(FollowNext));
        };
        r.BeatArrived += beat => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_remote == null || beat.File != _bgShown) return;
            SetWhere(beat.Position, beat.Clock, beat.Playing);
            SyncFollowVideo();
        }));
        r.MainClosed += () => Dispatcher.BeginInvoke(new Action(() =>
        {
            _scene = null; // whatever comes next is new
            _remote?.SetBlackout(true);
        }));
        _receiver = r;
        r.Start();
        SyncToggles();
        UpdateLinkUi();
    }

    /// <summary>Shows the main laptop's stage in place of this laptop's own, which keeps its songs, styles and settings to itself.</summary>
    private void StartFollowStage()
    {
        _ownWasPlaying = _stage.HasVideo && _stage.IsPlaying;
        if (_ownWasPlaying) _stage.TogglePlay();
        if (_stage.GlitchEnabled) SetGlitch(false);

        _scene = null;
        lock (_sceneGate) _nextScene = null;
        _bgShown = null;
        _logoShown = null;
        _alertShown = -1;
        _alertShownText = null;
        _followShown = false;
        _whereKnown = false;
        _jumpLead = 150;

        var s = new StageState(new TextStyleSettings(), new GlitchSettings(), new ScriptureSettings(), new AlertSettings());
        s.Player.IsMuted = _settings.Muted;
        s.Player.Volume = Math.Clamp(_settings.Volume, 0, 1);
        s.Player.MediaOpened += (_, _) => SyncFollowVideo();
        s.ConvertRequested += (path, full) => LinkRules.Forget(ConvertForFollowAsync(s, path, full));
        s.LogoConvertRequested += path => LinkRules.Forget(ConvertLogoForFollowAsync(s, path));
        s.MediaError += message => Storage.Log("Link: " + message); // nobody is sitting here to answer a message box
        _remote = s;
        _remoteView = new StageView(s);
        PreviewBox.Child = _remoteView;
        SetFollowingUi(true);
    }

    private void StopReceiving()
    {
        if (_receiver == null) return;
        var r = _receiver;
        _receiver = null;
        r.Dispose();
        _output?.Close();
        _bgLate.Stop();

        var s = _remote;
        _remote = null;
        _scene = null;
        lock (_sceneGate) _nextScene = null;
        PreviewBox.Child = _preview;
        _remoteView?.Detach();
        _remoteView = null;
        if (s != null)
        {
            s.Alert.Hide();
            s.SetGlitchEnabled(false);
            s.Glitch.SetRunning(false);
            s.SetLogo(null);
            s.ClearVideo();
        }
        SetFollowingUi(false);
        if (_ownWasPlaying && _stage.HasVideo && !_stage.IsPlaying) _stage.TogglePlay();
        if (LinkPanel.Visibility != Visibility.Visible) StopLooking();
        else ShowPlaces();
        SyncToggles();
        UpdateLinkUi();
    }

    private void SetFollowingUi(bool on)
    {
        foreach (var e in new UIElement[] { MainTabs, TextBtn, GlitchBtn, LogoBtn, AlertBtn, BlackBtn, PlayBtn, LoopChk, FillChk, GlitchMoreBtn, SlideList, NextBtn, BackBtn })
            e.IsEnabled = !on;
        if (!on) UpdateVideoUi();
    }

    private void LinkStateChanged(LinkState state)
    {
        switch (state)
        {
            case LinkState.Connected:
                _settings.Link.MainId = _receiver.MainId;
                _settings.Link.MainName = _receiver.MainName;
                MarkSettingsDirty();
                LinkPanel.Visibility = Visibility.Collapsed;
                if (!_followShown)
                {
                    _followShown = true; // after that it is up to whoever is here: Esc or Present
                    if (_output == null) TogglePresent();
                }
                break;
            case LinkState.WrongCode:
                StopReceiving();
                _linkProblem = "That code is not right. Type the one that the main laptop shows now.";
                OpenLinkPanel();
                break;
            case LinkState.OtherVersion:
                StopReceiving();
                _linkProblem = "The two laptops have different versions of EasyPresent. Update both, then try again.";
                OpenLinkPanel();
                break;
        }
        SyncToggles();
        UpdateLinkUi();
    }

    /// <summary>The keyboard of the second laptop while it follows: full screen on or off, and the sound. Nothing else.</summary>
    private void FollowKey(KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.P) TogglePresent();
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.M) ToggleMute();
        else if (e.Key == Key.Escape && _output != null && _outputOverWindow) _output.Close();
        else return;
        e.Handled = true;
    }

    // ------------------------------------------------------------------ putting a scene on the screen

    private void FollowNext()
    {
        LinkScene next;
        lock (_sceneGate)
        {
            next = _nextScene;
            _nextScene = null;
        }
        if (next == null || _remote == null) return;
        try
        {
            Follow(next);
        }
        catch (Exception ex)
        {
            Storage.Log("Link: " + ex);
        }
    }

    private void Follow(LinkScene n)
    {
        var s = _remote;
        var old = _scene?.Session == n.Session ? _scene : null; // null: nothing to compare with, so everything counts as new
        _scene = n;

        s.SetStageSize(n.Width, n.Height); // the same size as there, so the lines break in the same places
        CopyInto(n.Style, s.Style);
        CopyInto(n.Scripture, s.Scripture);
        CopyInto(n.Glitch, s.GlitchSettings);
        CopyInto(n.Alert, s.Alert.Settings);
        if (old == null || old.LookNumber != n.LookNumber) s.NotifyStyleChanged();
        if (old == null || old.GlitchNumber != n.GlitchNumber) s.NotifyGlitchSettingsChanged(true);
        if (s.GlitchEnabled != n.GlitchOn)
        {
            s.SetGlitchEnabled(n.GlitchOn);
            if (n.GlitchOn) s.Glitch.Restart();
        }

        if (old == null || old.TextNumber != n.TextNumber) s.SetText(n.Text, n.Reference, n.IsScripture, n.Back);
        s.SetTextVisible(n.TextVisible);

        FollowPage(n);
        FollowBackground(n);
        FollowLogo(n);

        s.BlackMs = Math.Clamp(n.BlackMs, 100, 5000);
        s.SetBlackout(n.Black);

        if (!n.AlertOn)
        {
            s.Alert.Hide();
        }
        else if (n.AlertNumber != _alertShown || n.AlertText != _alertShownText)
        {
            _alertShown = n.AlertNumber;
            _alertShownText = n.AlertText;
            s.Alert.Show(n.AlertText);
        }
        else if (s.Alert.On && old != null && !SameAlert(old.Alert, n.Alert))
        {
            s.Alert.Refresh();
        }
        SyncToggles();
    }

    private static bool SameAlert(AlertSettings a, AlertSettings b) =>
        a == null || b == null ||
        (a.Place == b.Place && a.BarColor == b.BarColor && a.TextColor == b.TextColor && a.FontFamily == b.FontFamily &&
         a.Bold == b.Bold && a.Size == b.Size && a.Speed == b.Speed && a.Times == b.Times);

    private static void CopyInto<T>(T from, T to) where T : class
    {
        if (from == null) return;
        foreach (var p in typeof(T).GetProperties())
            if (p.CanRead && p.CanWrite) p.SetValue(to, p.GetValue(from));
    }

    private void FollowPage(LinkScene n)
    {
        if (n.Page == null)
        {
            _remote.ClearSlide();
            return;
        }
        var picture = _store.Page(n.Page); // null: it is still on its way, and is shown the moment it is here
        if (picture != null && !ReferenceEquals(_remote.Slide, picture)) _remote.ShowSlide(picture);
    }

    private void FollowBackground(LinkScene n)
    {
        var s = _remote;
        if (s.Loop != n.Loop) s.Loop = n.Loop;
        if (s.VideoFill != n.Fill) s.SetVideoFill(n.Fill);
        if (n.BackgroundWaits) return; // the details follow in a moment

        string id = n.Background?.Id;
        if (id == null)
        {
            _bgLate.Stop();
            _bgShown = null;
            if (s.HasBackground) s.ClearVideo();
            return;
        }

        if (id != _bgShown)
        {
            string path = _store.Find(id);
            if (path == null)
            {
                _receiver?.Want(n.Background, LinkRules.Now);
                if (!_bgLate.IsEnabled) _bgLate.Start();
                return;
            }
            _bgLate.Stop();
            _bgShown = id;
            _whereKnown = false;
            _jumps = 0;
            if (n.BackgroundIsImage) s.ShowImage(path);
            else s.PlayVideo(path);
        }
        if (n.BackgroundIsImage || !s.HasVideo) return;
        if (s.IsPlaying != n.Playing) s.TogglePlay();
        if (n.Position >= 0) SetWhere(n.Position, n.Clock, n.Playing);
        SyncFollowVideo();
    }

    private void FollowLogo(LinkScene n)
    {
        var s = _remote;
        if (n.LogoWaits) return;
        string id = n.Logo?.Id;
        if (id != _logoShown)
        {
            string path = id == null ? null : _store.Find(id);
            if (id != null && path == null)
            {
                _receiver?.Want(n.Logo, n.LogoOn ? LinkRules.Now : LinkRules.Soon);
                if (!n.LogoOn) s.SetLogoActive(false);
                return;
            }
            s.SetLogo(path);
            _logoShown = id;
        }
        s.SetLogoActive(n.LogoOn);
    }

    /// <summary>A file or page has arrived: if it belongs on the screen now, there it goes.</summary>
    private void FollowArrived(string id)
    {
        if (_remote == null || _scene == null) return;
        try
        {
            if (_scene.Page == id) FollowPage(_scene);
            if (_scene.Background?.Id == id) FollowBackground(_scene);
            if (_scene.Logo?.Id == id) FollowLogo(_scene);
        }
        catch (Exception ex)
        {
            Storage.Log("Link: " + ex);
        }
    }

    // ------------------------------------------------------------------ keeping the two videos in step

    private void SetWhere(double position, double clock, bool playing)
    {
        _whereKnown = true;
        _where = position;
        _whereClock = clock;
        _wherePlaying = playing;
    }

    /// <summary>
    /// Compares this laptop's video with the main one and jumps when they are noticeably apart. A jump takes a moment itself,
    /// so the next one aims a little ahead, by as much as the last one fell short. Small differences are left alone.
    /// </summary>
    private void SyncFollowVideo()
    {
        var s = _remote;
        if (s == null || _receiver == null || !_whereKnown || !s.HasVideo || !s.VideoReady) return;
        if (!s.Player.NaturalDuration.HasTimeSpan) return;
        double length = s.Player.NaturalDuration.TimeSpan.TotalMilliseconds;
        if (length < 2000) return;

        double now = LinkRules.Clock;
        if (now - _jumpedAt < (_jumps < 2 ? 1500 : 5000)) return; // let the last jump settle
        double target = _where + (_wherePlaying ? now + _receiver.Offset - _whereClock : 0);
        target = s.Loop ? ((target % length) + length) % length : Math.Clamp(target, 0, length);
        double apart = target - s.Player.Position.TotalMilliseconds;
        if (s.Loop && apart > length / 2) apart -= length;
        if (s.Loop && apart < -length / 2) apart += length;

        if (_jumpUnchecked)
        {
            _jumpUnchecked = false;
            if (_wherePlaying && Math.Abs(apart) < 3000) _jumpLead = Math.Clamp(_jumpLead + apart, 0, 2500);
        }
        double allowed = _jumps < 5 ? 200 : 3000; // a slow laptop is not made to jump for ever
        if (Math.Abs(apart) <= allowed) return;

        _jumps++;
        _jumpedAt = now;
        _jumpUnchecked = true;
        double to = target + (_wherePlaying ? _jumpLead : 0);
        to = s.Loop ? to % length : Math.Min(to, length);
        s.Player.Position = TimeSpan.FromMilliseconds(to);
    }

    private async Task ConvertForFollowAsync(StageState s, string path, bool full)
    {
        try
        {
            await VideoConverter.ConvertAsync(path, full, null);
            if (ReferenceEquals(_remote, s) && _bgShown != null && IsSamePath(_store.Find(_bgShown), path)) s.PlayVideo(path);
        }
        catch (Exception ex)
        {
            Storage.Log("Link: could not convert " + path + ": " + ex.Message);
        }
    }

    private async Task ConvertLogoForFollowAsync(StageState s, string path)
    {
        try
        {
            await VideoConverter.ConvertAsync(path, false, null);
            if (ReferenceEquals(_remote, s)) s.LogoCopyReady(path);
        }
        catch (Exception ex)
        {
            Storage.Log("Link: could not convert " + path + ": " + ex.Message);
        }
    }

    // =====================================================================
    // The page in the Settings tab
    // =====================================================================
    private void BuildLinkPage()
    {
        var l = _settings.Link;
        var page = AddStylePage("Two laptops");

        var main = AddSection(page, "Main laptop (sends)");
        var code = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        void ShowCode() => code.Text = LinkRules.Digits(l.Code).Insert(3, " ");
        ShowCode();
        var codeRow = new StackPanel { Orientation = Orientation.Horizontal };
        codeRow.Children.Add(code);
        codeRow.Children.Add(MakeButton("New code", () =>
        {
            l.Code = LinkRules.NewCode();
            _sender?.UseCode(l.Code);
            ShowCode();
            MarkSettingsDirty();
            UpdateLinkUi();
        }, "Btn"));
        AddRow(main, "Code", codeRow);
        var off = new ComboBox
        {
            ItemsSource = new[] { "The other screen keeps the last slide", "The other screen goes black" },
            SelectedIndex = l.BlackWhenOff ? 1 : 0,
            Height = 32,
            MaxWidth = 300,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        off.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            l.BlackWhenOff = off.SelectedIndex == 1;
            MarkSettingsDirty();
            UpdateLinkUi();
        };
        AddRow(main, "When I turn it off", off);

        var second = AddSection(page, "Second laptop (receives)");
        var address = new TextBox
        {
            Style = Look("Field"),
            Text = l.Address ?? "",
            Tag = "Only if the main laptop is not found",
            MaxWidth = 300,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        address.TextChanged += (_, _) =>
        {
            l.Address = address.Text.Trim();
            MarkSettingsDirty();
            ShowPlaces();
        };
        AddRow(second, "Main's address", address);

        var both = AddSection(page, "This laptop");
        var mine = new TextBlock { TextWrapping = TextWrapping.Wrap };
        page.IsVisibleChanged += (_, _) =>
        {
            if (!page.IsVisible) return;
            string found = LinkFinder.MyAddresses();
            mine.Text = found.Length > 0 ? found : "Not on any network";
        };
        AddRow(both, "Address", mine);
        AddTick(both, "Turn the link on when EasyPresent opens", () => l.AtStart, v =>
        {
            l.AtStart = v;
            MarkSettingsDirty();
        });
    }

    /// <summary>The app is closing.</summary>
    private void EndLink()
    {
        _receiver?.Dispose();
        _receiver = null;
        StopLooking();
        EndSending();
        if (_remote == null) return;
        _remote.Glitch.SetRunning(false);
        _remote.SetLogo(null);
        _remote.ClearVideo();
    }
}

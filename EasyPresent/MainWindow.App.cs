using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using EasyPresent.Core;

namespace EasyPresent;

// Updates, the About page, and saving a copy of the songs.
public partial class MainWindow
{
    private UpdateInfo _update;
    private bool _updating;

    // =====================================================================
    // Updates
    // =====================================================================

    /// <summary>A little after starting, quietly looks for a newer version. Nothing is shown when there is none, or no internet.</summary>
    private async Task LookForUpdateQuietlyAsync()
    {
        string now = Updater.Current.ToString();
        if (_settings.LastVersion != null && _settings.LastVersion != now) Status($"EasyPresent was updated to version {now}.");
        _settings.LastVersion = now;
        MarkSettingsDirty();

        if (!_settings.CheckForUpdates || now == "1.0.0") return; // 1.0.0 = started from the source code
        if (DateTime.UtcNow - _settings.LastUpdateCheck < TimeSpan.FromHours(4)) return;
        await Task.Delay(TimeSpan.FromSeconds(8));
        try
        {
            var found = await Updater.CheckAsync();
            _settings.LastUpdateCheck = found == null ? DateTime.UtcNow : default; // keep saying so at every start until it is installed
            MarkSettingsDirty();
            if (found != null) OfferUpdate(found);
        }
        catch (Exception ex)
        {
            Storage.Log("Update check: " + ex.Message);
        }
    }

    private async Task LookForUpdateNowAsync()
    {
        try
        {
            Status("Looking for a newer version...", keep: true);
            var found = await Updater.CheckAsync();
            if (found == null) Status($"You have the newest version ({Updater.Current}).");
            else
            {
                HideStatus();
                OfferUpdate(found);
            }
        }
        catch (Exception ex)
        {
            Storage.Log("Update check: " + ex.Message);
            Status("Could not check for updates. Make sure this laptop is connected to the internet.");
        }
    }

    private void OfferUpdate(UpdateInfo found)
    {
        if (_updating) return;
        _update = found;
        UpdateText.Text = $"EasyPresent {found.Version} is available ({Math.Max(1, found.Size / 1_000_000)} MB).";
        UpdateNowBtn.IsEnabled = true;
        UpdateBar.Visibility = Visibility.Visible;
    }

    private void UpdateLater_Click(object sender, RoutedEventArgs e) => UpdateBar.Visibility = Visibility.Collapsed;

    private void UpdateNotes_Click(object sender, RoutedEventArgs e) => OpenInWindows(_update?.NotesUrl ?? Updater.HomePage);

    private async void UpdateNow_Click(object sender, RoutedEventArgs e)
    {
        if (_update == null || _updating) return;
        if (_output != null)
        {
            Status("Stop presenting first. The app has to close to update.");
            return;
        }

        _updating = true;
        UpdateNowBtn.IsEnabled = false;
        UpdateLaterBtn.IsEnabled = false;
        try
        {
            UpdateText.Text = "Downloading...";
            string installer = await Updater.DownloadAsync(_update, percent => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_updating) UpdateText.Text = $"Downloading... {percent}%";
            })));

            if (_output != null)
            {
                // Somebody started presenting meanwhile: never close the app under them.
                UpdateText.Text = $"EasyPresent {_update.Version} is ready. Press Update when you have finished presenting.";
                return;
            }

            var answer = MessageBox.Show(this,
                "EasyPresent will now close, update and open again. Windows will ask for permission: choose Yes.",
                "Update EasyPresent", MessageBoxButton.OKCancel, MessageBoxImage.Information);
            if (answer != MessageBoxResult.OK || _output != null)
            {
                UpdateText.Text = $"EasyPresent {_update.Version} is ready to install.";
                return;
            }
            SaveAll();
            Updater.Install(installer);
            Close();
        }
        catch (Exception ex)
        {
            Storage.Log("Update failed: " + ex);
            UpdateText.Text = "The update could not be downloaded. Check the internet connection and try again.";
        }
        finally
        {
            _updating = false;
            UpdateNowBtn.IsEnabled = true;
            UpdateLaterBtn.IsEnabled = true;
        }
    }

    // =====================================================================
    // About page
    // =====================================================================
    private void BuildAboutPage()
    {
        var page = AddStylePage("About and updates", "EasyPresent");

        var about = AddSection(page, "Version");
        AddRow(about, "Installed", new TextBlock { Text = Updater.Current.ToString() });
        AddRow(about, "Updates", MakeButton("Check now", () => _ = LookForUpdateNowAsync(), "Btn"));
        AddTick(about, "Look for updates when the app starts", () => _settings.CheckForUpdates, v =>
        {
            _settings.CheckForUpdates = v;
            MarkSettingsDirty();
        });

        var songs = AddSection(page, "Your songs");
        var row = new WrapPanel();
        row.Children.Add(MakeButton("Save a copy...", SaveSongsCopy, "Btn"));
        row.Children.Add(MakeButton("Add from a copy...", AddSongsFromCopy, "Btn"));
        AddRow(songs, "Songbook", row);
        AddRow(songs, "Everything else", MakeButton("Open the data folder", () =>
        {
            Directory.CreateDirectory(Storage.Folder);
            OpenInWindows(Storage.Folder);
        }, "Btn"));

        var legal = AddSection(page, "Licences");
        var links = new WrapPanel();
        links.Children.Add(MakeButton("Bibles, ffmpeg and other parts", () => OpenInWindows(System.IO.Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt")), "Btn"));
        links.Children.Add(MakeButton("Website", () => OpenInWindows(Updater.HomePage), "Btn"));
        AddRow(legal, "Details", links);
    }

    private void OpenInWindows(string what)
    {
        try
        {
            Process.Start(new ProcessStartInfo(what) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Storage.Log("Could not open " + what + ": " + ex.Message);
            Status("Could not open that.");
        }
    }

    private void SaveSongsCopy()
    {
        var dlg = new SaveFileDialog
        {
            Title = "Save a copy of the songbook",
            FileName = $"EasyPresent songs {DateTime.Now:yyyy-MM-dd}.json",
            Filter = "EasyPresent songs|*.json",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            Storage.WriteFile(dlg.FileName, new SongBook { Songs = _songs.ToList() });
            Status($"Saved a copy of {Count(_songs.Count, "song")}.");
        }
        catch (Exception ex)
        {
            Storage.Log("Song copy failed: " + ex);
            Status("Could not save the copy: " + ex.Message);
        }
    }

    /// <summary>Adds the songs this songbook does not have. Songs that are already here are never changed.</summary>
    private void AddSongsFromCopy()
    {
        var dlg = new OpenFileDialog { Title = "Choose a copy of a songbook", Filter = "EasyPresent songs|*.json|All files|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var have = new HashSet<Guid>(_songs.Select(s => s.Id));
            int added = 0;
            foreach (var s in Storage.ReadFile<SongBook>(dlg.FileName).Songs ?? new List<Song>())
            {
                if (s == null || !have.Add(s.Id)) continue;
                s.PropertyChanged += Song_Changed;
                _songs.Add(s);
                added++;
            }
            if (added > 0)
            {
                MarkSongsDirty();
                UpdateSongCount();
            }
            Status(added > 0 ? $"Added {Count(added, "song")}." : "There were no new songs in that file.");
        }
        catch (Exception ex)
        {
            Storage.Log("Adding songs failed: " + ex);
            Status("That file is not a copy of an EasyPresent songbook.");
        }
    }
}

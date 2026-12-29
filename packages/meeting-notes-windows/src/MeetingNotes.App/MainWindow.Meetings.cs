using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MeetingNotes.Audio;
using MeetingNotes.Core;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace MeetingNotes.App;

/// <summary>One line of the meetings list or tree. <see cref="State"/> drives its icon in XAML.</summary>
public sealed record MeetingRow(Meeting Meeting, string State, string Subtitle, bool Outdated)
{
    public string Title => Meeting.Title;
    public bool IsSelected { get; set; }
    public bool IsExpanded { get; set; }   // bound for every tree item; means nothing here
}

// The meetings list and the selected meeting.
public partial class MainWindow
{
    private List<Meeting> _allMeetings = [];
    private Meeting? _current;          // the meeting shown on the right
    private string? _shownContent;      // what the Summary/Transcript/Markdown tabs were built from
    private string _savedNotes = "", _savedPeople = "";
    private string _playerKey = "";     // which files the player has loaded
    private bool _fillingList;
    private List<string> _folders = [];

    // ---- list ----

    /// <summary>
    /// Re-read the notes folder. Shows the meeting with <paramref name="selectAudio"/>
    /// if given, else stays on the current one.
    /// </summary>
    private void RefreshMeetings(string? selectAudio = null)
    {
        _allMeetings = HasNotesFolder ? new MeetingStore(MeetingsDir).List() : [];
        _folders = HasNotesFolder ? new MeetingStore(MeetingsDir).Folders() : [];
        var show = selectAudio is not null ? _allMeetings.FirstOrDefault(m => m.AudioBase == selectAudio) : null;
        show ??= _current is null ? null
            : _allMeetings.FirstOrDefault(m => m.Path == _current.Path)
              ?? _allMeetings.FirstOrDefault(m => m.AudioBase == _current.AudioBase);
        // Don't leave a new recording hidden behind the filter.
        if (selectAudio is not null && show is not null && _person is { } p && !MeetingPeople.TookPart(p, show)) _person = null;
        if (show is null) ClearDetail(); else ShowMeeting(show);
        FillList();
        UpdateSmartIndex();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => FillList();

    private void FillList()
    {
        var query = SearchBox.Text.Trim();
        UpdatePersonFilter();
        var filtering = query.Length > 0 || _person is not null;
        var rows = _allMeetings.Where(m => _person is null || MeetingPeople.TookPart(_person, m))
            .Where(m => MeetingSearch.Matches(query, m)).ToList();
        ShowPersonSuggestions(query);
        _fillingList = true;
        ShowRelated(query, rows);
        NothingFound.Visibility = filtering && rows.Count == 0 && RelatedList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_asFolders)
        {
            MeetingList.ItemsSource = null;
            // A search or filter shows every match, whatever is collapsed, and no empty folders.
            FillTree(FolderNode.Tree(filtering ? [] : _folders, rows), expandAll: filtering);
        }
        else
        {
            MeetingTree.ItemsSource = null;
            var list = rows.Select(m => ToRow(m, showFolder: true)).ToList();
            MeetingList.ItemsSource = list;
            MeetingList.SelectedItem = list.FirstOrDefault(r => r.Meeting.Path == _current?.Path);
        }
        _fillingList = false;
    }

    private MeetingRow ToRow(Meeting m, bool showFolder)
    {
        var active = IsBeingWorkedOn(m);
        var when = m.Date.ToString("MMM d, HH:mm");
        if (m.DurationSeconds > 0) when += $" · {ShortDuration(m.DurationSeconds)}";
        if (showFolder && m.Folder.Length > 0) when += $" · {m.Folder}";
        return new(m, !active ? "" : _recording ? "Recording" : "Processing", when,
            !active && NoteQuality.IsOutdated(m.AppVersion));
    }

    /// <summary>This is the meeting being recorded or processed right now.</summary>
    private bool IsBeingWorkedOn(Meeting m) => IsBusy && _activeAudio.Length > 0 && m.AudioBase == _activeAudio;

    private Meeting? SelectedMeeting() => _current;

    private void OnMeetingSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!_fillingList && MeetingList.SelectedItem is MeetingRow row)
        {
            RelatedList.SelectedItem = null;
            ShowMeeting(row.Meeting);
        }
    }

    // ---- detail ----

    private void ReloadSelectedMeeting() => RefreshMeetings();

    private bool NotesEdited => MyNotesBox.Text.ReplaceLineEndings("\n").Trim() != _savedNotes;

    private void ShowMeeting(Meeting m)
    {
        if (!File.Exists(m.Path)) { ClearDetail(); return; }
        // The same meeting shown again (it was saved, renamed, processed) must not throw
        // away what the user is typing.
        var same = _current is not null && (_current.Path == m.Path || _current.AudioBase == m.AudioBase);
        var keepNotes = same && NotesEdited;
        var keepPeople = same && PeopleBox.Text != _savedPeople;
        _current = m;

        var content = File.ReadAllText(m.Path);
        DetailContent.Visibility = Visibility.Visible;
        DetailEmpty.Visibility = Visibility.Collapsed;
        DetailTitle.Text = m.Title;
        DurationLabel.Text = m.DurationSeconds > 0 ? $"Duration: {FormatTime(m.DurationSeconds)}" : "";
        if (content != _shownContent || !same)
        {
            _shownContent = content;
            DetailBox.Text = content;
            SummaryView.Document = NoteRenderer.Summary(content);
            TranscriptView.Document = NoteRenderer.Transcript(content);
        }
        _savedNotes = NoteFormat.ExistingPersonalNotes(content);
        if (!keepNotes) MyNotesBox.Text = _savedNotes;
        _savedPeople = string.Join(", ", NoteFormat.People(content));
        if (!keepPeople) PeopleBox.Text = _savedPeople;
        ShowPeopleChips(NoteFormat.People(content));
        _otherSpeakers = SpeakerLabels.Others(NoteFormat.ExistingTranscript(content));
        LoadAudioPlayer(m, content);
        UpdateDetailState();
        ShowSuggestions(m, content);
    }

    private void OnMyNotesChanged(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized) NotesUnsaved.Visibility = NotesEdited ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>What can be done with the shown meeting depends on what the app is busy with.</summary>
    private void UpdateDetailState()
    {
        if (_current is not { } m) return;
        var active = IsBeingWorkedOn(m);
        var hasAudio = _playerKey.Length > 0;
        RegenerateButton.IsEnabled = !IsBusy;
        TrimButton.IsEnabled = !IsBusy;
        TrimButton.Visibility = hasAudio ? Visibility.Visible : Visibility.Collapsed;
        CompressButton.Visibility = _hasWav && !IsBusy ? Visibility.Visible : Visibility.Collapsed;
        SpeakersButton.IsEnabled = !active;
        SpeakersButton.Visibility = _otherSpeakers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DeleteButton.IsEnabled = !active;
        FolderButton.IsEnabled = !active;
        FolderButton.Content = "📁 " + (m.Folder.Length > 0 ? m.Folder : "No folder");
        DetailBusyPanel.Visibility = active && _processing ? Visibility.Visible : Visibility.Collapsed;

        var outdated = NoteQuality.IsOutdated(m.AppVersion) && !active;
        OutdatedText.Text = $"Generated with an older version{(m.AppVersion.Length > 0 ? $" ({m.AppVersion})" : "")}. "
            + "Transcripts and summaries have improved since - re-generate to refresh this note.";
        OutdatedBanner.Visibility = outdated ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearDetail()
    {
        _current = null;
        _shownContent = null;
        _savedNotes = _savedPeople = "";
        DetailBox.Text = MyNotesBox.Text = PeopleBox.Text = DurationLabel.Text = DetailTitle.Text = "";
        SummaryView.Document = TranscriptView.Document = null;
        DetailContent.Visibility = Visibility.Collapsed;
        DetailEmpty.Visibility = Visibility.Visible;
        UnloadPlayer();
    }

    private void OnSavePeople(object sender, RoutedEventArgs e)
    {
        if (SelectedMeeting() is not { } m) return;
        try
        {
            var people = NoteFormat.ParsePeopleInput(PeopleBox.Text);
            StatusText.Text = MeetingStore.SavePeople(m.Path, people) ? "Participants saved." : "No changes.";
            PeopleBox.Text = _savedPeople = string.Join(", ", people);
            if (_recording && IsBeingWorkedOn(m)) RecordPeopleBox.Text = PeopleBox.Text;
            ReloadSelectedMeeting();
        }
        catch (Exception ex) { StatusText.Text = "Couldn't save participants: " + ex.Message; }
    }

    private void OnPeopleKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        OnSavePeople(sender, e);
    }

    private void OnSaveMyNotes(object sender, RoutedEventArgs e)
    {
        if (SelectedMeeting() is not { } m) return;
        try
        {
            StatusText.Text = MeetingStore.SavePersonalNotes(m.Path, MyNotesBox.Text)
                ? "My notes saved." : "No changes.";
            MyNotesBox.Text = _savedNotes = MyNotesBox.Text.ReplaceLineEndings("\n").Trim();
            NotesUnsaved.Visibility = Visibility.Collapsed;
            ReloadSelectedMeeting();
        }
        catch (Exception ex) { StatusText.Text = "Couldn't save notes: " + ex.Message; }
    }

    // ---- copy ----

    private void OnCopyNote(object sender, RoutedEventArgs e)
    {
        var content = _shownContent ?? "";
        var (what, text) = DetailTabs.SelectedIndex switch
        {
            0 => ("Summary", NoteFormat.ExtractSummary(content)),
            1 => ("Transcript", NoteFormat.ExtractTranscript(content)),
            2 => ("My notes", MyNotesBox.Text),
            _ => ("Markdown", content),
        };
        if (text.Length == 0) return;
        // Another app can be holding the clipboard; that must not crash us.
        try { Clipboard.SetText(text); StatusText.Text = what + " copied."; }
        catch (System.Runtime.InteropServices.ExternalException) { StatusText.Text = "The clipboard is busy - try again."; }
    }

    // ---- rename ----

    private void OnRename(object sender, RoutedEventArgs e)
    {
        if (SelectedMeeting() is not { } m) return;
        var newName = ShowInputDialog("Rename meeting", "New name:", m.Title);
        if (newName is null || newName.Trim() == m.Title) return;

        var newPath = new MeetingStore(m.Root).Rename(m, newName.Trim());
        if (newPath is null) { StatusText.Text = "Rename failed (name conflict or invalid)."; return; }
        StatusText.Text = $"Renamed to {Path.GetFileNameWithoutExtension(newPath)}.";
        RefreshMeetings(m.AudioBase);
    }

    private string? ShowInputDialog(string title, string prompt, string defaultValue)
    {
        var dlg = new Window
        {
            Title = title, Width = 400, Height = 180,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, Owner = this,
        };
        var stack = new StackPanel { Margin = new Thickness(16) };
        stack.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        var textBox = new TextBox { Text = defaultValue };
        textBox.SelectAll();
        stack.Children.Add(textBox);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        var ok = new Button { Content = "OK", Width = 80, IsDefault = true };
        var cancel = new Button { Content = "Cancel", Width = 80, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        ok.Click += (_, _) => { dlg.DialogResult = true; dlg.Close(); };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        stack.Children.Add(buttons);
        dlg.Content = stack;
        textBox.Focus();
        return dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(textBox.Text)
            ? textBox.Text : null;
    }

    // ---- delete ----

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (SelectedMeeting() is not { } m) return;
        if (IsBeingWorkedOn(m)) { StatusText.Text = "This meeting is still being recorded or processed."; return; }
        var result = MessageBox.Show($"Delete \"{m.Title}\" and its audio tracks?",
            "Delete meeting", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes) return;

        UnloadPlayer();
        new MeetingStore(m.Root).Delete(m);
        ClearDetail();
        StatusText.Text = "Deleted.";
        RefreshMeetings();
    }

    // ---- audio player ----

    private bool _hasWav;

    /// <summary>Stop playback and let go of the files, so they can be changed.</summary>
    private void UnloadPlayer()
    {
        _player?.Unload();
        _playerKey = "";
        _hasWav = false;
        PlayerPanel.Visibility = Visibility.Collapsed;
    }

    private void LoadAudioPlayer(Meeting m, string content)
    {
        var (system, mic) = AudioRetention.FindTracks(m.Root, m.AudioBase);
        var tracks = new[] { system, mic }.OfType<string>().ToList();
        // Same files as before: leave playback running.
        var key = string.Join("|", tracks.Select(t => t + new FileInfo(t).Length));
        // While these files are being written or replaced, keep our hands off them.
        if (IsBeingWorkedOn(m)) { if (key != _playerKey) UnloadPlayer(); return; }
        if (key == _playerKey) return;

        UnloadPlayer();
        if (tracks.Count == 0) return;
        _playerKey = key;
        _hasWav = tracks.Any(AudioRetention.IsWav);

        var player = _player = new AudioPlayer();
        player.PositionChanged += () => Dispatcher.BeginInvoke(() =>
        {
            if (_player != player || _sliderDragging || !player.IsReady) return;
            PlayerSlider.Maximum = player.Duration;
            PlayerSlider.Value = player.CurrentTime;
            PlayerTime.Text = FormatTime(player.CurrentTime);
        });
        player.PlaybackStopped += () => Dispatcher.BeginInvoke(() =>
        {
            if (_player == player) PlayerPlayPause.Content = "▶";
        });
        player.Load(tracks.ToArray());
        if (!player.IsReady) return;
        if (SpeedPicker.SelectedIndex >= 0) player.SetSpeed(AudioPlayer.Speeds[SpeedPicker.SelectedIndex]);
        PlayerPanel.Visibility = Visibility.Visible;
        PlayerSlider.Maximum = player.Duration;
        PlayerSlider.Value = 0;
        PlayerDuration.Text = FormatTime(player.Duration);
        PlayerTime.Text = FormatTime(0);
        PlayerPlayPause.Content = "▶";
    }

    private void OnPlayerPlayPause(object sender, RoutedEventArgs e)
    {
        if (_player is null || !_player.IsReady) return;
        _player.TogglePlay();
        PlayerPlayPause.Content = _player.IsPlaying ? "⏸" : "▶";
    }

    private void OnPlayerRestart(object sender, RoutedEventArgs e) => _player?.Seek(0);
    private void OnPlayerBack(object sender, RoutedEventArgs e) => _player?.Skip(-15);
    private void OnPlayerForward(object sender, RoutedEventArgs e) => _player?.Skip(15);

    private void OnPlayerSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_player is null || !_player.IsReady) return;
        if (Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed)
        {
            _sliderDragging = true;
            _player.Seek(PlayerSlider.Value);
            PlayerTime.Text = FormatTime(PlayerSlider.Value);
        }
        else if (_sliderDragging)
        {
            _sliderDragging = false;
        }
    }

    private void OnSpeedChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_player is null || SpeedPicker.SelectedIndex < 0) return;
        _player.SetSpeed(AudioPlayer.Speeds[SpeedPicker.SelectedIndex]);
    }

    // ---- formatting ----

    /// <summary>"1 h 05 min", "12 min", "40 s" - for the list.</summary>
    private static string ShortDuration(int seconds) =>
        seconds >= 3600 ? $"{seconds / 3600} h {seconds % 3600 / 60:D2} min"
        : seconds >= 60 ? $"{seconds / 60} min" : $"{seconds} s";

    private static string FormatTime(double seconds)
    {
        var s = Math.Max(0, (int)seconds);
        return s >= 3600 ? $"{s / 3600}:{s % 3600 / 60:D2}:{s % 60:D2}" : $"{s / 60}:{s % 60:D2}";
    }
}

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MeetingNotes.Audio;
using MeetingNotes.Core;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace MeetingNotes.App;

// Experimental: telling the other participants apart by voice, and naming them.
public partial class MainWindow
{
    private static readonly string DataFolder = Path.GetDirectoryName(SettingsPath)!;
    private readonly VoiceStore _voices = new(Path.Combine(DataFolder, "voices.dat"), Secrets.Protect, Secrets.Unprotect);
    private List<string> _otherSpeakers = [];   // the labels in the shown transcript, without "You"

    private static SpeakerRecognizer NewSpeakerRecognizer() => new(
        [Environment.ProcessPath!, SpeakerRecognizer.WorkerArgument],
        SpeakerModels.PathIn(DataFolder, SpeakerModels.Segmentation), SpeakerModels.PathIn(DataFolder, SpeakerModels.Voice),
        (src, dst) => AudioImporter.ConvertToWhisperWav(src, dst));

    // ---- settings ----

    private void OnSpeakersToggled(object sender, RoutedEventArgs e)
    {
        if (!_loadingSettings) ShowSpeakerSettings();
    }

    private void OnRememberVoicesToggled(object sender, RoutedEventArgs e)
    {
        if (!_loadingSettings) ShowSpeakerSettings();
    }

    private void ShowSpeakerSettings()
    {
        SpeakersPanel.Visibility = SpeakersCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        var ready = SpeakerModels.Installed(DataFolder);
        SpeakersStatus.Text = ready ? "✓ Ready." : "⚠ Its models aren't downloaded yet (46 MB).";
        SpeakersDownloadButton.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;

        VoicesPanel.Children.Clear();
        var voices = _voices.Load();
        foreach (var voice in voices)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2), HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
            row.Children.Add(new TextBlock { Text = voice.Name, MinWidth = 160, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(VoiceButton("Rename", "Rename " + voice.Name, () => RenameVoice(voice.Name)));
            row.Children.Add(VoiceButton("Forget", "Forget the voice of " + voice.Name, () => { _voices.Forget(voice.Name); return null; }));
            VoicesPanel.Children.Add(row);
        }
        if (voices.Count > 1) VoicesPanel.Children.Add(VoiceButton("Forget all voices", "Forget all voices", () =>
        {
            if (MessageBox.Show($"Forget all {voices.Count} voices?", "Voices", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                _voices.ForgetAll();
            return null;
        }));
    }

    private Wpf.Ui.Controls.Button VoiceButton(string text, string name, Func<string?> action)
    {
        var button = new Wpf.Ui.Controls.Button { Content = text, FontSize = 12, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 0) };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) =>
        {
            string? said;
            try { said = action(); }
            catch (Exception ex) { DiagnosticLog.Exception("voices: change", ex); said = "Couldn't change the voices: " + ex.Message; }
            ShowSpeakerSettings();
            if (said is not null) SpeakersStatus.Text = said;
        };
        return button;
    }

    /// <summary>Rename a saved person, here and in the meetings where they are a speaker. Returns what to tell the user.</summary>
    private string? RenameVoice(string from)
    {
        // The meeting being processed would bring the old name back.
        if (IsBusy) return "Finish the current recording or processing first.";
        if (ShowInputDialog("Rename person", "New name:", from) is not { } typed) return null;
        var to = SpeakerLabels.Clean(typed);
        if (to.Length == 0) return "That can't be used as a name.";
        if (to == from) return null;
        if (_voices.Load().Any(v => v.Name != from && v.Name.Equals(to, StringComparison.OrdinalIgnoreCase))
            && MessageBox.Show($"{to} is already remembered. Are they the same person? Their voices will be joined.",
                "Rename person", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return null;
        _voices.Rename(from, to);
        var meetings = HasNotesFolder ? new MeetingStore(MeetingsDir).RenameSpeaker(from, to) : 0;
        ReloadSelectedMeeting();
        return $"{from} is now {to}" + (meetings > 0 ? $", in {meetings} meeting{(meetings == 1 ? "" : "s")} too." : ".");
    }

    private async void OnDownloadSpeakerModels(object sender, RoutedEventArgs e)
    {
        SpeakersDownloadButton.IsEnabled = false;
        var running = true;
        try
        {
            await SpeakerModels.DownloadAsync(_http, DataFolder, new Progress<double>(p =>
            {
                if (running) SpeakersStatus.Text = $"Downloading: {p:P0}";
            }));
            running = false;
            ShowSpeakerSettings();
        }
        catch (Exception ex)
        {
            running = false;
            DiagnosticLog.Exception("speakers: download", ex);
            SpeakersStatus.Text = "Download failed: " + ex.Message;
        }
        SpeakersDownloadButton.IsEnabled = true;
    }

    // ---- naming the speakers of a meeting ----

    private async void OnSpeakersButton(object sender, RoutedEventArgs e)
    {
        if (SelectedMeeting() is not { } m || IsBeingWorkedOn(m) || !File.Exists(m.Path)) return;
        var transcript = NoteFormat.ExistingTranscript(File.ReadAllText(m.Path));
        var track = AudioRetention.FindTracks(m.Root, m.AudioBase).System;
        var canRemember = RememberVoicesCheck.IsChecked == true && SpeakersCheck.IsChecked == true
            && track is not null && SpeakerModels.Installed(DataFolder);
        if (ShowSpeakersDialog(transcript, MeetingStore.ReadSpeakerCount(m.Path), canRemember) is not var (names, remember, count)) return;

        var path = new MeetingStore(m.Root).CurrentPath(m.AudioBase, m.Title);
        try
        {
            var recount = MeetingStore.ReadSpeakerCount(path) != count;
            var changed = MeetingStore.SaveSpeakers(path, names, count);
            StatusText.Text = recount ? "Saved. Click Re-generate to split the voices again."
                : changed ? "Speakers saved." : "No changes.";
            ReloadSelectedMeeting();
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("speakers: save", ex);
            StatusText.Text = "Couldn't save the speakers: " + ex.Message;
            return;
        }
        if (remember.Count > 0) await RememberVoicesAsync(track!, transcript, remember);
    }

    /// <summary>Learn the voices from this meeting's audio. Until now nothing about them was stored.</summary>
    private async Task RememberVoicesAsync(string track, string transcript, Dictionary<string, List<string>> labelsByName)
    {
        var (learned, failed) = (new List<string>(), new List<string>());
        var names = labelsByName.Keys.ToList();
        StatusText.Text = $"Remembering the voice of {string.Join(", ", names)}…";
        try
        {
            var prints = await NewSpeakerRecognizer().PrintsAsync(track,
                names.Select(n => labelsByName[n].SelectMany(l => SpeakerLabels.Samples(transcript, l)).ToList()).ToList());
            if (RememberVoicesCheck.IsChecked != true) return;   // switched off meanwhile
            foreach (var (name, print) in names.Zip(prints))
            {
                if (print is null) { failed.Add(name); continue; }
                _voices.Remember(name, print);
                learned.Add(name);
            }
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("voices: remember", ex);
            failed = names.Except(learned).ToList();
        }
        ShowSpeakerSettings();
        StatusText.Text = (learned.Count > 0 ? $"Voices remembered: {string.Join(", ", learned)}. " : "")
            + (failed.Count > 0 ? $"⚠ Couldn't learn the voice of {string.Join(", ", failed)} - too little clear speech." : "");
    }

    // ---- suggestions: "Them 1 sounds like Olena" ----

    private readonly SpeakerSuggestions _suggestions = new(Path.Combine(DataFolder, "speaker-suggestions.json"));
    private CancellationTokenSource _compareCts = new();
    private string _comparing = "";   // the meeting whose voices are being compared

    /// <summary>
    /// Show who the unnamed speakers may be. A meeting that hasn't been compared with the voices
    /// known by now (an older one, or a person was added since) is compared in the background.
    /// </summary>
    private void ShowSuggestions(Meeting m, string content)
    {
        SuggestionsPanel.Children.Clear();
        var key = SpeakerSuggestions.Key(m);
        if (_comparing != key) _compareCts.Cancel();
        if (SpeakersCheck.IsChecked != true || RememberVoicesCheck.IsChecked != true || IsBeingWorkedOn(m)) return;
        var transcript = NoteFormat.ExistingTranscript(content);
        var voices = _voices.Load();
        if (voices.Count == 0) return;
        foreach (var (label, name) in _suggestions.Open(key, transcript, voices)) AddSuggestion(m, key, label, name);
        if (_comparing != key && !_suggestions.IsChecked(key, voices)) _ = CompareVoicesAsync(m, key, transcript, voices);
    }

    private async Task CompareVoicesAsync(Meeting m, string key, string transcript, List<SavedVoice> voices)
    {
        // Only numbered speakers: a plain "Them" can be several people whose voices were never split.
        var labels = SpeakerLabels.Others(transcript).Where(l => !SpeakerLabels.IsName(l) && char.IsAsciiDigit(l[^1])).ToList();
        if (labels.Count == 0 || IsBusy || !SpeakerModels.Installed(DataFolder)
            || AudioRetention.FindTracks(m.Root, m.AudioBase).System is not { } track) return;
        _compareCts = new();
        var ct = _compareCts.Token;
        _comparing = key;
        var found = false;
        try
        {
            await Task.Delay(700, ct);   // just passing by in the list
            var prints = await NewSpeakerRecognizer().PrintsAsync(track, labels.Select(l => SpeakerLabels.Samples(transcript, l)).ToList(), ct);
            _suggestions.Set(key, SpeakerVoices.Suggest(labels.Zip(prints), voices), voices, relabeled: false);
            found = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { DiagnosticLog.Exception("speakers: compare", ex); }
        finally { if (_comparing == key) _comparing = ""; }
        if (found && _current is { } shown && SpeakerSuggestions.Key(shown) == key && File.Exists(shown.Path))
            ShowSuggestions(shown, File.ReadAllText(shown.Path));
    }

    private void AddSuggestion(Meeting m, string key, string label, string name)
    {
        var text = new TextBlock { Text = $"{label} sounds like {name}. Is it them?", FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var yes = new Wpf.Ui.Controls.Button { Content = "Yes", Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, Margin = new Thickness(8, 0, 0, 0) };
        var no = new Wpf.Ui.Controls.Button { Content = "No", Margin = new Thickness(6, 0, 0, 0) };
        AutomationProperties.SetName(yes, $"{label} is {name}");
        AutomationProperties.SetName(no, $"{label} is not {name}");
        yes.Click += (_, _) =>
        {
            try
            {
                var path = new MeetingStore(m.Root).CurrentPath(m.AudioBase, m.Title);
                MeetingStore.SaveSpeakers(path, new Dictionary<string, string> { [label] = name }, MeetingStore.ReadSpeakerCount(path));
                StatusText.Text = $"{label} is now {name}.";
                ReloadSelectedMeeting();
            }
            catch (Exception ex)
            {
                DiagnosticLog.Exception("speakers: accept", ex);
                StatusText.Text = "Couldn't save the name: " + ex.Message;
            }
        };
        no.Click += (_, _) => { _suggestions.Reject(key, label, name); ReloadSelectedMeeting(); };

        var row = new DockPanel();
        DockPanel.SetDock(no, Dock.Right);
        DockPanel.SetDock(yes, Dock.Right);
        row.Children.Add(no);
        row.Children.Add(yes);
        row.Children.Add(text);
        SuggestionsPanel.Children.Add(new Border
        {
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x1E, 0x3C, 0x78, 0xDC)),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 8), Child = row,
        });
    }

    private (Dictionary<string, string> Names, Dictionary<string, List<string>> Remember, int Count)? ShowSpeakersDialog(
        string transcript, int count, bool canRemember)
    {
        var turns = SpeakerLabels.Turns(transcript);
        var choices = MeetingPeople.Choices(_allMeetings);
        var dlg = new Window
        {
            Title = "Speakers", Width = 560, SizeToContent = SizeToContent.Height, MaxHeight = 640,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, Owner = this,
        };
        var stack = new StackPanel { Margin = new Thickness(16) };
        var rows = new List<(string Label, ComboBox Name, CheckBox Remember)>();
        foreach (var label in SpeakerLabels.Others(transcript))
        {
            var said = turns.Where(t => t.Speaker == label).ToList();
            // The longest thing they say is the easiest to recognize them by.
            var quote = said.MaxBy(t => Math.Min(t.Text.Length, 200))!;
            stack.Children.Add(new TextBlock
            {
                Text = $"{label} · {Math.Max(1, Math.Round(said.Sum(t => t.End - t.Start) / 60)):0} min", FontWeight = FontWeights.SemiBold,
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"[{FormatTime(quote.Start)}] {quote.Text}", FontSize = 12, Opacity = 0.75, MaxHeight = 34,
                TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var name = new ComboBox { IsEditable = true, ItemsSource = choices, Text = SpeakerLabels.IsName(label) ? label : "", Margin = new Thickness(0, 4, 0, 0) };
            AutomationProperties.SetAutomationId(name, "SpeakerName" + rows.Count);
            AutomationProperties.SetName(name, "Name of " + label);
            stack.Children.Add(name);
            var remember = new CheckBox
            {
                Content = "Remember this voice (with their consent)", Margin = new Thickness(0, 4, 0, 0),
                Visibility = canRemember ? Visibility.Visible : Visibility.Collapsed,
            };
            AutomationProperties.SetName(remember, "Remember the voice of " + label);
            stack.Children.Add(remember);
            stack.Children.Add(new Border { Height = 14 });
            rows.Add((label, name, remember));
        }
        stack.Children.Add(new TextBlock { Text = "People besides you", Margin = new Thickness(0, 0, 0, 2) });
        var people = new ComboBox
        {
            ItemsSource = new[] { "Find out" }.Concat(Enumerable.Range(2, 9).Select(n => n.ToString())).ToList(),
            SelectedIndex = count is >= 2 and <= 10 ? count - 1 : 0, Width = 120, HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
        };
        AutomationProperties.SetAutomationId(people, "SpeakerCount");
        stack.Children.Add(people);
        stack.Children.Add(new TextBlock
        {
            Text = "If the voices were split wrongly, say how many people there were and re-generate.",
            FontSize = 11, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0),
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(16, 0, 16, 16),
        };
        var save = new Button { Content = "Save", Width = 80, IsDefault = true };
        save.Click += (_, _) => dlg.DialogResult = true;
        buttons.Children.Add(save);
        buttons.Children.Add(new Button { Content = "Cancel", Width = 80, Margin = new Thickness(8, 0, 0, 0), IsCancel = true });
        var dock = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        dock.Children.Add(buttons);
        dock.Children.Add(new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dlg.Content = dock;
        if (dlg.ShowDialog() != true) return null;

        var typed = rows.Select(r => (r.Label, Name: SpeakerLabels.Clean(r.Name.Text), r.Remember)).Where(r => r.Name.Length > 0).ToList();
        return (typed.ToDictionary(r => r.Label, r => r.Name),
            typed.Where(r => r.Remember.IsChecked == true && canRemember).GroupBy(r => r.Name)
                .ToDictionary(g => g.Key, g => g.Select(r => r.Label).ToList()),
            people.SelectedIndex == 0 ? 0 : people.SelectedIndex + 1);
    }
}

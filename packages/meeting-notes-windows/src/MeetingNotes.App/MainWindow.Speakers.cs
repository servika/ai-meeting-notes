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
            row.Children.Add(VoiceButton("Forget", "Forget the voice of " + voice.Name, () => _voices.Forget(voice.Name)));
            VoicesPanel.Children.Add(row);
        }
        if (voices.Count > 1) VoicesPanel.Children.Add(VoiceButton("Forget all voices", "Forget all voices", () =>
        {
            if (MessageBox.Show($"Forget all {voices.Count} voices?", "Voices", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                _voices.ForgetAll();
        }));
    }

    private Wpf.Ui.Controls.Button VoiceButton(string text, string name, Action action)
    {
        var button = new Wpf.Ui.Controls.Button { Content = text, FontSize = 12, Padding = new Thickness(8, 2, 8, 2) };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception ex) { DiagnosticLog.Exception("voices: forget", ex); SpeakersStatus.Text = "Couldn't change the voices: " + ex.Message; return; }
            ShowSpeakerSettings();
        };
        return button;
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
        foreach (var (name, labels) in labelsByName)
        {
            StatusText.Text = $"Remembering the voice of {name}…";
            try
            {
                var parts = labels.SelectMany(l => SpeakerLabels.Samples(transcript, l)).ToList();
                if (await NewSpeakerRecognizer().PrintAsync(track, parts) is not { } print) { failed.Add(name); continue; }
                if (RememberVoicesCheck.IsChecked != true) return;   // switched off meanwhile
                _voices.Remember(name, print);
                learned.Add(name);
            }
            catch (Exception ex)
            {
                DiagnosticLog.Exception("voices: remember", ex);
                failed.Add(name);
            }
        }
        ShowSpeakerSettings();
        StatusText.Text = (learned.Count > 0 ? $"Voices remembered: {string.Join(", ", learned)}. " : "")
            + (failed.Count > 0 ? $"⚠ Couldn't learn the voice of {string.Join(", ", failed)} - too little clear speech." : "");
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

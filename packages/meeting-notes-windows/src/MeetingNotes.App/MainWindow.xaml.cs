using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MeetingNotes.Audio;
using MeetingNotes.Core;
using Wpf.Ui.Appearance;
using Microsoft.Win32;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Clipboard = System.Windows.Clipboard;
using MessageBox = System.Windows.MessageBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace MeetingNotes.App;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "MeetingNotes", "settings.json");
    private static readonly string AppVersion = BuildInfo.Version;

    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private MeetingRecorder? _recorder;
    private bool _recording;
    private bool _stopping;   // a stop is already in flight; ignore further stop requests
    private bool _processing;
    private string _audioBase = "";
    private string _outBase = "";
    private DateTime _recordStart;
    private string _recordTitle = "";
    private int _personalNoteCount;
    private CancellationTokenSource? _processingCts;
    private List<Meeting> _allMeetings = [];

    // Progress / ETA
    private DateTime _processStart;
    private readonly DispatcherTimer _elapsedTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    // Auto-hides the "Settings saved" confirmation bar.
    private DispatcherTimer? _settingsSavedTimer;

    // Audio player
    private AudioPlayer? _player;
    private bool _sliderDragging;
    private string _currentNoteContent = "";

    // Meeting detection
    private readonly MeetingDetector _detector = new();

    // Auto-stop
    private DispatcherTimer? _autoStopTimer;
    private DateTime _lastSound = DateTime.Now;
    private const float SilenceLevel = 0.02f;
    private bool _limitWarned;   // the "nearing the WAV limit" notice fires once per recording

    // Update checker
    private readonly UpdateChecker _updateChecker = new();

    // System tray
    private System.Windows.Forms.NotifyIcon? _trayIcon;

    public MainWindow()
    {
        InitializeComponent();
        ModelPicker.ItemsSource = ModelDownloader.Available;
        ModelPicker.SelectedItem = "base";
        VersionLabel.Text = $"v{AppVersion}";

        SpeedPicker.ItemsSource = AudioPlayer.Speeds.Select(s =>
            s == (int)s ? $"{(int)s}×" : $"{s:0.#}×").ToArray();
        SpeedPicker.SelectedIndex = 1; // 1×

        _elapsedTimer.Tick += (_, _) => UpdateElapsedEta();

        PopulateMicDevices();
        LoadSettings();
        ShowPrompt();
        ApplyDefaults();
        RefreshMeetings();
        SetupTrayIcon();
        SetupMeetingDetection();

        Loaded += async (_, _) => await CheckForUpdatesAsync();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; ImportAudio(); }
        };
        Closing += (_, _) =>
        {
            _trayIcon?.Dispose();
            _player?.Dispose();
            _detector.Dispose();
        };

        // Auto-stop on sleep/lock
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    // ---- system tray ----

    private void SetupTrayIcon()
    {
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(
                System.Reflection.Assembly.GetExecutingAssembly().Location)
                ?? System.Drawing.SystemIcons.Application,
            Text = "AI Meeting Notes",
            Visible = true,
        };

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open AI Meeting Notes", null, (_, _) => { Show(); Activate(); });
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        var recordItem = new System.Windows.Forms.ToolStripMenuItem("Start Recording");
        recordItem.Click += (_, _) => Dispatcher.Invoke(() =>
        {
            Show(); Activate();
            if (!_recording && !_processing) StartRecording();
        });
        menu.Items.Add(recordItem);
        var noteItem = new System.Windows.Forms.ToolStripMenuItem("Add a Note…");
        noteItem.Click += (_, _) => Dispatcher.Invoke(() =>
        {
            Show(); Activate();
            if (_recording) PersonalNoteBox.Focus();
        });
        menu.Items.Add(noteItem);
        var importItem = new System.Windows.Forms.ToolStripMenuItem("Import Audio…");
        importItem.Click += (_, _) => Dispatcher.Invoke(() => { Show(); Activate(); ImportAudio(); });
        menu.Items.Add(importItem);
        menu.Opening += (_, _) =>
        {
            noteItem.Enabled = _recording;
            importItem.Enabled = !_recording && !_processing;
        };
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => Application.Current.Shutdown());
        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(() => { Show(); Activate(); });
    }

    private void UpdateTrayIcon()
    {
        if (_trayIcon is null) return;
        _trayIcon.Text = _recording ? "● Recording…"
            : _processing ? $"Processing {_lastProgressPercent}%"
            : "AI Meeting Notes - Ready";
    }

    // ---- meeting detection ----

    private void SetupMeetingDetection()
    {
        _detector.IsBusy = () => _recording || _processing;
        _detector.IsEnabled = () => DetectMeetingsCheck.IsChecked == true;
        _detector.MeetingDetected += () => Dispatcher.Invoke(() =>
        {
            DetectedBanner.Visibility = Visibility.Visible;
            ShowToast("Meeting detected", "Another app is using your microphone. Start recording?");
        });
        _detector.Start();
    }

    private void OnDetectedRecordClick(object sender, RoutedEventArgs e)
    {
        _detector.Clear();
        DetectedBanner.Visibility = Visibility.Collapsed;
        if (!_recording && !_processing) StartRecording();
    }

    // ---- auto-stop ----

    private void StartAutoStopWatchdog()
    {
        _lastSound = DateTime.Now;
        _limitWarned = false;
        _autoStopTimer?.Stop();
        _autoStopTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _autoStopTimer.Tick += (_, _) => AutoStopTick();
        _autoStopTimer.Start();
    }

    private void StopAutoStopWatchdog()
    {
        _autoStopTimer?.Stop();
        _autoStopTimer = null;
    }

    private void AutoStopTick()
    {
        if (!_recording || _stopping) return;
        var now = DateTime.Now;
        var recorder = _recorder;

        // Dead devices are not silence. Once nothing is being captured the recording
        // can only grow as an empty file, so stop and keep what we have - regardless
        // of the auto-stop setting, which is about forgotten recordings, not broken
        // ones.
        if (recorder is not null && !recorder.SystemAlive && !recorder.MicAlive)
        {
            AutoStop("audio devices stopped - nothing was being captured");
            return;
        }

        // Size and duration ceilings apply whether or not auto-stop is on: past them
        // a recording corrupts its own WAV (see RecordingLimits), which is not a
        // preference the user gets to switch off.
        if (recorder is not null && CheckRecordingLimits(recorder, now - _recordStart)) return;

        if (AutoStopCheck.IsChecked != true) return;

        if (Math.Max(SystemLevel.Value, MicLevel.Value) > SilenceLevel)
            _lastSound = now;

        if (!int.TryParse(AutoStopMinutesBox.Text, out var mins)) mins = 5;
        if ((now - _lastSound).TotalMinutes >= Math.Max(1, mins))
        {
            // A live mic delivers buffers even in a silent room. If none arrived for
            // a while, this is a device that went quiet, not a meeting that did - say
            // so, because the two need different fixes from the user.
            var stalled = recorder is { MicAlive: true } && recorder.SecondsSinceData > 30;
            AutoStop(stalled
                ? $"no audio from the capture device for {mins} minutes"
                : $"silent for {mins} minutes");
        }
    }

    /// <summary>
    /// Stop (or warn once) when the recording nears the WAV size or duration ceiling.
    /// Returns true when the recording was stopped.
    /// </summary>
    private bool CheckRecordingLimits(MeetingRecorder recorder, TimeSpan elapsed)
    {
        var bytes = recorder.MaxTrackBytes;
        var limit = RecordingLimits.Check(bytes, elapsed);

        if (limit.State == RecordingLimitState.Stop)
        {
            AutoStop($"the recording {limit.Reason} - saved everything up to here");
            return true;
        }

        if (limit.State == RecordingLimitState.Warning && !_limitWarned)
        {
            _limitWarned = true;
            var left = RecordingLimits.SecondsUntilByteLimit(bytes, elapsed);
            var eta = left is { } s
                ? $" It will stop automatically in about {Math.Max(1, Math.Round(s / 60))} min."
                : " It will stop automatically soon.";
            DiagnosticLog.Write($"limits: warning - {limit.Reason}, {bytes / 1_048_576} MB written");
            StatusText.Text = $"⚠ This recording is {limit.Reason}.{eta}";
            ShowToast("Long recording", $"This recording is {limit.Reason}.{eta}");
        }
        return false;
    }

    private async void AutoStop(string reason)
    {
        if (!_recording || _stopping) return;
        DiagnosticLog.Write($"auto-stop: {reason}");
        StatusText.Text = $"Auto-stopped ({reason}). Processing…";
        ShowToast("Recording auto-stopped", reason);
        await StopAndProcessAsync();
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend && _recording && AutoStopCheck.IsChecked == true)
            Dispatcher.Invoke(() => AutoStop("system going to sleep"));
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock && _recording && AutoStopCheck.IsChecked == true)
            Dispatcher.Invoke(() => AutoStop("screen locked"));
    }

    // ---- update checker ----

    private async Task CheckForUpdatesAsync()
    {
        await _updateChecker.CheckIfDueAsync(_http);
        if (_updateChecker.UpdateAvailable)
        {
            UpdateText.Text = $"Version {_updateChecker.LatestVersion} is available.";
            UpdateBanner.Visibility = Visibility.Visible;
        }
    }

    private void OnDismissUpdate(object sender, RoutedEventArgs e)
        => UpdateBanner.Visibility = Visibility.Collapsed;

    private void OnDownloadUpdate(object sender, RoutedEventArgs e)
    {
        if (_updateChecker.ReleaseUrl is { } url)
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
    }

    // ---- toast notifications ----

    private void ShowToast(string title, string message)
    {
        _trayIcon?.ShowBalloonTip(5000, title, message, System.Windows.Forms.ToolTipIcon.Info);
    }

    // ---- browse dialogs ----

    private void PopulateMicDevices()
    {
        var devices = new List<Audio.InputDevice> { new("", "Default microphone") };
        try { devices.AddRange(MeetingRecorder.InputDevices()); } catch { }
        MicPicker.ItemsSource = devices;
        MicPicker.SelectedValue = "";
    }

    private void ApplyDefaults()
    {
        if (string.IsNullOrWhiteSpace(WhisperBox.Text))
            WhisperBox.Text = ModelDownloader.ResolveWhisperCli();
        if (string.IsNullOrWhiteSpace(ModelBox.Text))
        {
            var installed = ModelDownloader.Available.FirstOrDefault(ModelDownloader.IsInstalled);
            if (installed is not null) ModelBox.Text = ModelDownloader.ModelPath(installed);
        }
    }

    private void OnBrowseVault(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Choose your notes folder" };
        if (dlg.ShowDialog() == true) { VaultBox.Text = dlg.FolderName; RefreshMeetings(); }
    }

    private void OnBrowseModel(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Whisper model (*.bin)|*.bin|All files|*.*" };
        if (dlg.ShowDialog() == true) ModelBox.Text = dlg.FileName;
    }

    private void OnBrowseWhisper(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "whisper-cli (*.exe)|*.exe|All files|*.*" };
        if (dlg.ShowDialog() == true) WhisperBox.Text = dlg.FileName;
    }

    // ---- model download ----

    private async void OnDownloadModel(object sender, RoutedEventArgs e)
    {
        if (ModelPicker.SelectedItem is not string model) return;
        if (ModelDownloader.IsInstalled(model))
        {
            ModelBox.Text = ModelDownloader.ModelPath(model);
            StatusText.Text = $"{model} already downloaded.";
            return;
        }
        DownloadButton.IsEnabled = false;
        StatusText.Text = $"Downloading {model}…";
        var progress = new Progress<double>(p => DownloadProgress.Value = p);
        try
        {
            var path = await new ModelDownloader(_http).DownloadAsync(model, progress);
            ModelBox.Text = path;
            ShowLanguageModels(LanguageModels());   // offer the new model there too
            StatusText.Text = $"Downloaded {Path.GetFileName(path)}.";
        }
        catch (Exception ex) { StatusText.Text = "Download failed: " + ex.Message; }
        finally { DownloadButton.IsEnabled = true; DownloadProgress.Value = 0; }
    }

    // ---- recording ----

    private async void OnRecordClick(object sender, RoutedEventArgs e)
    {
        if (!_recording) { StartRecording(); return; }
        await StopAndProcessAsync();
    }

    private void StartRecording()
    {
        if (string.IsNullOrWhiteSpace(VaultBox.Text))
        {
            StatusText.Text = "Choose a notes folder first (Settings → Notes folder).";
            return;
        }

        _detector.Clear();
        DetectedBanner.Visibility = Visibility.Collapsed;
        CaptureLostBanner.Visibility = Visibility.Collapsed;

        var name = "Meeting " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss");
        _recordStart = DateTime.Now;
        _recordTitle = name;
        _audioBase = "recordings/" + name;
        _outBase = Path.Combine(VaultBox.Text, "recordings", name);
        Directory.CreateDirectory(Path.GetDirectoryName(_outBase)!);

        _recorder = new MeetingRecorder();
        _recorder.OnLevel += (sys, mic) => Dispatcher.Invoke(() =>
        {
            SystemLevel.Value = sys;
            MicLevel.Value = mic;
        });
        _recorder.CaptureLost += loss => Dispatcher.Invoke(() => OnCaptureLost(loss));
        try
        {
            var micId = MicPicker.SelectedValue as string;
            _recorder.Start(_outBase, string.IsNullOrEmpty(micId) ? null : micId);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("record: start", ex);
            StatusText.Text = "Couldn't start recording: " + ex.Message;
            _recorder.Dispose();
            _recorder = null;
            return;
        }
        DiagnosticLog.Write($"record: started \"{name}\"");
        _recording = true;
        _stopping = false;
        RecordButton.Content = "■ Stop & Process";
        StatusText.Text = "Recording…";
        _personalNoteCount = 0;
        PersonalNoteBox.Text = "";
        RecordPeopleBox.Text = "";
        PersonalNoteCount.Text = "";
        PersonalNotePanel.Visibility = Visibility.Visible;
        ImportButton.Visibility = Visibility.Collapsed;
        StartAutoStopWatchdog();
        UpdateTrayIcon();
    }

    // A recording track died mid-meeting. The recorder already tried to reconnect it;
    // either way the user finds out now instead of discovering an empty note later.
    private void OnCaptureLost(CaptureLoss loss)
    {
        CaptureLostText.Text = loss.Message;
        CaptureLostBanner.Visibility = Visibility.Visible;
        ShowToast(loss.Recovered ? "Audio device reconnected" : "Audio device lost", loss.Message);
        if (!loss.Recovered && _recording) StatusText.Text = $"⚠ {loss.Track} capture stopped.";
    }

    private void OnDismissCaptureLost(object sender, RoutedEventArgs e) =>
        CaptureLostBanner.Visibility = Visibility.Collapsed;

    private async Task StopAndProcessAsync()
    {
        // Stop can arrive from the button, the tray, the watchdog, sleep and lock at
        // once; without this a second entry would run against a disposed recorder.
        if (_stopping || _recorder is null) return;
        _stopping = true;

        StopAutoStopWatchdog();
        RecordButton.IsEnabled = false;
        SaveRecordingPeople();   // typed but never confirmed with Enter
        PersonalNotePanel.Visibility = Visibility.Collapsed;
        ImportButton.Visibility = Visibility.Visible;
        StatusText.Text = "Stopping…";
        try
        {
            var stage = new Progress<string>(s => StatusText.Text = s);
            var result = await _recorder!.StopAsync(stage);
            _recorder.Dispose();
            _recorder = null;
            _recording = false;
            SystemLevel.Value = MicLevel.Value = 0;
            RecordButton.Content = "● Record";
            UpdateTrayIcon();

            var duration = (int)(DateTime.Now - _recordStart).TotalSeconds;
            var title = _recordTitle;

            await RunPipelineAsync(result.SystemPath, result.MicPath, title, _recordStart,
                _audioBase, duration, result.MicWarning);
        }
        catch (Exception ex)
        {
            // Never let a stop/dispose failure escape onto the async-void caller
            // (process crash) or leave the UI stuck non-recording with a disabled
            // button.
            DiagnosticLog.Exception("record: stop", ex);
            _recorder?.Dispose();
            _recorder = null;
            _recording = false;
            SystemLevel.Value = MicLevel.Value = 0;
            RecordButton.Content = "● Record";
            UpdateTrayIcon();
            StatusText.Text = "Stop failed: " + ex.Message;
        }
        finally
        {
            _stopping = false;
            // Last line of defence for the symptom this fixes: whatever happened
            // above, the user can always record again.
            if (!_processing) RecordButton.IsEnabled = true;
        }
    }

    // ---- personal notes ----

    // Enter adds the line to the meeting's ## My notes, stamped with the meeting
    // clock. Written straight into the note file (created as a stub on the first
    // note), so a crash or forced quit mid-meeting can't lose it.
    private void OnPersonalNoteKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !_recording) return;
        e.Handled = true;
        var text = PersonalNoteBox.Text.Trim();
        if (text.Length == 0) return;
        try
        {
            var path = new MeetingStore(VaultBox.Text).NotePath(_recordTitle);
            var created = !File.Exists(path);
            NoteFormat.AppendPersonalNote(path, text, (DateTime.Now - _recordStart).TotalSeconds,
                RecordingStub);
            _personalNoteCount++;
            PersonalNoteBox.Text = "";
            PersonalNoteCount.Text = _personalNoteCount == 1 ? "1 note added" : $"{_personalNoteCount} notes added";
            if (created) { RefreshMeetings(); SelectMeetingByTitle(_recordTitle); }
            else if (SelectedMeeting()?.Path == path) ReloadSelectedMeeting();
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("notes: append", ex);
            StatusText.Text = "Couldn't save the note: " + ex.Message;
        }
    }

    // The note for the meeting being recorded, before the pipeline writes it.
    private string RecordingStub() => NoteFormat.BuildNote(
        _recordTitle, _recordStart.ToString("yyyy-MM-dd HH-mm-ss"), _audioBase, 0, 0, "",
        "_Recording in progress…_", AppVersion);

    // ---- participants ----

    private void OnRecordPeopleKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        SaveRecordingPeople();
    }

    private void OnRecordPeopleLostFocus(object sender, RoutedEventArgs e) => SaveRecordingPeople();

    // Participants typed while recording go straight into the note's people:
    // (creating the note if no personal note has yet), so the pipeline picks them
    // up for whisper's prompt and the summary.
    private void SaveRecordingPeople()
    {
        if (!_recording || string.IsNullOrWhiteSpace(VaultBox.Text)) return;
        var people = NoteFormat.ParsePeopleInput(RecordPeopleBox.Text);
        try
        {
            var path = new MeetingStore(VaultBox.Text).NotePath(_recordTitle);
            var created = !File.Exists(path);
            if (created && people.Count == 0) return;
            if (created) File.WriteAllText(path, RecordingStub());
            MeetingStore.SavePeople(path, people);
            RecordPeopleBox.Text = string.Join(", ", people);
            if (created) { RefreshMeetings(); SelectMeetingByTitle(_recordTitle); }
            else if (SelectedMeeting()?.Path == path) ReloadSelectedMeeting();
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("people: save", ex);
            StatusText.Text = "Couldn't save participants: " + ex.Message;
        }
    }

    private void OnPeopleKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        OnSavePeople(sender, e);
    }

    private void OnSavePeople(object sender, RoutedEventArgs e)
    {
        if (SelectedMeeting() is not { } m) return;
        try
        {
            var people = NoteFormat.ParsePeopleInput(PeopleBox.Text);
            StatusText.Text = MeetingStore.SavePeople(m.Path, people) ? "Participants saved." : "No changes.";
            if (_recording && m.Title == _recordTitle) RecordPeopleBox.Text = string.Join(", ", people);
            ReloadSelectedMeeting();
        }
        catch (Exception ex) { StatusText.Text = "Couldn't save participants: " + ex.Message; }
    }

    private void OnSaveMyNotes(object sender, RoutedEventArgs e)
    {
        if (SelectedMeeting() is not { } m) return;
        try
        {
            StatusText.Text = MeetingStore.SavePersonalNotes(m.Path, MyNotesBox.Text)
                ? "My notes saved." : "No changes.";
            ReloadSelectedMeeting();
        }
        catch (Exception ex) { StatusText.Text = "Couldn't save notes: " + ex.Message; }
    }

    private void ReloadSelectedMeeting() => OnMeetingSelected(MeetingList, null!);

    // ---- pipeline (shared by record + re-generate) ----

    private int _lastProgressPercent;

    private async Task RunPipelineAsync(
        string systemWav, string micWav, string title, DateTime date,
        string audioBase, int duration, string? micWarning = null)
    {
        _processing = true;
        _processingCts = new CancellationTokenSource();
        _processStart = DateTime.Now;
        _lastProgressPercent = 0;
        SetProcessingUI(true);
        _elapsedTimer.Start();
        UpdateTrayIcon();

        DiagnosticLog.Write($"pipeline: start \"{title}\", {duration}s, "
            + $"system={Path.GetFileName(systemWav)} mic={Path.GetFileName(micWav)}");

        var lastLoggedStatus = "";
        var progress = new Progress<PipelineProgress>(p =>
        {
            if (p.Status != lastLoggedStatus)
            {
                lastLoggedStatus = p.Status;
                DiagnosticLog.Write($"pipeline: {(int)(p.Fraction * 100)}% {p.Status}");
            }
            _lastProgressPercent = (int)(p.Fraction * 100);
            ProcessingProgress.Value = _lastProgressPercent;
            ProgressPercent.Text = $"{_lastProgressPercent}%";
            StatusText.Text = p.Status;
            UpdateTrayIcon();
        });

        try
        {
            var store = new MeetingStore(VaultBox.Text);
            var pipeline = new MeetingPipeline(
                new WhisperTranscriber(WhisperBox.Text,
                    (src, dst) => AudioImporter.ConvertToWhisperWav(src, dst),
                    ModelDownloader.ResolveVadModel()),
                new Summarizer(_http),
                store);
            StashPrompt();
            var language = MeetingLanguages.Code(LanguageBox.Text);
            var opts = new PipelineOptions
            {
                Transcribe = TranscribeCheck.IsChecked == true,
                Summarize = SummarizeCheck.IsChecked == true,
                Language = language,
                WhisperModelPath = MeetingLanguages.ModelFor(language, ModelBox.Text, LanguageModels()),
                SummaryPrompt = SummaryPrompts.Resolve(ActiveSummaryModel, _promptOverrides, language),
                VocabularyHint = VocabularyBox.Text,
                Engine = BuildEngine(),
                AppVersion = AppVersion,
                AudioRetention = AudioRetentionBox.SelectedIndex switch
                {
                    1 => "compressed",
                    2 => "delete",
                    _ => "original",
                },
            };

            var ct = _processingCts.Token;
            var result = await Task.Run(() => pipeline.ProcessAsync(
                systemWav, micWav, title, date, audioBase, duration, 0, opts, ct, progress), ct);

            // Audio retention: compress or delete after successful transcription,
            // then rewrite the note's audio embeds to match - the pipeline wrote the
            // note with .wav links before the final extension was known.
            if (opts.Transcribe && opts.AudioRetention != "original")
            {
                StatusText.Text = "Optimizing audio…";
                await Task.Run(() =>
                {
                    var newExt = AudioCompressor.ApplyRetention(systemWav, micWav, opts.AudioRetention);
                    AudioRetention.RewriteNote(result.NotePath, audioBase, newExt);
                });
            }

            var msg = "Done.";
            if (result.SummaryWarning is not null) msg = "⚠ " + result.SummaryWarning;
            else if (opts.AudioRetention == "compressed") msg += " Audio compressed.";
            else if (opts.AudioRetention == "delete") msg += " Audio removed.";
            if (micWarning is not null) msg += "  ⚠ " + micWarning;
            DiagnosticLog.Write($"pipeline: done → {result.NotePath}"
                + (result.SummaryWarning is null ? "" : $" ({result.SummaryWarning})"));
            StatusText.Text = msg;
            ShowToast("Meeting processed", title);
            RefreshMeetings();
            SelectMeetingByTitle(title);
        }
        catch (OperationCanceledException)
        {
            DiagnosticLog.Write("pipeline: cancelled by user");
            StatusText.Text = "Cancelled.";
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("pipeline", ex);
            StatusText.Text = "Processing failed: " + ex.Message;
        }
        finally
        {
            _processing = false;
            _processingCts?.Dispose();
            _processingCts = null;
            SetProcessingUI(false);
            _elapsedTimer.Stop();
            UpdateTrayIcon();
        }
    }

    private void SetProcessingUI(bool active)
    {
        RecordButton.IsEnabled = !active;
        ImportButton.IsEnabled = !active;
        ProgressPanel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (active)
        {
            // Re-arm the Stop button for every run - OnCancelClick disables it, and
            // without this it would stay greyed out on the second and later runs.
            CancelButton.IsEnabled = true;
            ProcessingProgress.Value = 0;
            ProgressPercent.Text = "0%";
            ProgressElapsed.Text = "0s";
            ProgressEta.Text = "";
            StatusText.Text = "Processing…";
        }
    }

    private void UpdateElapsedEta()
    {
        var elapsed = DateTime.Now - _processStart;
        ProgressElapsed.Text = FormatTime(elapsed.TotalSeconds);

        if (_lastProgressPercent > 5 && _lastProgressPercent < 99)
        {
            var rate = _lastProgressPercent / elapsed.TotalSeconds;
            var remaining = (100 - _lastProgressPercent) / Math.Max(rate, 0.001);
            ProgressEta.Text = remaining > 2 ? $"~{FormatTime(remaining)} left" : "finishing…";
        }
    }

    private static string FormatTime(double seconds)
    {
        var s = Math.Max(0, (int)seconds);
        return s >= 3600 ? $"{s / 3600}:{(s % 3600) / 60:D2}:{s % 60:D2}"
            : s >= 60 ? $"{s / 60}:{s % 60:D2}"
            : $"{s}s";
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _processingCts?.Cancel();
        CancelButton.IsEnabled = false;
        StatusText.Text = "Cancelling…";
    }

    // ---- import an existing audio file ----

    private void OnImportClick(object sender, RoutedEventArgs e) => ImportAudio();

    // An imported file becomes an ordinary meeting: copied (converted) into the
    // vault as its single track, a note in the list at once, then the usual
    // pipeline. The original file is only read.
    private async void ImportAudio()
    {
        if (_recording || _processing) return;
        if (string.IsNullOrWhiteSpace(VaultBox.Text))
        {
            StatusText.Text = "Choose a notes folder first (Settings → Notes folder).";
            return;
        }
        var pick = new OpenFileDialog { Title = "Import audio", Filter = AudioImport.DialogFilter };
        if (pick.ShowDialog(this) != true) return;
        var source = pick.FileName;
        if (ShowImportForm(source) is not { } form) return;

        var plan = AudioImport.Plan(VaultBox.Text, form.Title, form.Date);
        _processing = true;
        SetProcessingUI(true);
        StatusText.Text = $"Importing {Path.GetFileName(source)}…";
        int duration;
        try
        {
            File.WriteAllText(plan.NotePath, AudioImport.PlaceholderNote(
                plan, form.Date, form.People, Path.GetFileName(source), AppVersion));
            RefreshMeetings();
            SelectMeetingByTitle(plan.Title);
            StatusText.Text = "Converting audio…";
            duration = await Task.Run(() => AudioImporter.ConvertToWhisperWav(source, plan.SystemTrack));
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("import: convert", ex);
            try { if (File.Exists(plan.NotePath)) File.Delete(plan.NotePath); } catch { }
            StatusText.Text = $"Couldn't read {Path.GetFileName(source)} - is it an MP3, M4A, WAV, AAC or FLAC audio file?";
            RefreshMeetings();
            return;
        }
        finally
        {
            _processing = false;
            SetProcessingUI(false);
        }

        DiagnosticLog.Write($"import: \"{Path.GetFileName(source)}\" → \"{plan.Title}\", {duration}s");
        await RunPipelineAsync(plan.SystemTrack, plan.MicTrack, plan.Title, form.Date, plan.AudioBase, duration);
    }

    private sealed record ImportForm(string Title, DateTime Date, List<string> People);

    // The short form before an import: everything pre-filled from the file, all
    // editable. The language is the same one the Record panel uses.
    private ImportForm? ShowImportForm(string file)
    {
        var created = File.GetCreationTime(file);
        var dlg = new Window
        {
            Title = "Import audio", Width = 440, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            Owner = this,
        };
        var stack = new StackPanel { Margin = new Thickness(16) };
        void Label(string text) => stack.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 8, 0, 2) });

        stack.Children.Add(new TextBlock { Text = Path.GetFileName(file), FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis });
        Label("Title");
        var title = new TextBox { Text = Path.GetFileNameWithoutExtension(file) };
        stack.Children.Add(title);

        Label("Date and time");
        var dateRow = new DockPanel();
        var time = new TextBox { Text = created.ToString("HH:mm"), Width = 70, Margin = new Thickness(6, 0, 0, 0) };
        DockPanel.SetDock(time, Dock.Right);
        dateRow.Children.Add(time);
        var date = new DatePicker { SelectedDate = created.Date };
        dateRow.Children.Add(date);
        stack.Children.Add(dateRow);

        Label("Language");
        var language = new ComboBox { IsEditable = true };
        foreach (var item in LanguageBox.Items.OfType<ComboBoxItem>()) language.Items.Add(item.Content);
        language.Text = LanguageBox.Text;
        stack.Children.Add(language);

        Label("Participants (comma-separated, optional)");
        var people = new TextBox();
        stack.Children.Add(people);

        stack.Children.Add(new TextBlock
        {
            Text = "The file is copied into your notes folder and processed like a recording; the original stays where it is. "
                + "One mixed track has no You / Them split, so lines are labeled Speaker.",
            TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 10, 0, 0), Opacity = 0.75,
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0),
        };
        var ok = new Button { Content = "Import", Width = 90, IsDefault = true };
        var cancel = new Button { Content = "Cancel", Width = 90, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        ok.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(title.Text)) { title.Focus(); return; }
            if (!TimeSpan.TryParseExact(time.Text.Trim(), [@"h\:mm", @"hh\:mm"],
                    System.Globalization.CultureInfo.InvariantCulture, out _))
            {
                time.Focus(); time.SelectAll(); return;
            }
            dlg.DialogResult = true;
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        stack.Children.Add(buttons);
        dlg.Content = stack;
        title.SelectAll();
        title.Focus();
        if (dlg.ShowDialog() != true) return null;

        var t = TimeSpan.ParseExact(time.Text.Trim(), [@"h\:mm", @"hh\:mm"], System.Globalization.CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(language.Text)) LanguageBox.Text = language.Text;
        return new ImportForm(title.Text.Trim(), (date.SelectedDate ?? created.Date).Date + t,
            NoteFormat.ParsePeopleInput(people.Text));
    }

    // ---- re-generate ----

    private async void OnRegenerate(object sender, RoutedEventArgs e)
    {
        if (_processing) { StatusText.Text = "Already processing."; return; }
        if (SelectedMeeting() is not { } m) return;

        var content = File.Exists(m.Path) ? File.ReadAllText(m.Path) : "";
        var audioBase = NoteFormat.FrontmatterValue("audio", content) ?? $"recordings/{m.Title}";
        var dir = Path.GetDirectoryName(m.Path)!;

        var (systemPath, micPath) = FindAudioTracks(dir, audioBase);
        if (systemPath is null && micPath is null)
        {
            StatusText.Text = "No audio tracks found - cannot re-generate.";
            return;
        }

        StatusText.Text = $"Re-generating {m.Title}…";
        await RunPipelineAsync(systemPath ?? "", micPath ?? "", m.Title, m.Date, audioBase, m.DurationSeconds);
    }

    // ---- trim recording ----

    // ---- compress ----

    // Shrink an existing meeting's tracks without re-transcribing.
    private async void OnCompressAudio(object sender, RoutedEventArgs e)
    {
        if (_processing) { StatusText.Text = "Already processing."; return; }
        if (SelectedMeeting() is not { } m || !File.Exists(m.Path)) return;

        var audioBase = NoteFormat.FrontmatterValue("audio", File.ReadAllText(m.Path)) ?? $"recordings/{m.Title}";
        var (system, mic) = FindAudioTracks(Path.GetDirectoryName(m.Path)!, audioBase);
        if (!new[] { system, mic }.Any(t => t is not null && AudioRetention.IsWav(t)))
        {
            StatusText.Text = "Nothing to compress - no uncompressed audio.";
            return;
        }

        _processing = true;
        SetProcessingUI(true);
        _player?.Unload();   // it holds the files open
        StatusText.Text = "Compressing audio…";
        try
        {
            var ext = await Task.Run(() =>
            {
                var kept = AudioCompressor.ApplyRetention(system ?? "", mic ?? "", "compressed");
                AudioRetention.RewriteNote(m.Path, audioBase, kept);
                return kept;
            });
            StatusText.Text = ext == "m4a" ? "Audio compressed." : "Couldn't compress the audio - the original was kept.";
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("compress", ex);
            StatusText.Text = "Couldn't compress the audio: " + ex.Message;
        }
        finally
        {
            _processing = false;
            SetProcessingUI(false);
            ReloadSelectedMeeting();
        }
    }

    private async void OnTrimRecording(object sender, RoutedEventArgs e)
    {
        if (_processing) { StatusText.Text = "Already processing."; return; }
        if (SelectedMeeting() is not { } m) return;

        var content = File.Exists(m.Path) ? File.ReadAllText(m.Path) : "";
        var audioBase = NoteFormat.FrontmatterValue("audio", content) ?? $"recordings/{m.Title}";
        var dir = Path.GetDirectoryName(m.Path)!;
        var (systemPath, micPath) = FindAudioTracks(dir, audioBase);

        if (systemPath is null && micPath is null)
        {
            StatusText.Text = "No audio tracks to trim.";
            return;
        }

        var currentDur = m.DurationSeconds > 0 ? m.DurationSeconds
            : (int)(systemPath is not null ? AudioTrimmer.GetDurationSeconds(systemPath) : 0);
        if (currentDur <= 0) { StatusText.Text = "Cannot determine recording duration."; return; }

        // Don't let the detail-pane player and the trim preview play at once.
        _player?.Pause();
        PlayerPlayPause.Content = "▶";

        var tracks = new List<string>();
        if (systemPath is not null) tracks.Add(systemPath);
        if (micPath is not null) tracks.Add(micPath);

        var win = new TrimWindow(tracks, currentDur) { Owner = this };
        if (win.ShowDialog() != true) return;

        var startSeconds = win.StartSeconds;
        var endSeconds = win.EndSeconds;
        var keepSeconds = (int)Math.Round(endSeconds - startSeconds);
        if (keepSeconds <= 0) return;

        _player?.Unload();   // it holds the files open
        StatusText.Text = $"Trimming to {FormatTime(keepSeconds)}…";
        var ok = true;
        await Task.Run(() =>
        {
            if (systemPath is not null && !CompressedTrimmer.Trim(systemPath, startSeconds, endSeconds)) ok = false;
            if (micPath is not null && !CompressedTrimmer.Trim(micPath, startSeconds, endSeconds)) ok = false;
        });

        if (!ok) { ReloadSelectedMeeting(); StatusText.Text = "Trim failed - the recording couldn't be read or replaced."; return; }

        AudioTrimmer.UpdateFrontmatterDuration(m.Path, keepSeconds);
        StatusText.Text = "Trimmed. Re-generating transcript…";

        var reloadedContent = File.Exists(m.Path) ? File.ReadAllText(m.Path) : "";
        var reAudioBase = NoteFormat.FrontmatterValue("audio", reloadedContent) ?? audioBase;
        await RunPipelineAsync(systemPath ?? "", micPath ?? "", m.Title, m.Date, reAudioBase, keepSeconds);
    }

    /// <summary>Find audio tracks (system + mic) for a meeting, trying WAV then M4A.</summary>
    private static (string? system, string? mic) FindAudioTracks(string dir, string audioBase) =>
        AudioRetention.FindTracks(dir, audioBase);

    // ---- rename ----

    private void OnRename(object sender, RoutedEventArgs e)
    {
        if (SelectedMeeting() is not { } m) return;
        var newName = ShowInputDialog("Rename meeting", "New name:", m.Title);
        if (newName is null || newName.Trim() == m.Title) return;

        var store = new MeetingStore(VaultBox.Text);
        var newPath = store.Rename(m, newName.Trim());
        if (newPath is null) { StatusText.Text = "Rename failed (name conflict or invalid)."; return; }
        StatusText.Text = $"Renamed to {Path.GetFileNameWithoutExtension(newPath)}.";
        RefreshMeetings();
    }

    private static string? ShowInputDialog(string title, string prompt, string defaultValue)
    {
        var dlg = new Window
        {
            Title = title, Width = 400, Height = 180,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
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
        var result = MessageBox.Show($"Delete \"{m.Title}\" and its audio tracks?",
            "Delete meeting", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes) return;

        _player?.Unload();
        new MeetingStore(VaultBox.Text).Delete(m);
        ClearDetail();
        StatusText.Text = "Deleted.";
        RefreshMeetings();
    }

    // ---- copy ----

    private void OnCopyNote(object sender, RoutedEventArgs e)
    {
        var text = DetailTabs.SelectedIndex switch
        {
            0 => SummaryBox.Text,
            1 => TranscriptBox.Text,
            3 => MyNotesBox.Text,
            _ => DetailBox.Text,
        };
        if (string.IsNullOrEmpty(text)) return;
        Clipboard.SetText(text);
        StatusText.Text = DetailTabs.SelectedIndex switch
        {
            0 => "Summary copied.",
            1 => "Transcript copied.",
            3 => "My notes copied.",
            _ => "Markdown copied.",
        };
    }

    // ---- search ----

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplySearchFilter();

    private void ApplySearchFilter()
    {
        var query = SearchBox.Text.Trim();
        if (string.IsNullOrEmpty(query))
        {
            MeetingList.ItemsSource = _allMeetings;
            return;
        }
        MeetingList.ItemsSource = _allMeetings
            .Where(m => m.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (File.Exists(m.Path) && File.ReadAllText(m.Path)
                    .Contains(query, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    // ---- meetings list ----

    private SummaryEngine? BuildEngine() => (EngineBox.SelectedItem as ComboBoxItem)?.Content switch
    {
        "Ollama" => new SummaryEngine.Ollama(OllamaUrlBox.Text, OllamaModelBox.Text),
        "Claude" => new SummaryEngine.Claude(ClaudeKeyBox.Password, ClaudeModelBox.Text),
        _ => null,
    };

    private void RefreshMeetings()
    {
        if (string.IsNullOrWhiteSpace(VaultBox.Text)) return;
        _allMeetings = new MeetingStore(VaultBox.Text).List();
        ApplySearchFilter();
    }

    private void SelectMeetingByTitle(string title)
    {
        var list = MeetingList.ItemsSource as IEnumerable<Meeting>;
        var match = list?.FirstOrDefault(m => m.Title == title);
        if (match is not null) MeetingList.SelectedItem = match;
    }

    private Meeting? SelectedMeeting() => MeetingList.SelectedItem as Meeting;

    private void OnMeetingSelected(object sender, SelectionChangedEventArgs e)
    {
        if (MeetingList.SelectedItem is Meeting m && File.Exists(m.Path))
        {
            _currentNoteContent = File.ReadAllText(m.Path);
            DetailContent.Visibility = Visibility.Visible;
            DetailEmpty.Visibility = Visibility.Collapsed;
            DetailTitle.Text = m.Title;
            DetailBox.Text = _currentNoteContent;
            SummaryBox.Text = NoteFormat.ExtractSummary(_currentNoteContent);
            TranscriptBox.Text = NoteFormat.ExtractTranscript(_currentNoteContent);
            MyNotesBox.Text = NoteFormat.ExistingPersonalNotes(_currentNoteContent);
            PeopleBox.Text = string.Join(", ", NoteFormat.People(_currentNoteContent));

            // Duration
            DurationLabel.Text = m.DurationSeconds > 0 ? $"Duration: {FormatTime(m.DurationSeconds)}" : "";

            // Outdated version banner
            if (!string.IsNullOrEmpty(m.AppVersion) && m.AppVersion != AppVersion
                && UpdateChecker.IsNewer(AppVersion, m.AppVersion))
            {
                OutdatedText.Text = $"Generated with v{m.AppVersion}. Current app (v{AppVersion}) " +
                    "has improved summary quality. Re-generate to refresh.";
                OutdatedBanner.Visibility = Visibility.Visible;
            }
            else
            {
                OutdatedBanner.Visibility = Visibility.Collapsed;
            }

            LoadAudioPlayer(m);
        }
        else
        {
            ClearDetail();
        }
    }

    private void ClearDetail()
    {
        _currentNoteContent = "";
        DetailBox.Text = "";
        SummaryBox.Text = "";
        TranscriptBox.Text = "";
        MyNotesBox.Text = "";
        PeopleBox.Text = "";
        DurationLabel.Text = "";
        DetailTitle.Text = "";
        DetailContent.Visibility = Visibility.Collapsed;
        DetailEmpty.Visibility = Visibility.Visible;
        OutdatedBanner.Visibility = Visibility.Collapsed;
        _player?.Unload();
        PlayerPanel.Visibility = Visibility.Collapsed;
    }

    private void OnDetailTabChanged(object sender, SelectionChangedEventArgs e) { }

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        _settingsSavedTimer?.Stop();
        _settingsSavedTimer = null;
        SettingsSavedBar.IsOpen = false;
        SettingsOverlay.Visibility = Visibility.Visible;
    }

    private void OnCloseSettings(object sender, RoutedEventArgs e) =>
        SettingsOverlay.Visibility = Visibility.Collapsed;

    // ---- audio player ----

    private void LoadAudioPlayer(Meeting m)
    {
        _player?.Unload();

        var content = _currentNoteContent;
        var audioBase = NoteFormat.FrontmatterValue("audio", content) ?? $"recordings/{m.Title}";
        var dir = Path.GetDirectoryName(m.Path)!;
        var (sysPath, micPath) = FindAudioTracks(dir, audioBase);

        var tracks = new List<string>();
        if (sysPath is not null) tracks.Add(sysPath);
        if (micPath is not null) tracks.Add(micPath);

        CompressButton.Visibility = tracks.Any(AudioRetention.IsWav) ? Visibility.Visible : Visibility.Collapsed;

        if (tracks.Count == 0)
        {
            PlayerPanel.Visibility = Visibility.Collapsed;
            return;
        }

        _player = new AudioPlayer();
        _player.PositionChanged += () => Dispatcher.Invoke(() =>
        {
            if (!_sliderDragging && _player.IsReady)
            {
                PlayerSlider.Maximum = _player.Duration;
                PlayerSlider.Value = _player.CurrentTime;
                PlayerTime.Text = FormatTime(_player.CurrentTime);
            }
        });
        _player.PlaybackStopped += () => Dispatcher.Invoke(() =>
            PlayerPlayPause.Content = "▶");

        _player.Load(tracks.ToArray());
        if (_player.IsReady)
        {
            PlayerPanel.Visibility = Visibility.Visible;
            PlayerSlider.Maximum = _player.Duration;
            PlayerDuration.Text = FormatTime(_player.Duration);
            PlayerTime.Text = FormatTime(0);
            PlayerPlayPause.Content = "▶";
        }
        else
        {
            PlayerPanel.Visibility = Visibility.Collapsed;
        }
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

    // ---- links ----

    private void OnOpenLink(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }

    // ---- theme ----

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
        => ApplyTheme(ThemeBox.SelectedIndex);

    private static void ApplyTheme(int index)
    {
        var theme = index switch
        {
            1 => ApplicationTheme.Light,
            2 => ApplicationTheme.Dark,
            _ => GetSystemTheme(),
        };
        ApplicationThemeManager.Apply(theme);
    }

    private static ApplicationTheme GetSystemTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            if (val is int i) return i == 0 ? ApplicationTheme.Dark : ApplicationTheme.Light;
        }
        catch { }
        return ApplicationTheme.Dark;
    }

    // ---- settings persistence ----

    private sealed record Settings(
        string Vault = "", string Model = "", string Whisper = "", string Language = "auto",
        int Engine = 0, string OllamaUrl = "http://localhost:11434", string OllamaModel = "qwen2.5:7b",
        string ClaudeModel = "claude-opus-4-8", string MicDeviceId = "", int Theme = 0,
        int AudioRetention = 0, bool AutoStop = true, int AutoStopMinutes = 5,
        bool DetectMeetings = true, string CustomPrompt = "", bool DiagnosticLog = false,
        string VocabularyHint = "", Dictionary<string, string>? ModelByLanguage = null,
        Dictionary<string, string>? PromptOverrides = null);

    private void OnSaveSettings(object sender, RoutedEventArgs e)
    {
        StashPrompt();
        var s = new Settings(
            VaultBox.Text, ModelBox.Text, WhisperBox.Text, LanguageBox.Text,
            EngineBox.SelectedIndex, OllamaUrlBox.Text, OllamaModelBox.Text, ClaudeModelBox.Text,
            (MicPicker.SelectedValue as string) ?? "", ThemeBox.SelectedIndex,
            AudioRetentionBox.SelectedIndex, AutoStopCheck.IsChecked == true,
            int.TryParse(AutoStopMinutesBox.Text, out var m) ? m : 5,
            DetectMeetingsCheck.IsChecked == true, "",
            DiagnosticLogCheck.IsChecked == true, VocabularyBox.Text, LanguageModels(), _promptOverrides);
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(s));
        StatusText.Text = "Settings saved.";
        ShowSettingsSaved();
        RefreshMeetings();
    }

    // Green in-pane confirmation that auto-fades after a few seconds, so a save is
    // visible without hunting for the small status line by the level meters.
    private void ShowSettingsSaved()
    {
        SettingsSavedBar.IsOpen = true;
        _settingsSavedTimer?.Stop();
        _settingsSavedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _settingsSavedTimer.Tick += (_, _) =>
        {
            _settingsSavedTimer?.Stop();
            _settingsSavedTimer = null;
            SettingsSavedBar.IsOpen = false;
        };
        _settingsSavedTimer.Start();
    }

    private void LoadSettings()
    {
        if (!File.Exists(SettingsPath)) return;
        var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath));
        if (s is null) return;
        VaultBox.Text = s.Vault;
        ModelBox.Text = s.Model;
        WhisperBox.Text = s.Whisper;
        LanguageBox.Text = s.Language;
        EngineBox.SelectedIndex = s.Engine;
        OllamaUrlBox.Text = s.OllamaUrl;
        OllamaModelBox.Text = s.OllamaModel;
        ClaudeModelBox.Text = s.ClaudeModel;
        MicPicker.SelectedValue = s.MicDeviceId;
        if (MicPicker.SelectedValue is null) MicPicker.SelectedValue = "";
        ThemeBox.SelectedIndex = s.Theme;
        ApplyTheme(s.Theme);
        AudioRetentionBox.SelectedIndex = s.AudioRetention;
        AutoStopCheck.IsChecked = s.AutoStop;
        AutoStopMinutesBox.Text = s.AutoStopMinutes.ToString();
        DetectMeetingsCheck.IsChecked = s.DetectMeetings;
        _promptOverrides = s.PromptOverrides ?? [];
        // Before 0.11 there was one prompt for every model: it stays with the model in use.
        if (s.PromptOverrides is null && !string.IsNullOrWhiteSpace(s.CustomPrompt))
            _promptOverrides[ActiveSummaryModel] = s.CustomPrompt;
        ShowPrompt();
        ShowLanguageModels(s.ModelByLanguage ?? []);
        VocabularyBox.Text = s.VocabularyHint ?? "";
        DiagnosticLogCheck.IsChecked = s.DiagnosticLog;
        ApplyDiagnosticLogSetting();
    }

    // ---- summary prompt, one per model ----

    private Dictionary<string, string> _promptOverrides = [];
    private string _promptModel = "";   // whose prompt PromptBox is showing

    private string ActiveSummaryModel =>
        (EngineBox.SelectedIndex == 2 ? ClaudeModelBox.Text : OllamaModelBox.Text).Trim();

    private void OnSummaryModelChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || ActiveSummaryModel == _promptModel) return;
        StashPrompt();
        ShowPrompt();
    }

    private void StashPrompt()
    {
        if (string.IsNullOrWhiteSpace(PromptBox.Text)) _promptOverrides.Remove(_promptModel);
        else _promptOverrides[_promptModel] = PromptBox.Text;
    }

    private void ShowPrompt()
    {
        _promptModel = ActiveSummaryModel;
        PromptBox.Text = _promptOverrides.GetValueOrDefault(_promptModel, "");
        PromptLabel.Text = _promptModel.Length == 0 ? "Summary prompt" : $"Summary prompt for {_promptModel}";
    }

    // ---- whisper model per language ----

    private sealed record ModelChoice(string Name, string Path);

    private void OnAddLanguageModel(object sender, RoutedEventArgs e)
    {
        var used = LanguageModels();
        var next = MeetingLanguages.All.Select(l => l.Code).OrderBy(c => c == "uk" ? 0 : 1)
            .FirstOrDefault(c => !used.ContainsKey(c));
        if (next is not null) AddLanguageModelRow(next, ModelBox.Text);
    }

    private void ShowLanguageModels(Dictionary<string, string> models)
    {
        LanguageModelsPanel.Children.Clear();
        foreach (var (code, path) in models) AddLanguageModelRow(code, path);
    }

    private void AddLanguageModelRow(string code, string modelPath)
    {
        var models = ModelDownloader.Available.Where(ModelDownloader.IsInstalled)
            .Select(m => new ModelChoice(m, ModelDownloader.ModelPath(m))).ToList();
        if (modelPath.Length > 0 && models.All(m => m.Path != modelPath))
            models.Insert(0, new ModelChoice(
                ModelDownloader.DisplayName(modelPath) + (File.Exists(modelPath) ? "" : " (missing)"), modelPath));

        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var language = new ComboBox
        {
            ItemsSource = MeetingLanguages.All.Select(l => l.Name).ToList(),
            SelectedItem = MeetingLanguages.Name(code), Width = 130,
        };
        var remove = new Button { Content = "✕", Margin = new Thickness(6, 0, 0, 0), ToolTip = "Remove" };
        remove.Click += (_, _) => LanguageModelsPanel.Children.Remove(row);
        var model = new ComboBox
        {
            ItemsSource = models, DisplayMemberPath = nameof(ModelChoice.Name),
            SelectedValuePath = nameof(ModelChoice.Path), SelectedValue = modelPath,
            Margin = new Thickness(6, 0, 0, 0),
        };
        DockPanel.SetDock(language, Dock.Left);
        DockPanel.SetDock(remove, Dock.Right);
        row.Children.Add(language);
        row.Children.Add(remove);
        row.Children.Add(model);
        LanguageModelsPanel.Children.Add(row);
    }

    /// <summary>What the rows say now: language code → model path.</summary>
    private Dictionary<string, string> LanguageModels()
    {
        var result = new Dictionary<string, string>();
        foreach (var row in LanguageModelsPanel.Children.OfType<DockPanel>())
        {
            var boxes = row.Children.OfType<ComboBox>().ToList();
            if (boxes[0].SelectedItem is string name && boxes[1].SelectedValue is string path && path.Length > 0)
                result[MeetingLanguages.Code(name)] = path;
        }
        return result;
    }

    // ---- diagnostic log ----

    private void ApplyDiagnosticLogSetting()
    {
        var on = DiagnosticLogCheck.IsChecked == true;
        var wasOn = DiagnosticLog.Enabled;
        DiagnosticLog.Enabled = on;
        // Every switch-on starts a self-describing block, so a log the user sends
        // over says which build and which Windows produced it.
        if (on && !wasOn) DiagnosticLog.WriteSessionHeader(AppVersion);
    }

    private void OnDiagnosticLogToggled(object sender, RoutedEventArgs e)
        => ApplyDiagnosticLogSetting();

    private void OnOpenLogFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(DiagnosticLog.Folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                DiagnosticLog.Folder) { UseShellExecute = true });
        }
        catch (Exception ex) { StatusText.Text = "Couldn't open the log folder: " + ex.Message; }
    }

    private void OnClearLog(object sender, RoutedEventArgs e)
    {
        DiagnosticLog.Clear();
        StatusText.Text = "Diagnostic log cleared.";
    }
}

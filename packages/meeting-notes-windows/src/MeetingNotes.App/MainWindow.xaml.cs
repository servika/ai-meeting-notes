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
    // Together and in this order: static fields in different files of a class have no set order.
    private static readonly string DataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MeetingNotes");
    private static readonly string SettingsPath = Path.Combine(DataFolder, "settings.json");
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
    private MeetingStore _recordStore = new("");   // where the current recording's note lives
    private string _activeAudio = "";              // audio base being recorded or processed

    private bool IsBusy => _recording || _stopping || _processing;

    // Progress / ETA
    private DateTime _processStart;
    private readonly DispatcherTimer _elapsedTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly ProcessingEstimate _estimate = new(
        Path.Combine(Path.GetDirectoryName(SettingsPath)!, "processing-rates.json"));
    // Speech recognition alone, from real meetings: what "Test this PC" trusts over its own estimate.
    private readonly ProcessingEstimate _transcriptionRates = new(
        Path.Combine(Path.GetDirectoryName(SettingsPath)!, "transcription-rates.json"));

    // Audio player
    private AudioPlayer? _player;
    private bool _sliderDragging;

    // Meeting detection
    private readonly MeetingDetector _detector = new();

    // Auto-stop
    private DispatcherTimer? _autoStopTimer;
    private DateTime _lastSound = DateTime.Now;
    private const float SilenceLevel = 0.02f;
    private bool _limitWarned;   // the "nearing the WAV limit" notice fires once per recording

    // Update checker
    private readonly UpdateChecker _updateChecker = new();

    public MainWindow()
    {
        InitializeComponent();
        _ollama = new OllamaClient(_http);
        var ram = ModelAdvice.SystemRamGB;
        PullAdviceText.Text = $"Recommended for this PC ({ram} GB): {ModelAdvice.Ollama(ram)}"
            + (ram < 12 ? ". With little memory, Claude gives better summaries." : "");
        VersionLabel.Text = $"v{AppVersion}";
        AboutVersionText.Text = $"Version {AppVersion}";

        SpeedPicker.ItemsSource = AudioPlayer.Speeds.Select(s =>
            s == (int)s ? $"{(int)s}×" : $"{s:0.#}×").ToArray();
        SpeedPicker.SelectedIndex = 1; // 1×

        _elapsedTimer.Tick += (_, _) => UpdateElapsedEta();

        PopulateMicDevices();
        LoadSettings();
        SetupTrayIcon();
        RefreshMeetings();
        UpdateUiState();
        SetupMeetingDetection();

        Loaded += async (_, _) => await CheckForUpdatesAsync();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; ImportAudio(); }
        };
        Closing += OnWindowClosing;

        // Auto-stop on sleep/lock
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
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

        const int mins = 10;
        if ((now - _lastSound).TotalMinutes >= mins)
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

    // ---- recording ----

    private async void OnRecordClick(object sender, RoutedEventArgs e)
    {
        if (!_recording) { StartRecording(); return; }
        await StopAndProcessAsync();
    }

    private void StartRecording()
    {
        if (IsBusy) return;
        if (!HasNotesFolder)
        {
            StatusText.Text = "Choose a notes folder first (Settings → Notes folder).";
            return;
        }

        HideMeetingPrompt();
        CaptureLostBanner.Visibility = Visibility.Collapsed;

        var name = "Meeting " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss");
        _recordStart = DateTime.Now;
        _recordTitle = name;
        _audioBase = "recordings/" + name;
        _recordStore = new MeetingStore(MeetingsDir);
        _outBase = Path.Combine(MeetingsDir, "recordings", name);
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
        _activeAudio = _audioBase;
        _detector.Dismiss();   // this call is taken care of, also once the recording stops
        StatusText.Text = "Recording…";
        _personalNoteCount = 0;
        PersonalNoteBox.Text = "";
        RecordPeopleBox.Text = "";
        PersonalNoteCount.Text = "";
        PersonalNotePanel.Visibility = Visibility.Visible;
        StartAutoStopWatchdog();
        // In the list from the start, and there to re-generate from whatever happens next.
        try { File.WriteAllText(_recordStore.NotePath(name), RecordingStub()); }
        catch (Exception ex) { DiagnosticLog.Exception("record: note", ex); }
        RefreshMeetings(_audioBase);
        UpdateUiState();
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
        SaveRecordingPeople();   // typed but never confirmed with Enter
        PersonalNotePanel.Visibility = Visibility.Collapsed;
        StatusText.Text = "Stopping…";
        UpdateUiState();
        var duration = (int)(DateTime.Now - _recordStart).TotalSeconds;
        try
        {
            var stage = new Progress<string>(s => StatusText.Text = s);
            var result = await _recorder!.StopAsync(stage);
            _recorder.Dispose();
            _recorder = null;
            _recording = false;
            SystemLevel.Value = MicLevel.Value = 0;

            if (_quitting)
            {
                KeepRecording(_recordStore, _recordTitle, _recordStart, _audioBase, duration, NoteFormat.StoppedPlaceholder);
                return;
            }
            await RunPipelineAsync(_recordStore, result.SystemPath, result.MicPath, _recordTitle, _recordStart,
                _audioBase, duration, applyRetention: true, result.MicWarning);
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
            KeepRecording(_recordStore, _recordTitle, _recordStart, _audioBase, duration, NoteFormat.FailedPlaceholder(ex.Message));
            StatusText.Text = "Stop failed: " + ex.Message;
        }
        finally
        {
            // Whatever happened above, the user can always record again.
            _stopping = false;
            if (!_processing) _activeAudio = "";
            RefreshMeetings();
            UpdateUiState();
        }
    }

    /// <summary>Leave a note the recording can be re-generated from. Returns whether it still needs that.</summary>
    private static bool KeepRecording(MeetingStore store, string title, DateTime date, string audioBase,
        int duration, string placeholder, string audioExt = "wav")
    {
        try
        {
            var path = store.KeepForRegenerate(title, date, audioBase, duration, placeholder, AppVersion, audioExt);
            return NoteFormat.HasPlaceholderTranscript(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("record: keep note", ex);
            return true;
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
            var path = RecordingNotePath();
            NoteFormat.AppendPersonalNote(path, text, (DateTime.Now - _recordStart).TotalSeconds,
                RecordingStub);
            _personalNoteCount++;
            PersonalNoteBox.Text = "";
            PersonalNoteCount.Text = _personalNoteCount == 1 ? "1 note added" : $"{_personalNoteCount} notes added";
            RefreshMeetings();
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
        NoteFormat.RecordingPlaceholder, AppVersion);

    // Looked up each time: the note can be renamed during the meeting.
    private string RecordingNotePath() =>
        _recordStore.CurrentPath(_audioBase, _recordTitle);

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
        if (!_recording) return;
        var people = NoteFormat.ParsePeopleInput(RecordPeopleBox.Text);
        try
        {
            var path = RecordingNotePath();
            if (!File.Exists(path))
            {
                if (people.Count == 0) return;
                File.WriteAllText(path, RecordingStub());
            }
            if (!MeetingStore.SavePeople(path, people)) return;
            RecordPeopleBox.Text = string.Join(", ", people);
            RefreshMeetings();
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("people: save", ex);
            StatusText.Text = "Couldn't save participants: " + ex.Message;
        }
    }

    // ---- pipeline (shared by record + re-generate) ----

    private double _lastFraction;

    private async Task RunPipelineAsync(
        MeetingStore store, string systemWav, string micWav, string title, DateTime date,
        string audioBase, int duration, bool applyRetention, string? micWarning = null)
    {
        _processing = true;
        _activeAudio = audioBase;
        _processingCts = new CancellationTokenSource();
        _processStart = DateTime.Now;
        _lastFraction = 0;
        ResetProgress();
        _elapsedTimer.Start();
        UpdateUiState();
        FillList();

        DiagnosticLog.Write($"pipeline: start \"{title}\", {duration}s, "
            + $"system={Path.GetFileName(systemWav)} mic={Path.GetFileName(micWav)}");

        var lastLoggedStatus = "";
        double? transcribed = null;   // seconds until both tracks were read
        var progress = new Progress<PipelineProgress>(p =>
        {
            if (p.Status != lastLoggedStatus)
            {
                lastLoggedStatus = p.Status;
                DiagnosticLog.Write($"pipeline: {(int)(p.Fraction * 100)}% {p.Status}");
            }
            if (p.Fraction >= 0.85) transcribed ??= (DateTime.Now - _processStart).TotalSeconds;
            _lastFraction = p.Fraction;
            ProcessingProgress.Value = DetailProgress.Value = p.Fraction * 100;
            ProgressPercent.Text = $"{(int)(p.Fraction * 100)}%";
            StatusText.Text = p.Status;
            ShowDetailProgress();
            UpdateTrayIcon();
        });

        try
        {
            var gpuExe = GpuCheck.IsChecked == true ? ModelDownloader.ResolveGpuWhisperCli() : null;
            var transcriber = new WhisperTranscriber(ModelDownloader.ResolveWhisperCli(),
                (src, dst) => AudioImporter.ConvertToWhisperWav(src, dst),
                ModelDownloader.ResolveVadModel(), gpuExe);
            var pipeline = new MeetingPipeline(transcriber, new Summarizer(_http), store);
            StashPrompt();
            var language = MeetingLanguages.Code(LanguageBox.Text);
            var modelPath = MeetingLanguages.ModelFor(language, ModelPath, LanguageModels());
            var modelName = ModelDownloader.DisplayName(modelPath);
            var rateKey = SpeedTest.RateKey(modelName, gpuExe is not null);
            var speakers = SpeakersCheck.IsChecked == true && SpeakerModels.Installed(DataFolder) ? NewSpeakerRecognizer() : null;
            var totalKey = speakers is null ? rateKey : rateKey + "+speakers";
            _estimate.Begin(duration, totalKey);
            var opts = new PipelineOptions
            {
                Summarize = SummarizeCheck.IsChecked == true,
                Language = language,
                WhisperModelPath = modelPath,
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
                Speakers = speakers,
                Voices = RememberVoicesCheck.IsChecked == true ? _voices.Load() : [],
            };

            var ct = _processingCts.Token;
            var result = await Task.Run(() => pipeline.ProcessAsync(
                systemWav, micWav, title, date, audioBase, duration, 0, opts, ct, progress), ct);

            _suggestions.Set(store.Root + "|" + audioBase, result.Suggested ?? new Dictionary<string, string>(), opts.Voices, relabeled: true);

            // Audio retention: compress or delete after successful transcription,
            // then rewrite the note's audio embeds to match - the pipeline wrote the
            // note with .wav links before the final extension was known. Only for a new
            // recording or import: re-generating must never touch existing audio.
            var policy = applyRetention ? opts.AudioRetention : "original";
            if (policy != "original")
            {
                StatusText.Text = "Optimizing audio…";
                await Task.Run(() =>
                {
                    var newExt = AudioCompressor.ApplyRetention(systemWav, micWav, policy);
                    AudioRetention.RewriteNote(store.CurrentPath(audioBase, title), audioBase, newExt);
                });
            }

            var msg = result.Kept is null ? "Done." : "Done. " + result.Kept;
            if (result.SummaryWarning is not null) msg = "⚠ " + result.SummaryWarning;
            else if (policy == "compressed") msg += " Audio compressed.";
            else if (policy == "delete") msg += " Audio removed.";
            if (transcriber.GpuProblem is not null) msg += "  ⚠ The graphics card couldn't be used, so the processor did the work.";
            if (result.SpeakerProblem is not null) msg += "  ⚠ Speakers weren't told apart: " + result.SpeakerProblem;
            if (result.Suggested is { Count: > 0 }) msg += " Some speakers sound familiar - see the meeting.";
            if (micWarning is not null) msg += "  ⚠ " + micWarning;
            DiagnosticLog.Write($"pipeline: done → {result.NotePath}"
                + (result.SummaryWarning is null ? "" : $" ({result.SummaryWarning})"));
            StatusText.Text = msg;
            if (transcriber.GpuProblem is null)   // else the time is a mix of both devices
            {
                _estimate.Record(duration, totalKey, (DateTime.Now - _processStart).TotalSeconds);
                if (duration >= 60 && transcribed is { } seconds) _transcriptionRates.Record(duration, rateKey, seconds);
            }
            ShowToast("Meeting processed", Path.GetFileNameWithoutExtension(store.CurrentPath(audioBase, title)));
        }
        catch (OperationCanceledException)
        {
            DiagnosticLog.Write("pipeline: cancelled by user");
            var pending = KeepRecording(store, title, date, audioBase, duration, NoteFormat.StoppedPlaceholder,
                AudioRetention.LinkExtension(systemWav, micWav));
            StatusText.Text = pending ? "Stopped. Click Re-generate on the meeting when you're ready."
                : "Stopped. The note keeps the transcript it has.";
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("pipeline", ex);
            KeepRecording(store, title, date, audioBase, duration, NoteFormat.FailedPlaceholder(ex.Message),
                AudioRetention.LinkExtension(systemWav, micWav));
            StatusText.Text = "Processing failed: " + ex.Message;
        }
        finally
        {
            _processing = false;
            _processingCts?.Dispose();
            _processingCts = null;
            _elapsedTimer.Stop();
            _activeAudio = "";
            RefreshMeetings();
            UpdateUiState();
        }
    }

    /// <summary>Bring every button, banner and icon in line with what the app is doing.</summary>
    private void UpdateUiState()
    {
        RecordButton.Content = _recording ? "■ Stop & Process" : "● Record";
        RecordButton.IsEnabled = _recording ? !_stopping : !IsBusy && HasNotesFolder;
        ImportButton.Visibility = _recording ? Visibility.Collapsed : Visibility.Visible;
        ImportButton.IsEnabled = !IsBusy && HasNotesFolder;
        LanguageBox.IsEnabled = !IsBusy;
        ProgressPanel.Visibility = _processing ? Visibility.Visible : Visibility.Collapsed;
        NoFolderBanner.Visibility = HasNotesFolder ? Visibility.Collapsed : Visibility.Visible;
        EmptyTitle.Text = HasNotesFolder ? "No meeting selected" : "Welcome to AI Meeting Notes";
        EmptyText.Text = HasNotesFolder ? "Record a meeting, or pick one from the list."
            : "Choose a folder for your meeting notes, then download a speech model - and you're ready to record.";
        EmptySetupButton.Visibility = HasNotesFolder ? Visibility.Collapsed : Visibility.Visible;
        SpeedTestButton.IsEnabled = !IsBusy;
        if (IsBusy) _speedTestCts?.Cancel();   // the meeting comes first
        UpdateDetailState();
        UpdateTrayIcon();
    }

    private void ResetProgress()
    {
        CancelButton.IsEnabled = DetailCancelButton.IsEnabled = _processingCts is not null;
        ProcessingProgress.Value = DetailProgress.Value = 0;
        ProgressPercent.Text = "0%";
        ProgressElapsed.Text = "0s";
        ProgressEta.Text = "";
        StatusText.Text = "Processing…";
        ShowDetailProgress();
    }

    private void ShowDetailProgress() =>
        DetailBusyText.Text = ProgressEta.Text.Length > 0 ? $"{StatusText.Text}  ·  {ProgressEta.Text}" : StatusText.Text;

    private void UpdateElapsedEta()
    {
        var elapsed = (DateTime.Now - _processStart).TotalSeconds;
        ProgressElapsed.Text = ProcessingEstimate.Short(elapsed);
        ProgressEta.Text = _estimate.Remaining(elapsed, _lastFraction) is not { } left ? ""
            : left > 2 ? $"~{ProcessingEstimate.Short(left)} left" : "finishing…";
        ShowDetailProgress();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _processingCts?.Cancel();
        CancelButton.IsEnabled = DetailCancelButton.IsEnabled = false;
        StatusText.Text = "Cancelling…";
    }

    // ---- import an existing audio file ----

    private void OnImportClick(object sender, RoutedEventArgs e) => ImportAudio();

    // An imported file becomes an ordinary meeting: copied (converted) into the
    // vault as its single track, a note in the list at once, then the usual
    // pipeline. The original file is only read.
    private async void ImportAudio()
    {
        if (IsBusy) return;
        if (!HasNotesFolder)
        {
            StatusText.Text = "Choose a notes folder first (Settings → Notes folder).";
            return;
        }
        var pick = new OpenFileDialog { Title = "Import audio", Filter = AudioImport.DialogFilter };
        if (pick.ShowDialog(this) != true) return;
        var source = pick.FileName;
        if (ShowImportForm(source) is not { } form) return;

        if (IsBusy) return;   // a recording can start from the tray while the form is open
        var store = new MeetingStore(MeetingsDir);
        var plan = AudioImport.Plan(MeetingsDir, form.Title, form.Date);
        BeginWork(plan.AudioBase);
        StatusText.Text = $"Importing {Path.GetFileName(source)}…";
        int duration;
        try
        {
            File.WriteAllText(plan.NotePath, AudioImport.PlaceholderNote(
                plan, form.Date, form.People, Path.GetFileName(source), AppVersion));
            RefreshMeetings(plan.AudioBase);
            StatusText.Text = "Converting audio…";
            duration = await Task.Run(() => AudioImporter.ConvertToWhisperWav(source, plan.SystemTrack));
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("import: convert", ex);
            try
            {
                var note = store.CurrentPath(plan.AudioBase, plan.Title);
                if (File.Exists(note)) File.Delete(note);
            }
            catch { }
            StatusText.Text = $"Couldn't read {Path.GetFileName(source)} - is it an MP3, M4A, WAV, AAC or FLAC audio file?";
            EndWork();
            return;
        }

        if (_quitting)
        {
            KeepRecording(store, plan.Title, form.Date, plan.AudioBase, duration, NoteFormat.StoppedPlaceholder);
            EndWork();
            return;
        }
        DiagnosticLog.Write($"import: \"{Path.GetFileName(source)}\" → \"{plan.Title}\", {duration}s");
        await RunPipelineAsync(store, plan.SystemTrack, plan.MicTrack, plan.Title, form.Date, plan.AudioBase,
            duration, applyRetention: true);
    }

    /// <summary>Mark the app busy with a step that isn't the pipeline (convert, compress, trim).</summary>
    private void BeginWork(string audioBase)
    {
        _processing = true;
        _activeAudio = audioBase;
        _lastFraction = 0;
        ResetProgress();
        UpdateUiState();
        FillList();
    }

    private void EndWork()
    {
        _processing = false;
        _activeAudio = "";
        RefreshMeetings();
        UpdateUiState();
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
        var peopleRow = new DockPanel();
        var choose = new Button { Content = "Choose…", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 4, 8, 4) };
        choose.Click += (_, _) => ChoosePeople(choose, people);
        DockPanel.SetDock(choose, Dock.Right);
        peopleRow.Children.Add(choose);
        peopleRow.Children.Add(people);
        stack.Children.Add(peopleRow);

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
        if (IsBusy) { StatusText.Text = "Finish the current recording or processing first."; return; }
        if (SelectedMeeting() is not { } m) return;

        var audioBase = m.AudioBase;
        var dir = m.Root;

        var (systemPath, micPath) = AudioRetention.FindTracks(dir, audioBase);
        if (systemPath is null && micPath is null)
        {
            StatusText.Text = "No audio tracks found - cannot re-generate.";
            return;
        }

        StatusText.Text = $"Re-generating {m.Title}…";
        await RunPipelineAsync(new MeetingStore(dir), systemPath ?? "", micPath ?? "", m.Title, m.Date, audioBase,
            m.DurationSeconds, applyRetention: false);
    }

    // ---- compress ----

    // Shrink an existing meeting's tracks without re-transcribing.
    private async void OnCompressAudio(object sender, RoutedEventArgs e)
    {
        if (IsBusy) { StatusText.Text = "Finish the current recording or processing first."; return; }
        if (SelectedMeeting() is not { } m || !File.Exists(m.Path)) return;

        var audioBase = m.AudioBase;
        var (system, mic) = AudioRetention.FindTracks(m.Root, audioBase);
        if (!new[] { system, mic }.Any(t => t is not null && AudioRetention.IsWav(t)))
        {
            StatusText.Text = "Nothing to compress - no uncompressed audio.";
            return;
        }

        UnloadPlayer();   // it holds the files open
        BeginWork(audioBase);
        var store = new MeetingStore(m.Root);
        StatusText.Text = "Compressing audio…";
        try
        {
            var ext = await Task.Run(() =>
            {
                var kept = AudioCompressor.ApplyRetention(system ?? "", mic ?? "", "compressed");
                AudioRetention.RewriteNote(store.CurrentPath(audioBase, m.Title), audioBase, kept);
                return kept;
            });
            StatusText.Text = ext == "m4a" ? "Audio compressed." : "Couldn't compress the audio - the original was kept.";
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("compress", ex);
            StatusText.Text = "Couldn't compress the audio: " + ex.Message;
        }
        finally { EndWork(); }
    }

    // ---- trim recording ----

    private async void OnTrimRecording(object sender, RoutedEventArgs e)
    {
        if (IsBusy) { StatusText.Text = "Finish the current recording or processing first."; return; }
        if (SelectedMeeting() is not { } m) return;

        var audioBase = m.AudioBase;
        var dir = m.Root;
        var (systemPath, micPath) = AudioRetention.FindTracks(dir, audioBase);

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
        if (keepSeconds <= 0 || IsBusy) return;   // a recording can start from the tray meanwhile

        UnloadPlayer();   // it holds the files open
        BeginWork(audioBase);
        StatusText.Text = $"Trimming to {FormatTime(keepSeconds)}…";
        var ok = true;
        await Task.Run(() =>
        {
            if (systemPath is not null && !CompressedTrimmer.Trim(systemPath, startSeconds, endSeconds)) ok = false;
            if (micPath is not null && !CompressedTrimmer.Trim(micPath, startSeconds, endSeconds)) ok = false;
        });

        var store = new MeetingStore(dir);
        var notePath = store.CurrentPath(audioBase, m.Title);
        if (ok) AudioTrimmer.UpdateFrontmatterDuration(notePath, keepSeconds);
        if (!ok || _quitting) EndWork();
        if (_quitting) return;
        if (!ok) { StatusText.Text = "Trim failed - the recording couldn't be read or replaced."; return; }

        StatusText.Text = "Trimmed. Re-generating transcript…";
        await RunPipelineAsync(store, systemPath ?? "", micPath ?? "", m.Title, m.Date, audioBase, keepSeconds,
            applyRetention: false);
    }
}

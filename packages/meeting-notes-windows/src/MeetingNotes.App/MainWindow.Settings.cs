using System.IO;
using System.Windows;
using System.Windows.Controls;
using MeetingNotes.Audio;
using MeetingNotes.Core;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace MeetingNotes.App;

// The Settings overlay. Changes apply at once and are saved when it closes.
public partial class MainWindow
{
    private bool _loadingSettings;
    private bool _trayHintShown;
    private readonly OllamaClient _ollama;

    private string MeetingsDir => MeetingFolder.Resolve(VaultBox.Text, SubfolderBox.Text);
    private bool HasNotesFolder => MeetingsDir.Length > 0;
    private bool UsesClaude => EngineBox.SelectedIndex == 1;

    // ---- load and save ----

    private void LoadSettings()
    {
        _loadingSettings = true;
        var s = AppSettings.Load(SettingsPath);
        VaultBox.Text = s.Vault;
        SubfolderBox.Text = s.MeetingsSubfolder;
        LanguageBox.Text = s.Language;
        WhisperBox.Text = s.Whisper.Length > 0 ? s.Whisper : ModelDownloader.ResolveWhisperCli();
        var installed = ModelDownloader.Available.FirstOrDefault(ModelDownloader.IsInstalled);
        ShowModel(s.Model.Length > 0 || installed is null ? s.Model : ModelDownloader.ModelPath(installed));
        TranscribeCheck.IsChecked = s.Transcribe;
        SummarizeCheck.IsChecked = s.Summarize;
        EngineBox.SelectedIndex = s.Engine == AppSettings.EngineClaude ? 1 : 0;
        OllamaUrlBox.Text = s.OllamaUrl;
        OllamaModelBox.Text = s.OllamaModel;
        ClaudeModelBox.Text = s.ClaudeModel;
        ClaudeKeyBox.Password = Secrets.Unprotect(s.ClaudeKeyProtected);
        MicPicker.SelectedValue = s.MicDeviceId;
        if (MicPicker.SelectedItem is null)
        {
            // Unplugged right now: keep the choice instead of silently switching to the default.
            var devices = MicPicker.ItemsSource.Cast<InputDevice>().ToList();
            devices.Add(new(s.MicDeviceId, "Chosen microphone (not connected)"));
            MicPicker.ItemsSource = devices;
            MicPicker.SelectedValue = s.MicDeviceId;
        }
        ThemeBox.SelectedIndex = s.Theme;
        ApplyTheme(s.Theme);
        AudioRetentionBox.SelectedIndex = s.AudioRetention;
        AutoStopCheck.IsChecked = s.AutoStop;
        AutoStopMinutesBox.Text = s.AutoStopMinutes.ToString();
        DetectMeetingsCheck.IsChecked = _detectMeetings = s.DetectMeetings;
        _promptOverrides = s.PromptOverrides ?? [];
        ShowPrompt();
        ShowLanguageModels(s.ModelByLanguage ?? []);
        VocabularyBox.Text = s.VocabularyHint;
        DiagnosticLogCheck.IsChecked = s.DiagnosticLog;
        ApplyDiagnosticLogSetting();
        _trayHintShown = s.TrayHintShown;
        SmartSearchCheck.IsChecked = s.SmartSearch;
        _collapsedFolders = [.. s.CollapsedFolders ?? []];
        _asFolders = s.MeetingsAsFolders;
        (_asFolders ? FolderViewToggle : ListViewToggle).IsChecked = true;
        _loadingSettings = false;
    }

    private void SaveSettings()
    {
        StashPrompt();
        var s = new AppSettings
        {
            Vault = VaultBox.Text, MeetingsSubfolder = SubfolderBox.Text,
            Model = ModelPath, Whisper = WhisperBox.Text, Language = LanguageBox.Text,
            Transcribe = TranscribeCheck.IsChecked == true, Summarize = SummarizeCheck.IsChecked == true,
            Engine = UsesClaude ? AppSettings.EngineClaude : AppSettings.EngineOllama,
            OllamaUrl = OllamaUrlBox.Text, OllamaModel = OllamaModelBox.Text, ClaudeModel = ClaudeModelBox.Text,
            ClaudeKeyProtected = Secrets.Protect(ClaudeKeyBox.Password),
            MicDeviceId = MicPicker.SelectedValue as string ?? "", Theme = ThemeBox.SelectedIndex,
            AudioRetention = AudioRetentionBox.SelectedIndex, AutoStop = AutoStopCheck.IsChecked == true,
            AutoStopMinutes = AutoStopMinutes, DetectMeetings = DetectMeetingsCheck.IsChecked == true,
            DiagnosticLog = DiagnosticLogCheck.IsChecked == true, VocabularyHint = VocabularyBox.Text,
            ModelByLanguage = LanguageModels(), PromptOverrides = _promptOverrides, TrayHintShown = _trayHintShown,
            MeetingsAsFolders = _asFolders, SmartSearch = _smartSearch, CollapsedFolders = [.. _collapsedFolders],
        };
        try { s.Save(SettingsPath); }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("settings: save", ex);
            StatusText.Text = "Couldn't save settings: " + ex.Message;
        }
    }

    private int AutoStopMinutes => int.TryParse(AutoStopMinutesBox.Text, out var m) ? Math.Clamp(m, 1, 240) : 10;

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        SettingsOverlay.Visibility = Visibility.Visible;
        UpdateStageNotes();
        _ = RefreshOllamaAsync();
        _ = CheckSmartModelAsync();
    }

    private void OnCloseSettings(object sender, RoutedEventArgs e)
    {
        SettingsOverlay.Visibility = Visibility.Collapsed;
        AutoStopMinutesBox.Text = AutoStopMinutes.ToString();
        SaveSettings();
        RefreshMeetings();
        UpdateUiState();
    }

    // The language sits outside Settings, next to Record.
    private void OnLanguageChanged(object sender, EventArgs e) => SaveSettings();

    // ---- general ----

    private void PopulateMicDevices()
    {
        var devices = new List<InputDevice> { new("", "Default microphone") };
        try { devices.AddRange(MeetingRecorder.InputDevices()); } catch { }
        MicPicker.ItemsSource = devices;
        MicPicker.SelectedValue = "";
    }

    private void OnBrowseVault(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Choose your notes folder" };
        if (dlg.ShowDialog() != true) return;
        VaultBox.Text = dlg.FolderName;
        SubfolderBox.Text = MeetingFolder.SuggestSubfolder(dlg.FolderName);
        SaveSettings();
        RefreshMeetings();
        UpdateUiState();
    }

    private void OnDetectMeetingsToggled(object sender, RoutedEventArgs e)
    {
        _detectMeetings = DetectMeetingsCheck.IsChecked == true;
        if (!_detectMeetings && IsInitialized) HideMeetingPrompt();
    }

    private static void OpenExternal(string target)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { DiagnosticLog.Exception("open " + target, ex); }
    }

    private void OnOpenLink(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        OpenExternal(e.Uri.AbsoluteUri);
        e.Handled = true;
    }

    // ---- which stages can run ----

    private void OnStageToggled(object sender, RoutedEventArgs e) => UpdateStageNotes();

    /// <summary>Say under each switch what is still missing for that stage to work.</summary>
    private void UpdateStageNotes()
    {
        if (!IsInitialized || _loadingSettings) return;
        var transcribe = TranscribeCheck.IsChecked == true;
        var model = MeetingLanguages.ModelFor(MeetingLanguages.Code(LanguageBox.Text), ModelPath, LanguageModels());
        Note(TranscribeNote, transcribe && !File.Exists(model)
            ? "No speech model yet - download one below. Until then recordings are saved without a transcript." : null);
        Note(SummarizeNote, SummarizeCheck.IsChecked != true ? null
            : !transcribe ? "Turn on transcription first - the summary is made from the transcript."
            : UsesClaude && ClaudeKeyBox.Password.Trim().Length == 0 ? "Add your Claude API key below."
            : !UsesClaude && OllamaModelBox.Text.Trim().Length == 0 ? "Pick or download a local model below."
            : null);

        static void Note(TextBlock block, string? text)
        {
            block.Text = text is null ? "" : "⚠ " + text;
            block.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    // ---- speech models ----

    private bool _downloading;

    private string ModelPath => ModelBox.SelectedValue as string ?? "";

    private void ShowModel(string path)
    {
        ModelBox.ItemsSource = ModelChoices(path);
        ModelBox.SelectedValue = path;
        UpdateStageNotes();
    }

    private void OnModelChanged(object sender, SelectionChangedEventArgs e) => UpdateStageNotes();

    private void OnBrowseModel(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Whisper model (*.bin)|*.bin|All files|*.*" };
        if (dlg.ShowDialog() == true) ShowModel(dlg.FileName);
    }

    private void OnBrowseWhisper(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "whisper-cli (*.exe)|*.exe|All files|*.*" };
        if (dlg.ShowDialog() == true) WhisperBox.Text = dlg.FileName;
    }

    private void OnDownloadChoiceChanged(object sender, SelectionChangedEventArgs e) =>
        ModelInfoText.Text = ModelAdvice.WhisperInfo(ModelPicker.SelectedItem as string ?? "");

    private async void OnDownloadModel(object sender, RoutedEventArgs e)
    {
        if (ModelPicker.SelectedItem is string model && await DownloadModelAsync(model) is { } path) ShowModel(path);
    }

    /// <summary>One click: Ukrainian meetings, transcribed with the most accurate model.</summary>
    private async void OnUkrainianPreset(object sender, RoutedEventArgs e)
    {
        if (await DownloadModelAsync("large-v3") is not { } path) return;
        LanguageBox.Text = "Ukrainian";
        SetLanguageModel("uk", path);
        DownloadText.Text = "Ukrainian meetings now use large-v3.";
        SaveSettings();
    }

    /// <summary>The model's path, downloading it first if needed; null when that failed.</summary>
    private async Task<string?> DownloadModelAsync(string model)
    {
        if (_downloading) return null;
        if (ModelDownloader.IsInstalled(model)) return ModelDownloader.ModelPath(model);
        _downloading = true;
        DownloadButton.IsEnabled = PresetButton.IsEnabled = false;
        DownloadText.Text = $"Downloading {model}…";
        DownloadProgress.Visibility = Visibility.Visible;
        try
        {
            var path = await new ModelDownloader(_http).DownloadAsync(model,
                new Progress<double>(p => DownloadProgress.Value = p));
            ShowLanguageModels(LanguageModels());   // offer the new model there too
            DownloadText.Text = $"Downloaded {model}.";
            return path;
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("models: download", ex);
            DownloadText.Text = "Download failed: " + ex.Message;
            return null;
        }
        finally
        {
            _downloading = false;
            DownloadButton.IsEnabled = PresetButton.IsEnabled = true;
            DownloadProgress.Visibility = Visibility.Collapsed;
            DownloadProgress.Value = 0;
        }
    }

    // ---- whisper model per language ----

    private sealed record ModelChoice(string Name, string Path);

    /// <summary>Downloaded models, plus the one in use when it lives elsewhere or is gone.</summary>
    private static List<ModelChoice> ModelChoices(string current)
    {
        var models = ModelDownloader.Available.Where(ModelDownloader.IsInstalled)
            .Select(m => new ModelChoice(m, ModelDownloader.ModelPath(m))).ToList();
        if (current.Length > 0 && models.All(m => m.Path != current))
            models.Insert(0, new ModelChoice(
                ModelDownloader.DisplayName(current) + (File.Exists(current) ? "" : " (missing)"), current));
        return models;
    }

    private void OnAddLanguageModel(object sender, RoutedEventArgs e)
    {
        var used = LanguageModels();
        var next = MeetingLanguages.All.Select(l => l.Code).OrderBy(c => c == "uk" ? 0 : 1)
            .FirstOrDefault(c => !used.ContainsKey(c));
        if (next is not null) AddLanguageModelRow(next, ModelPath);
        UpdateStageNotes();
    }

    private void SetLanguageModel(string code, string path)
    {
        var models = LanguageModels();
        models[code] = path;
        ShowLanguageModels(models);
        UpdateStageNotes();
    }

    private void ShowLanguageModels(Dictionary<string, string> models)
    {
        LanguageModelsPanel.Children.Clear();
        foreach (var (code, path) in models) AddLanguageModelRow(code, path);
    }

    private void AddLanguageModelRow(string code, string modelPath)
    {
        var models = ModelChoices(modelPath);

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

    // ---- Ollama ----

    private bool _pulling;

    private async void OnRefreshOllama(object sender, RoutedEventArgs e) => await RefreshOllamaAsync();

    private async Task RefreshOllamaAsync()
    {
        if (UsesClaude) return;
        OllamaStatusText.Text = "Checking Ollama…";
        var status = await _ollama.StatusAsync(OllamaUrlBox.Text);
        var running = status.State == OllamaState.Running;
        OllamaStatusText.Text = status.State switch
        {
            OllamaState.Running => "✓ Ollama is running.",
            OllamaState.InstalledNotRunning => "⚠ Ollama is installed but not running. Start it, then click Refresh.",
            _ => "⚠ Ollama isn't installed. It's a free local model runner: install it, then click Refresh - or use Claude.",
        };
        StartOllamaButton.Visibility = status.State == OllamaState.InstalledNotRunning ? Visibility.Visible : Visibility.Collapsed;
        GetOllamaButton.Visibility = status.State == OllamaState.NotInstalled ? Visibility.Visible : Visibility.Collapsed;
        PullPanel.IsEnabled = running && !_pulling;
        if (!running) return;
        var model = OllamaModelBox.Text;       // replacing the items clears an editable box
        OllamaModelBox.ItemsSource = status.Models;
        OllamaModelBox.Text = model;
        if (model.Trim().Length > 0 && !status.Models.Any(m => m == model.Trim() || m == model.Trim() + ":latest"))
            OllamaStatusText.Text += $" The model {model.Trim()} isn't downloaded yet - download it below or pick another.";
    }

    private void OnGetOllama(object sender, RoutedEventArgs e) => OpenExternal("https://ollama.com/download");

    private async void OnStartOllama(object sender, RoutedEventArgs e)
    {
        if (OllamaClient.AppPath() is not { } app) return;
        // The bare CLI only prints its help unless told to serve.
        var cli = Path.GetFileName(app).Equals("ollama.exe", StringComparison.OrdinalIgnoreCase);
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(app, cli ? "serve" : "")
                { UseShellExecute = !cli, CreateNoWindow = true });
        }
        catch (Exception ex) { DiagnosticLog.Exception("ollama: start", ex); }
        OllamaStatusText.Text = "Starting Ollama…";
        await Task.Delay(3000);
        await RefreshOllamaAsync();
    }

    private async void OnPullModel(object sender, RoutedEventArgs e)
    {
        var model = PullPicker.Text.Trim();
        if (_pulling || model.Length == 0) return;
        _pulling = true;
        PullPanel.IsEnabled = false;
        PullProgress.Visibility = Visibility.Visible;
        PullText.Text = "Starting download…";
        try
        {
            await _ollama.PullAsync(model, OllamaUrlBox.Text, new Progress<(double Fraction, string Status)>(p =>
            {
                if (!_pulling) return;
                PullProgress.IsIndeterminate = p.Fraction < 0;
                if (p.Fraction >= 0) PullProgress.Value = p.Fraction;
                PullText.Text = p.Fraction < 0 ? p.Status : $"{model}: {p.Fraction:P0}";
            }));
            OllamaModelBox.Text = model;
            ShowPromptForCurrentModel();
            PullText.Text = $"Downloaded {model}.";
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("ollama: pull", ex);
            PullText.Text = "Download failed: " + ex.Message;
        }
        finally
        {
            _pulling = false;
            PullProgress.Visibility = Visibility.Collapsed;
            await RefreshOllamaAsync();
        }
    }

    // ---- summary engine and prompt (one prompt per model) ----

    private Dictionary<string, string> _promptOverrides = [];
    private string _promptModel = "";   // whose prompt PromptBox is showing

    private string ActiveSummaryModel => (UsesClaude ? ClaudeModelBox.Text : OllamaModelBox.Text).Trim();

    private SummaryEngine BuildEngine() => UsesClaude
        ? new SummaryEngine.Claude(ClaudeKeyBox.Password.Trim(), ClaudeModelBox.Text.Trim())
        : new SummaryEngine.Ollama(OllamaUrlBox.Text.Trim(), OllamaModelBox.Text.Trim());

    private void OnEngineChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized) return;
        OllamaPanel.Visibility = UsesClaude ? Visibility.Collapsed : Visibility.Visible;
        ClaudePanel.Visibility = UsesClaude ? Visibility.Visible : Visibility.Collapsed;
        if (_loadingSettings) return;
        ShowPromptForCurrentModel();
        _ = RefreshOllamaAsync();
    }

    private void OnSummaryModelChanged(object sender, EventArgs e)
    {
        if (IsInitialized && !_loadingSettings) ShowPromptForCurrentModel();
    }

    private void OnClaudeKeyChanged(object sender, RoutedEventArgs e) => UpdateStageNotes();

    private void ShowPromptForCurrentModel()
    {
        UpdateStageNotes();
        if (ActiveSummaryModel == _promptModel) return;
        StashPrompt();
        ShowPrompt();
    }

    // Only a prompt that differs from the built-in one is kept, so an unedited one keeps
    // improving with updates.
    private void StashPrompt()
    {
        var text = PromptBox.Text.ReplaceLineEndings("\n");
        if (string.IsNullOrWhiteSpace(text) || text.Trim() == SummaryPrompts.DefaultFor(_promptModel).ReplaceLineEndings("\n").Trim())
            _promptOverrides.Remove(_promptModel);
        else _promptOverrides[_promptModel] = text;
    }

    private void ShowPrompt()
    {
        _promptModel = ActiveSummaryModel;
        PromptBox.Text = _promptOverrides.GetValueOrDefault(_promptModel) ?? SummaryPrompts.DefaultFor(_promptModel);
        PromptLabel.Text = _promptModel.Length == 0 ? "Summary prompt" : $"Summary prompt for {_promptModel}";
    }

    private void OnResetPrompt(object sender, RoutedEventArgs e)
    {
        _promptOverrides.Remove(_promptModel);
        ShowPrompt();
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

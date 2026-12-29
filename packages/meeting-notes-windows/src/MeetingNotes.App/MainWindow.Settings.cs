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
        var installed = ModelDownloader.Available.FirstOrDefault(ModelDownloader.IsInstalled);
        ShowModel(s.Model.Length > 0 || installed is null ? s.Model : ModelDownloader.ModelPath(installed));
        SummarizeCheck.IsChecked = s.Summarize;
        EngineBox.SelectedIndex = s.Engine == AppSettings.EngineClaude ? 1 : 0;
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
        DetectMeetingsCheck.IsChecked = _detectMeetings = s.DetectMeetings;
        _promptOverrides = s.PromptOverrides ?? [];
        ShowPrompt();
        ShowLanguageModels(s.ModelByLanguage ?? []);
        VocabularyBox.Text = s.VocabularyHint;
        DiagnosticLogCheck.IsChecked = s.DiagnosticLog;
        ApplyDiagnosticLogSetting();
        _trayHintShown = s.TrayHintShown;
        SmartSearchCheck.IsChecked = s.SmartSearch;
        SpeakersCheck.IsChecked = s.RecognizeSpeakers;
        RememberVoicesCheck.IsChecked = s.RememberVoices;
        ShowSpeakerSettings();
        GpuCheck.IsEnabled = s.GpuVerified;
        GpuCheck.IsChecked = s.UseGpu && s.GpuVerified;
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
            Model = ModelPath, Language = LanguageBox.Text,
            Summarize = SummarizeCheck.IsChecked == true,
            Engine = UsesClaude ? AppSettings.EngineClaude : AppSettings.EngineOllama,
            OllamaModel = OllamaModelBox.Text, ClaudeModel = ClaudeModelBox.Text,
            ClaudeKeyProtected = Secrets.Protect(ClaudeKeyBox.Password),
            MicDeviceId = MicPicker.SelectedValue as string ?? "", Theme = ThemeBox.SelectedIndex,
            AudioRetention = AudioRetentionBox.SelectedIndex, AutoStop = AutoStopCheck.IsChecked == true,
            DetectMeetings = DetectMeetingsCheck.IsChecked == true,
            DiagnosticLog = DiagnosticLogCheck.IsChecked == true, VocabularyHint = VocabularyBox.Text,
            ModelByLanguage = LanguageModels(), PromptOverrides = _promptOverrides, TrayHintShown = _trayHintShown,
            MeetingsAsFolders = _asFolders, SmartSearch = _smartSearch, UseGpu = GpuCheck.IsChecked == true, GpuVerified = GpuCheck.IsEnabled,
            RecognizeSpeakers = SpeakersCheck.IsChecked == true, RememberVoices = RememberVoicesCheck.IsChecked == true,
            CollapsedFolders = [.. _collapsedFolders],
        };
        try { s.Save(SettingsPath); }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("settings: save", ex);
            StatusText.Text = "Couldn't save settings: " + ex.Message;
        }
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        SettingsOverlay.Visibility = Visibility.Visible;
        AdvancedExpander.IsExpanded = false;
        SettingsScroll.ScrollToTop();
        if (!_downloading) ShowModel(_modelPath);   // forget a model that was picked but not downloaded
        UpdateStageNotes();
        _ = RefreshOllamaAsync();
        _ = CheckSmartModelAsync();
    }

    private void OnCloseSettings(object sender, RoutedEventArgs e)
    {
        SettingsOverlay.Visibility = Visibility.Collapsed;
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
        var model = MeetingLanguages.ModelFor(MeetingLanguages.Code(LanguageBox.Text), ModelPath, LanguageModels());
        Note(TranscribeNote, !File.Exists(model)
            ? "No speech model yet - pick one and click Download. Until then recordings are saved without a transcript." : null);
        Note(SummarizeNote, SummarizeCheck.IsChecked != true ? null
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

    private string _modelPath = "";   // the one in use; the list may show another, not downloaded yet
    private string ModelPath => _modelPath;

    /// <summary>
    /// Use the model at <paramref name="path"/> and list it with the others, downloaded or not.
    /// With none in use, the one recommended for this PC is shown, ready to download.
    /// </summary>
    private void ShowModel(string path)
    {
        _modelPath = path;
        var all = ModelDownloader.Available.Select(m => new ModelChoice(
            ModelDownloader.IsInstalled(m) ? m : m + " - not downloaded", ModelDownloader.ModelPath(m))).ToList();
        if (path.Length > 0 && all.All(m => m.Path != path)) all.Insert(0, ModelChoices(path)[0]);
        ModelBox.ItemsSource = all;
        ModelBox.SelectedValue = path.Length > 0 ? path
            : ModelDownloader.ModelPath(ModelAdvice.Whisper(ModelAdvice.SystemRamGB));
        UpdateStageNotes();
    }

    /// <summary>The model shown in the list when it can be downloaded, else null.</summary>
    private string? ModelToDownload() => ModelDownloader.Available.FirstOrDefault(m =>
        !ModelDownloader.IsInstalled(m) && ModelDownloader.ModelPath(m) == ModelBox.SelectedValue as string);

    private void OnModelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModelBox.SelectedValue is not string path) return;
        if (File.Exists(path)) _modelPath = path;
        var missing = ModelToDownload();
        DownloadButton.Visibility = missing is null ? Visibility.Collapsed : Visibility.Visible;
        var name = ModelDownloader.DisplayName(path);
        ModelInfoText.Text = ModelAdvice.WhisperInfo(name)
            + (name == ModelAdvice.Whisper(ModelAdvice.SystemRamGB) ? " Recommended for this PC." : "")
            + (missing is not null && File.Exists(_modelPath)
                ? $" Until it's downloaded, {ModelDownloader.DisplayName(_modelPath)} is used." : "");
        UpdateStageNotes();
    }

    private void OnBrowseModel(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Whisper model (*.bin)|*.bin|All files|*.*" };
        if (dlg.ShowDialog() != true) return;
        ShowModel(dlg.FileName);
        ModelBox.BringIntoView();
    }

    private async void OnDownloadModel(object sender, RoutedEventArgs e)
    {
        if (ModelToDownload() is { } model && await DownloadModelAsync(model) is { } path) ShowModel(path);
    }

    /// <summary>One click: Ukrainian meetings, transcribed with the most accurate model.</summary>
    private async void OnUkrainianPreset(object sender, RoutedEventArgs e)
    {
        ModelBox.BringIntoView();   // the progress is shown there
        if (await DownloadModelAsync("large-v3") is not { } path) return;
        ShowModel(_modelPath);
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
        var status = await _ollama.StatusAsync(OllamaClient.LocalUrl);
        var running = status.State == OllamaState.Running;
        OllamaStatusText.Text = status.State switch
        {
            OllamaState.Running => "✓ Ollama is running.",
            OllamaState.InstalledNotRunning => "⚠ Ollama is installed but not running. Start it, then click Refresh.",
            _ => "⚠ Ollama isn't installed. It's a free local model runner: install it, then click Refresh - or use Claude.",
        };
        StartOllamaButton.Visibility = status.State == OllamaState.InstalledNotRunning ? Visibility.Visible : Visibility.Collapsed;
        GetOllamaButton.Visibility = status.State == OllamaState.NotInstalled ? Visibility.Visible : Visibility.Collapsed;
        _ollamaModels = running ? status.Models : null;
        var model = OllamaModelBox.Text;       // replacing the items clears an editable box
        OllamaModelBox.ItemsSource = status.Models
            .Union(ModelAdvice.OllamaSuggestions(ModelAdvice.SystemRamGB)).ToList();
        OllamaModelBox.Text = model;
        OfferOllamaDownload();
    }

    private IReadOnlyList<string>? _ollamaModels;   // downloaded ones; null while Ollama isn't running

    /// <summary>Show Download next to the chosen summary model while Ollama doesn't have it.</summary>
    private void OfferOllamaDownload()
    {
        var model = OllamaModelBox.Text.Trim();
        var missing = _ollamaModels is { } have && model.Length > 0 && !have.Any(m => m == model || m == model + ":latest");
        PullButton.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        PullButton.IsEnabled = !_pulling;
        if (!_pulling) PullText.Text = missing ? $"{model} isn't downloaded yet." : "";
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
        var model = OllamaModelBox.Text.Trim();
        if (_pulling || model.Length == 0) return;
        _pulling = true;
        PullButton.IsEnabled = false;
        PullProgress.Visibility = Visibility.Visible;
        PullText.Text = "Starting download…";
        string result;
        try
        {
            await _ollama.PullAsync(model, OllamaClient.LocalUrl, new Progress<(double Fraction, string Status)>(p =>
            {
                if (!_pulling) return;
                PullProgress.IsIndeterminate = p.Fraction < 0;
                if (p.Fraction >= 0) PullProgress.Value = p.Fraction;
                PullText.Text = p.Fraction < 0 ? p.Status : $"{model}: {p.Fraction:P0}";
            }));
            result = $"Downloaded {model}.";
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("ollama: pull", ex);
            result = "Download failed: " + ex.Message;
        }
        _pulling = false;
        PullProgress.Visibility = Visibility.Collapsed;
        await RefreshOllamaAsync();
        PullText.Text = result;
    }

    // ---- summary engine and prompt (one prompt per model) ----

    private Dictionary<string, string> _promptOverrides = [];
    private string _promptModel = "";   // whose prompt PromptBox is showing

    private string ActiveSummaryModel => (UsesClaude ? ClaudeModelBox.Text : OllamaModelBox.Text).Trim();

    private SummaryEngine BuildEngine() => UsesClaude
        ? new SummaryEngine.Claude(ClaudeKeyBox.Password.Trim(), ClaudeModelBox.Text.Trim())
        : new SummaryEngine.Ollama(OllamaClient.LocalUrl, OllamaModelBox.Text.Trim());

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
        if (!IsInitialized || _loadingSettings) return;
        ShowPromptForCurrentModel();
        OfferOllamaDownload();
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

using System.ComponentModel;
using System.IO;
using System.Windows;
using MeetingNotes.Core;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;

namespace MeetingNotes.App;

// The app around the window: tray icon, meeting detection, updates, closing and quitting.
public partial class MainWindow
{
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private System.Drawing.Icon? _idleIcon, _recordingIcon, _busyIcon;
    private MeetingPromptWindow? _prompt;
    private bool _quitting;

    // ---- system tray ----

    private void SetupTrayIcon()
    {
        _idleIcon = LoadAppIcon();
        _recordingIcon = WithDot(_idleIcon, System.Drawing.Color.FromArgb(232, 17, 35));
        _busyIcon = WithDot(_idleIcon, System.Drawing.Color.FromArgb(255, 140, 0));
        _trayIcon = new System.Windows.Forms.NotifyIcon { Icon = _idleIcon, Text = "AI Meeting Notes", Visible = true };

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open AI Meeting Notes", null, (_, _) => ShowFromTray());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        var recordItem = new System.Windows.Forms.ToolStripMenuItem("Start Recording");
        recordItem.Click += async (_, _) =>
        {
            if (_recording) { await StopAndProcessAsync(); return; }
            if (IsBusy) return;
            if (!HasNotesFolder) { ShowFromTray(); return; }
            StartRecording();
        };
        menu.Items.Add(recordItem);
        var noteItem = new System.Windows.Forms.ToolStripMenuItem("Add a Note…");
        noteItem.Click += (_, _) => { ShowFromTray(); if (_recording) PersonalNoteBox.Focus(); };
        menu.Items.Add(noteItem);
        var importItem = new System.Windows.Forms.ToolStripMenuItem("Import Audio…");
        importItem.Click += (_, _) => { ShowFromTray(); ImportAudio(); };
        menu.Items.Add(importItem);
        menu.Opening += (_, _) =>
        {
            recordItem.Text = _recording ? "Stop && Process"
                : _detector.Suggesting ? "Start Recording - meeting detected" : "Start Recording";
            recordItem.Enabled = _recording ? !_stopping : !IsBusy;
            noteItem.Enabled = _recording;
            importItem.Enabled = !IsBusy && HasNotesFolder;
        };
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => Quit());
        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => ShowFromTray();
        _trayIcon.BalloonTipClicked += (_, _) => ShowFromTray();
    }

    private static System.Drawing.Icon LoadAppIcon()
    {
        try { return new System.Drawing.Icon(Path.Combine(AppContext.BaseDirectory, "app.ico"), 32, 32); }
        catch { return System.Drawing.SystemIcons.Application; }
    }

    private static System.Drawing.Icon WithDot(System.Drawing.Icon icon, System.Drawing.Color color)
    {
        using var bitmap = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(bitmap))
        using (var brush = new System.Drawing.SolidBrush(color))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.DrawIcon(icon, new System.Drawing.Rectangle(0, 0, 32, 32));
            g.FillEllipse(brush, 14, 14, 17, 17);
        }
        return System.Drawing.Icon.FromHandle(bitmap.GetHicon());   // two for the app's lifetime
    }

    private void UpdateTrayIcon()
    {
        if (_trayIcon is null) return;
        _trayIcon.Icon = _recording ? _recordingIcon : _processing ? _busyIcon : _idleIcon;
        _trayIcon.Text = _recording ? "● Recording…"
            : _processing ? $"Processing {(int)(_lastFraction * 100)}%"
            : "AI Meeting Notes - Ready";
    }

    /// <summary>Bring the window up from the tray, or from behind other windows.</summary>
    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void ShowToast(string title, string message) =>
        _trayIcon?.ShowBalloonTip(5000, title, message, System.Windows.Forms.ToolTipIcon.Info);

    // ---- meeting detection ----

    // Read by the detector's timer thread, which may not touch the checkbox itself.
    private volatile bool _detectMeetings = true;

    private void SetupMeetingDetection()
    {
        _detector.IsBusy = () => IsBusy;
        _detector.IsEnabled = () => _detectMeetings;
        _detector.MeetingDetected += () => Dispatcher.BeginInvoke(OnMeetingDetected);
        _detector.MeetingEnded += () => Dispatcher.BeginInvoke(HideMeetingPrompt);
        _detector.Start();
    }

    private void OnMeetingDetected()
    {
        if (IsBusy) return;
        DiagnosticLog.Write("detect: another app is using the microphone");
        DetectedBanner.Visibility = Visibility.Visible;
        _prompt?.Close();
        _prompt = new MeetingPromptWindow();
        _prompt.Accepted += AcceptMeeting;
        _prompt.Declined += DeclineMeeting;
        _prompt.Show();
    }

    private void AcceptMeeting()
    {
        if (IsBusy) return;
        if (!HasNotesFolder) { ShowFromTray(); return; }
        StartRecording();
    }

    private void DeclineMeeting()
    {
        _detector.Dismiss();
        HideMeetingPrompt();
    }

    private void HideMeetingPrompt()
    {
        DetectedBanner.Visibility = Visibility.Collapsed;
        _prompt?.Close();
        _prompt = null;
    }

    private void OnDetectedRecordClick(object sender, RoutedEventArgs e) => AcceptMeeting();
    private void OnDetectedNotNowClick(object sender, RoutedEventArgs e) => DeclineMeeting();

    // ---- updates ----

    private async Task CheckForUpdatesAsync()
    {
        await _updateChecker.CheckIfDueAsync(_http);
        ShowUpdateState();
    }

    private void ShowUpdateState()
    {
        UpdateText.Text = $"Version {_updateChecker.LatestVersion} is available.";
        UpdateBanner.Visibility = _updateChecker.ShouldNotify ? Visibility.Visible : Visibility.Collapsed;
        AboutDownloadButton.Visibility = _updateChecker.UpdateAvailable ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnCheckForUpdates(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        AboutUpdateText.Text = "Checking…";
        var asked = await _updateChecker.CheckAsync(_http);
        CheckUpdatesButton.IsEnabled = true;
        AboutUpdateText.Text = !asked ? "Couldn't check for updates."
            : _updateChecker.UpdateAvailable ? $"Version {_updateChecker.LatestVersion} is available."
            : $"You're on the latest version ({AppVersion}).";
        ShowUpdateState();
    }

    private void OnDismissUpdate(object sender, RoutedEventArgs e)
    {
        _updateChecker.Dismiss();
        ShowUpdateState();
    }

    private void OnDownloadUpdate(object sender, RoutedEventArgs e)
    {
        if (_updateChecker.ReleaseUrl is { } url) OpenExternal(url);
    }

    // ---- closing and quitting ----

    /// <summary>Windows is shutting down or the user is logging off: don't hide in the tray.</summary>
    public void AllowClose() => _quitting = true;

    // Closing the window keeps the app in the tray while it has something to do there:
    // a recording, a meeting being processed, or meetings to watch for.
    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        SaveSettings();
        if (!_quitting && (IsBusy || _detectMeetings))
        {
            e.Cancel = true;
            Hide();
            if (_recording) ShowToast("Still recording", "Stop it from the tray icon, or click here to open the window.");
            else if (!_trayHintShown)
            {
                ShowToast("AI Meeting Notes is still running",
                    "It watches for meetings from the tray. Right-click the icon to quit.");
                _trayHintShown = true;
                SaveSettings();
            }
            return;
        }
        _prompt?.Close();
        _trayIcon?.Dispose();
        _trayIcon = null;
        _player?.Dispose();
        _detector.Dispose();
    }

    private async void Quit()
    {
        if (_quitting) return;
        if (_processing)
        {
            if (!Confirm("A meeting is still being processed. Stop and quit?\n\nThe recording is kept - use Re-generate to process it later.")) return;
            _quitting = true;
            _processingCts?.Cancel();
            for (var i = 0; i < 100 && _processing; i++) await Task.Delay(100);
        }
        else if (_recording)
        {
            if (!Confirm("A meeting is being recorded. Stop and quit?\n\nThe recording is kept - use Re-generate to process it later.")) return;
            _quitting = true;   // StopAndProcessAsync saves the recording and skips processing
            await StopAndProcessAsync();
            while (_recording) await Task.Delay(100);   // a stop that was already under way
        }
        _quitting = true;
        Application.Current.Shutdown();
    }

    private bool Confirm(string question)
    {
        ShowFromTray();
        return MessageBox.Show(this, question, "Quit AI Meeting Notes",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }
}

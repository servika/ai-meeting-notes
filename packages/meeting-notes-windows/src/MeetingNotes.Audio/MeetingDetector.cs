using MeetingNotes.Core;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace MeetingNotes.Audio;

/// <summary>
/// Watches the default input (microphone) device and, when another app starts
/// using it (Zoom, Teams, Meet, etc.), suggests that the user start recording.
/// Port of macOS MeetingDetector.swift. When to suggest is decided by
/// <see cref="MeetingDetectionState"/>; this class only reads the device.
/// </summary>
public sealed class MeetingDetector : IDisposable
{
    private readonly MeetingDetectionState _state = new();
    private System.Timers.Timer? _timer;

    public bool Suggesting => _state.Suggesting;

    /// <summary>
    /// Set externally: true while the app is recording/processing. Called on a
    /// background thread - it must not touch UI elements.
    /// </summary>
    public Func<bool> IsBusy { get; set; } = () => false;

    /// <summary>Set externally: whether detection is on. Background thread, as above.</summary>
    public Func<bool> IsEnabled { get; set; } = () => true;

    /// <summary>Raised (on a background thread) when a meeting is first detected.</summary>
    public event Action? MeetingDetected;

    /// <summary>Raised (on a background thread) when a suggested meeting ended unanswered.</summary>
    public event Action? MeetingEnded;

    public void Start()
    {
        Stop();
        _timer = new System.Timers.Timer(4000);
        _timer.Elapsed += (_, _) => Tick();
        _timer.Start();
    }

    public void Stop()
    {
        _timer?.Stop();
        _timer?.Dispose();
        _timer = null;
    }

    /// <summary>The user answered, or is recording: don't ask again during this call.</summary>
    public void Dismiss() => _state.Dismiss();

    private void Tick()
    {
        // The timer swallows exceptions, which once hid that detection never worked.
        try
        {
            var change = _state.Tick(IsInputDeviceInUse(), IsBusy(), IsEnabled());
            if (change == DetectionChange.Detected) MeetingDetected?.Invoke();
            else if (change == DetectionChange.Ended) MeetingEnded?.Invoke();
        }
        catch (Exception ex) { DiagnosticLog.Exception("detect: tick", ex); }
    }

    private static bool IsInputDeviceInUse()
    {
        using var enumerator = new MMDeviceEnumerator();
        MMDevice device;
        try { device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications); }
        catch { return false; }

        using (device)
        {
            var sessions = device.AudioSessionManager.Sessions;
            for (var i = 0; i < sessions.Count; i++)
            {
                using var session = sessions[i];
                if (session.State == AudioSessionState.AudioSessionStateActive) return true;
            }
            return false;
        }
    }

    public void Dispose() => Stop();
}

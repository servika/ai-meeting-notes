namespace MeetingNotes.Core;

/// <summary>What a poll of the microphone means for the "are you in a meeting?" prompt.</summary>
public enum DetectionChange { None, Detected, Ended }

/// <summary>
/// Decides when to suggest recording, from periodic "is the mic in use?" readings.
/// Pure logic (no devices, no threads), so it can be tested anywhere; the Windows
/// MeetingDetector feeds it. Prompts once per call: not again after the user
/// dismissed it or recorded that call, until the mic goes idle.
/// </summary>
public sealed class MeetingDetectionState
{
    private readonly object _gate = new();
    private bool _wasInUse;
    private bool _dismissed;
    private bool _suggesting;

    /// <summary>True while a detected meeting is waiting for the user's answer.</summary>
    public bool Suggesting { get { lock (_gate) return _suggesting; } }

    public DetectionChange Tick(bool inUse, bool busy, bool enabled)
    {
        lock (_gate)
        {
            if (!inUse)
            {
                _wasInUse = false;
                _dismissed = false;
                if (!_suggesting) return DetectionChange.None;
                _suggesting = false;
                return DetectionChange.Ended;
            }
            // Don't consume the rising edge while the app can't act on it, so a
            // meeting that starts during processing is still offered afterwards.
            if (busy || !enabled || _dismissed || _wasInUse) return DetectionChange.None;
            _wasInUse = true;
            _suggesting = true;
            return DetectionChange.Detected;
        }
    }

    /// <summary>The user answered (either way): stay quiet for the rest of this call.</summary>
    public void Dismiss()
    {
        lock (_gate) { _suggesting = false; _dismissed = true; }
    }
}

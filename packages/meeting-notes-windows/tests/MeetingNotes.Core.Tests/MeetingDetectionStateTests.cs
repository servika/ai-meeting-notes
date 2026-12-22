namespace MeetingNotes.Core.Tests;

/// <summary>When the app offers to record: once per call, and never while it can't act on it.</summary>
public class MeetingDetectionStateTests
{
    private readonly MeetingDetectionState _s = new();
    private DetectionChange Tick(bool inUse, bool busy = false, bool enabled = true) => _s.Tick(inUse, busy, enabled);

    [Fact]
    public void A_call_is_offered_once_and_the_offer_ends_with_it()
    {
        Assert.Equal(DetectionChange.None, Tick(false));
        Assert.Equal(DetectionChange.Detected, Tick(true));
        Assert.True(_s.Suggesting);
        Assert.Equal(DetectionChange.None, Tick(true));
        Assert.Equal(DetectionChange.Ended, Tick(false));
        Assert.False(_s.Suggesting);
        Assert.Equal(DetectionChange.Detected, Tick(true));
    }

    [Fact]
    public void Not_now_silences_this_call_but_not_the_next()
    {
        Tick(true);
        _s.Dismiss();
        Assert.Equal(DetectionChange.None, Tick(true));
        Assert.Equal(DetectionChange.None, Tick(false));
        Assert.Equal(DetectionChange.Detected, Tick(true));
    }

    [Fact]
    public void A_call_that_was_recorded_is_not_offered_again_when_the_recording_stops()
    {
        Tick(true);
        _s.Dismiss();                 // recording started
        Tick(true, busy: true);
        Assert.Equal(DetectionChange.None, Tick(true));   // stopped, the call goes on
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void A_call_that_starts_while_busy_or_disabled_is_offered_afterwards(bool busy, bool enabled)
    {
        Assert.Equal(DetectionChange.None, Tick(true, busy, enabled));
        Assert.Equal(DetectionChange.Detected, Tick(true));
    }
}

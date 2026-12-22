namespace MeetingNotes.Core.Tests;

/// <summary>Finding a recording's note again after a rename, and never losing a recording.</summary>
public class NoteTrackingTests : IDisposable
{
    private const string Audio = "recordings/Meeting M";
    private static readonly DateTime Date = new(2026, 6, 24, 10, 0, 0);
    private readonly string _dir = Directory.CreateTempSubdirectory("tracking-tests-").FullName;
    private MeetingStore Store => new(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } GC.SuppressFinalize(this); }

    private string Write(string title, string audio, string transcript) =>
        Store.WriteNote(title, Date, audio, 0, 0, "", transcript, "0.12.0");

    [Fact]
    public void Follows_a_rename()
    {
        Write("Budget call", Audio, "x");
        Assert.Equal(Store.NotePath("Budget call"), Store.CurrentPath(Audio, "Meeting M"));
    }

    [Fact]
    public void Never_writes_over_another_meeting_that_took_the_name()
    {
        Write("Meeting M", "recordings/Other", "x");
        Assert.Equal(Store.NotePath("Meeting M (2)"), Store.CurrentPath(Audio, "Meeting M"));
    }

    [Fact]
    public void A_stopped_first_run_leaves_a_note_that_can_be_regenerated()
    {
        var path = Store.KeepForRegenerate("Meeting M", Date, Audio, 90, NoteFormat.StoppedPlaceholder, "0.12.0");
        var m = Assert.Single(Store.List());
        Assert.Equal((path, Audio, 90), (m.Path, m.AudioBase, m.DurationSeconds));
        Assert.Contains("click Re-generate", File.ReadAllText(path));
    }

    [Fact]
    public void It_replaces_the_recording_stub_and_keeps_what_the_user_added()
    {
        var path = Write("Meeting M", Audio, NoteFormat.RecordingPlaceholder);
        MeetingStore.SavePeople(path, ["Alice"]);
        MeetingStore.SavePersonalNotes(path, "remember this");

        Store.KeepForRegenerate("Meeting M", Date, Audio, 90, NoteFormat.FailedPlaceholder("no model."), "0.12.0");

        var note = File.ReadAllText(path);
        Assert.DoesNotContain("Recording in progress", note);
        Assert.Contains("_Processing failed: no model. Click Re-generate to try again._", note);
        Assert.Equal(["Alice"], NoteFormat.People(note));
        Assert.Equal("remember this", NoteFormat.ExistingPersonalNotes(note));
    }

    [Fact]
    public void A_real_transcript_is_never_replaced()
    {
        var path = Write("Meeting M", Audio, "[0:00] **You:** real");
        var before = File.ReadAllText(path);
        Store.KeepForRegenerate("Meeting M", Date, Audio, 90, NoteFormat.StoppedPlaceholder, "0.12.0");
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("whisper_print_progress_callback: progress =  35%", 0.35)]
    [InlineData("progress = 100%", 1.0)]
    [InlineData("whisper_init: loading", null)]
    public void Reads_whisper_progress(string line, double? expected) =>
        Assert.Equal(expected, WhisperTranscriber.ProgressFraction(line));
}

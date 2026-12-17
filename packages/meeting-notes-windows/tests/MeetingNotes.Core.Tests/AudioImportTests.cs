using MeetingNotes.Core;

namespace MeetingNotes.Core.Tests;

public class AudioImportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mn-import-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime When = new(2025, 3, 4, 9, 15, 0);

    public AudioImportTests() => Directory.CreateDirectory(Path.Combine(_dir, "recordings"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void Plan_names_the_note_after_the_title_and_the_audio_after_the_date()
    {
        var p = AudioImport.Plan(_dir, "Client: call", When);
        Assert.Equal("Client- call", p.Title);
        Assert.Equal("recordings/Meeting 2025-03-04 09-15-00", p.AudioBase);
        Assert.Equal(Path.Combine(_dir, "Client- call.md"), p.NotePath);
        Assert.Equal(Path.Combine(_dir, "recordings", "Meeting 2025-03-04 09-15-00.system.wav"), p.SystemTrack);
    }

    [Fact]
    public void Plan_never_reuses_an_existing_note_or_recording()
    {
        File.WriteAllText(Path.Combine(_dir, "Call.md"), "x");
        File.WriteAllText(Path.Combine(_dir, "recordings", "Meeting 2025-03-04 09-15-00.mic.m4a"), "x");
        var p = AudioImport.Plan(_dir, "Call", When);
        Assert.Equal("Call (2)", p.Title);
        Assert.Equal("recordings/Meeting 2025-03-04 09-15-00 (2)", p.AudioBase);
        Assert.Equal("Meeting 2025-03-05 09-15-00", AudioImport.Plan(_dir, "  ", When.AddDays(1)).Title);
    }

    [Fact]
    public void Placeholder_is_an_import_note_with_one_embed()
    {
        var p = AudioImport.Plan(_dir, "Call", When);
        var n = AudioImport.PlaceholderNote(p, When, ["Alice"], "call.mp3", "0.10.0");
        Assert.Contains("date: 2025-03-04 09-15-00\naudio: recordings/Meeting 2025-03-04 09-15-00\nsource: import\npeople:\n  - Alice\n", n);
        Assert.Contains("_Importing call.mp3…_", n);
        Assert.EndsWith("## Audio\n\n**Recording**\n\n![[Meeting 2025-03-04 09-15-00.system.wav]]\n", n);
        Assert.EndsWith("**Recording**\n\n![[Meeting 2025-03-04 09-15-00.system.m4a]]\n",
            NoteFormat.RewriteAudioSection(n, "Meeting 2025-03-04 09-15-00", "m4a"));
    }

    [Fact]
    public void Dialog_filter_lists_the_five_formats()
    {
        Assert.Equal("Audio files (MP3, M4A, WAV, AAC, FLAC)|*.mp3;*.m4a;*.wav;*.aac;*.flac", AudioImport.DialogFilter);
    }
}

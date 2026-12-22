using MeetingNotes.Core;

namespace MeetingNotes.Core.Tests;

/// <summary>
/// `## My notes` - the user's own notes. Mirrors the macOS NoteFormatTests so a
/// note written or re-generated on either platform keeps the section intact.
/// </summary>
public class PersonalNotesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mn-notes-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private static string Note(string personal, string summary = "## Summary\n\nS") =>
        NoteFormat.BuildNote("T", "2026-06-24 09-30-00", "recordings/T", 60, 0,
            summary, "[0:00] **You:** hi", "0.8.0", personalNotes: personal);

    [Fact]
    public void Personal_notes_sit_under_the_title_above_the_summary()
    {
        var note = Note("- [1:20] ask about the budget");
        Assert.Contains("# T\n\n## My notes\n\n- [1:20] ask about the budget\n\n## Summary", note);
    }

    [Fact]
    public void No_section_when_there_are_no_notes()
    {
        Assert.DoesNotContain("## My notes", Note("   "));
    }

    [Fact]
    public void Extract_round_trips_and_summary_excludes_them()
    {
        var note = Note("- [0:05] one\n- [0:10] two");
        Assert.Equal("- [0:05] one\n- [0:10] two", NoteFormat.ExistingPersonalNotes(note));
        Assert.Equal("## Summary\n\nS", NoteFormat.ExtractSummary(note));
    }

    [Fact]
    public void WithPersonalNotes_adds_replaces_and_removes_leaving_the_rest_alone()
    {
        var plain = Note("");
        var added = NoteFormat.WithPersonalNotes(plain, "- mine");
        Assert.Equal(Note("- mine"), added);

        var replaced = NoteFormat.WithPersonalNotes(added, "- other");
        Assert.Equal(Note("- other"), replaced);

        Assert.Equal(plain, NoteFormat.WithPersonalNotes(replaced, ""));
    }

    [Fact]
    public void A_summary_heading_that_starts_the_same_is_not_mistaken_for_it()
    {
        var note = Note("", summary: "## My notes on pricing\n\nx");
        Assert.Equal("", NoteFormat.ExistingPersonalNotes(note));
    }

    [Fact]
    public void Works_on_crlf_notes()
    {
        var crlf = Note("- a").Replace("\n", "\r\n");
        Assert.Equal("- a", NoteFormat.ExistingPersonalNotes(crlf));
    }

    [Fact]
    public void AppendPersonalNote_creates_from_stub_then_appends()
    {
        var path = Path.Combine(_dir, "T.md");
        NoteFormat.AppendPersonalNote(path, "first", 5, () => Note(""));
        NoteFormat.AppendPersonalNote(path, "  ", 6, () => Note(""));   // blank: ignored
        NoteFormat.AppendPersonalNote(path, "second", 3725, () => Note(""));
        Assert.Equal("- [0:05] first\n- [1:02:05] second",
            NoteFormat.ExistingPersonalNotes(File.ReadAllText(path)));
    }

    [Fact]
    public void WriteNote_carries_the_users_notes_across_a_regenerate()
    {
        var store = new MeetingStore(_dir);
        var date = new DateTime(2026, 6, 24, 9, 30, 0);
        var path = store.WriteNote("T", date, "recordings/T", 60, 0, "", "old", "0.8.0");
        Assert.True(MeetingStore.SavePersonalNotes(path, "- keep me"));

        store.WriteNote("T", date, "recordings/T", 60, 0, "## Summary\n\nnew", "new", "0.8.0");
        var content = File.ReadAllText(path);
        Assert.Equal("- keep me", NoteFormat.ExistingPersonalNotes(content));
        Assert.Contains("## Summary\n\nnew", content);
        Assert.Equal("- keep me", MeetingStore.ReadPersonalNotes(path));
    }

    [Fact]
    public void Summarizer_appends_notes_and_glossary_only_when_present()
    {
        Assert.Equal("TX", Summarizer.WithNotes("TX", " "));
        Assert.Contains("personal notes", Summarizer.WithNotes("TX", "- a"));
        Assert.EndsWith("- a", Summarizer.WithNotes("TX", "- a"));

        Assert.Equal("", Summarizer.Glossary("  "));
        var g = Summarizer.Glossary("Kubernetes, Bataiev");
        Assert.EndsWith("Kubernetes, Bataiev", g);
        Assert.Equal("TX", Summarizer.WithGlossary("TX", ""));
        Assert.Equal("TX\n\n---\n" + g, Summarizer.WithGlossary("TX", g));
    }
}

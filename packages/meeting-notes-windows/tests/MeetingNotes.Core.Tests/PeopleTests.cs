using MeetingNotes.Core;

namespace MeetingNotes.Core.Tests;

/// <summary>
/// Participants (`people:` frontmatter). Mirrors the macOS PeopleTests so both
/// apps write and read the same bytes.
/// </summary>
public class PeopleTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mn-people-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private static string Note(params string[] people) =>
        NoteFormat.BuildNote("T", "2026-06-24 09-30-00", "recordings/T", 60, 3,
            "## Summary\n\nS", "[0:00] **You:** hi", "0.9.0", model: "large-v3", people: people);

    [Fact]
    public void People_are_a_block_list_after_speakers_before_model()
    {
        Assert.Contains("speakers: 3\npeople:\n  - Alice\n  - Bob Smith\nmodel: large-v3\n", Note("Alice", "Bob Smith"));
        Assert.DoesNotContain("people:", Note());
    }

    [Fact]
    public void Special_names_are_quoted_and_round_trip()
    {
        string[] names = ["Smith, J.", "O'Neil", "Dr: Who", "#1 fan", "-dash", "yes", "42", "Сергій", "a \"b\""];
        var n = Note(names);
        Assert.Contains("  - \"Smith, J.\"\n", n);
        Assert.Contains("  - Сергій\n", n);
        Assert.Equal(names, NoteFormat.People(n));
    }

    // Same cases as macOS (PeopleTests.swift).
    [Theory]
    [InlineData("", "Alice")]
    [InlineData("Bob", "Bob, Alice")]
    [InlineData("Carol, ali", "Carol, Alice")]      // completes what was started
    [InlineData("Al", "Al, Alice")]                 // Al is somebody else
    [InlineData("alice, Bob", "Bob")]               // picked again: removed
    public void Picking_a_name_adds_completes_or_removes_it(string typed, string expected) =>
        Assert.Equal(expected, MeetingPeople.Toggled("Alice", typed, ["Al", "Alice", "Bob"]));

    [Fact]
    public void Reads_inline_lists_and_scalars()
    {
        Assert.Equal(["Alice", "B, C", "D's"], NoteFormat.People("---\npeople: [Alice, \"B, C\", 'D''s']\n---\n"));
        Assert.Equal(["Alice"], NoteFormat.People("---\npeople: Alice\n---\n"));
        Assert.Equal(["A"], NoteFormat.People("---\r\npeople:\r\n  - A\r\n---\r\n"));
        Assert.Empty(NoteFormat.People("# no frontmatter\npeople: x"));
    }

    [Fact]
    public void WithPeople_adds_replaces_removes_in_place()
    {
        var plain = Note();
        var added = NoteFormat.WithPeople(plain, ["Alice"]);
        Assert.Equal(Note("Alice"), added);
        var inline = plain.Replace("type: meeting\n", "type: meeting\npeople: [X]\n");
        Assert.Contains("type: meeting\npeople:\n  - Y\ntags:", NoteFormat.WithPeople(inline, ["Y"]));
        Assert.Equal(plain, NoteFormat.WithPeople(added, []));
        Assert.Equal(plain, NoteFormat.WithPeople(plain, []));
    }

    [Fact]
    public void Parse_input_trims_and_deduplicates()
    {
        Assert.Equal(["Alice", "bob"], NoteFormat.ParsePeopleInput(" Alice, bob ;\nALICE,, Bob "));
    }

    [Fact]
    public void Whisper_hint_adds_names()
    {
        Assert.Equal("Kubernetes, OKR. Alice, Bob", NoteFormat.WhisperHint("Kubernetes, OKR", ["Alice", "Bob"]));
        Assert.Equal("Alice", NoteFormat.WhisperHint("", ["Alice"]));
        Assert.Equal("Jira", NoteFormat.WhisperHint("Jira", []));
    }

    [Fact]
    public void Summary_glossary_names_the_participants()
    {
        var g = Summarizer.Glossary("", ["Alice", "Bob"]);
        Assert.StartsWith("These people took part in the meeting (listed by the person recording): Alice, Bob.", g);
        Assert.Equal("", Summarizer.Glossary("", []));
    }

    [Fact]
    public void WriteNote_carries_people_across_a_regenerate()
    {
        var store = new MeetingStore(_dir);
        var date = new DateTime(2026, 6, 24, 9, 30, 0);
        var path = store.WriteNote("T", date, "recordings/T", 60, 0, "", "old", "0.9.0");
        Assert.True(MeetingStore.SavePeople(path, ["Alice", "Bob"]));
        store.WriteNote("T", date, "recordings/T", 60, 0, "## Summary\n\nnew", "new", "0.9.0");
        Assert.Equal(["Alice", "Bob"], MeetingStore.ReadPeople(path));
    }
}

using MeetingNotes.Core;

namespace MeetingNotes.Core.Tests;

/// <summary>
/// Participants as `person/…` tags, and finding meetings by them. Mirrors the macOS
/// PersonTagsTests so both apps write the same bytes.
/// </summary>
public class PersonTagsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mn-tags-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void Names_become_tags()
    {
        Assert.Equal(["person/Alice", "person/Bob-Smith", "person/Smith-J", "person/O-Neil", "person/Сергій",
                "person/Марʼяна-К", "person/a-b", "person/42", "person/x_y"],
            NoteFormat.PersonTags(["Alice", "Bob Smith", "Smith, J.", "O'Neil", "Сергій", "Марʼяна К.", "a/b", "42", "x_y", "alice", "🙂", "-"]));
        // The same name typed on another system (й as и + breve) is the same tag.
        Assert.Equal(NoteFormat.PersonTags(["Сергі\u0439"]), NoteFormat.PersonTags(["Сергі\u0438\u0306"]));
    }

    [Fact]
    public void New_note_has_person_tags()
    {
        static string Note(string[] people, params string[] tags) =>
            NoteFormat.BuildNote("T", "d", "a", 0, 0, "", "", "1", people: people, tags: tags);
        Assert.StartsWith("---\ntype: meeting\ntags: [meeting, person/Bob-Smith]\ndate: d\n", Note(["Bob Smith"]));
        Assert.Contains("\ntags: [meeting]\n", Note([]));
        var own = Note(["Al"], "budget", "#x");
        Assert.Contains("\ntags: [meeting, budget, \"#x\", person/Al]\n", own);
        Assert.Equal(["budget", "#x"], NoteFormat.OwnTags(own));
    }

    [Fact]
    public void Tags_follow_people_and_keep_the_rest()
    {
        const string start = "---\ntype: meeting\ntags: [meeting, budget, person/Zoe]\n---\nx person/Al";
        var al = NoteFormat.WithPeople(start, ["Al"]);
        Assert.Equal("---\ntype: meeting\ntags: [meeting, budget, person/Zoe, person/Al]\npeople:\n  - Al\n---\nx person/Al", al);
        Assert.Equal(al, NoteFormat.WithPeople(al, ["Al"]));
        Assert.Contains("tags: [meeting, budget, person/Zoe, person/Bo]\n", NoteFormat.WithPeople(al, ["Bo"]));
        Assert.Equal(start, NoteFormat.WithPeople(al, []));
    }

    [Fact]
    public void Old_note_gets_tags_when_saved_again() =>
        Assert.Equal("---\ntags: [meeting, person/Al]\npeople:\n  - Al\n---\n",
            NoteFormat.WithPeople("---\ntags: [meeting]\npeople:\n  - Al\n---\n", ["Al"]));

    [Fact]
    public void Other_tag_styles()
    {
        // The block list Obsidian writes, with Windows line ends.
        Assert.Equal("---\r\ntags:\r\n  - meeting\r\n  - person/Bo\r\ndate: d\r\n---\r\n",
            NoteFormat.WithPersonTags("---\r\ntags:\r\n  - meeting\r\n  - person/Al\r\ndate: d\r\n---\r\n", ["Al"], ["Bo"]));
        Assert.Equal("---\ntags: [meeting, person/Bo]\n---\n", NoteFormat.WithPersonTags("---\ntags: meeting\n---\n", [], ["Bo"]));
        Assert.Equal("---\ntags: [person/Bo]\ndate: d\n---\n", NoteFormat.WithPersonTags("---\ntags:\ndate: d\n---\n", [], ["Bo"]));
        Assert.Equal("---\ntype: meeting\ntags: [person/Bo]\ndate: d\n---\n",
            NoteFormat.WithPersonTags("---\ntype: meeting\ndate: d\n---\n", [], ["Bo"]));
        foreach (var odd in new[] { "---\ntags: [meeting,\n  a]\n---\n", "---\ntags: [meeting] # mine\n---\n", "---\ntags: meeting, a\n---\n", "no frontmatter" })
            Assert.Equal(odd, NoteFormat.WithPersonTags(odd, [], ["Bo"]));
    }

    [Fact]
    public void Rewriting_a_note_keeps_the_users_tags()
    {
        var store = new MeetingStore(_dir);
        string Write() => store.WriteNote("T", new DateTime(2026, 12, 1), "recordings/T", 5, 0, "", "hi", "1");
        var path = Write();
        File.WriteAllText(path, File.ReadAllText(path).Replace("tags: [meeting]", "tags: [meeting, budget]"));
        MeetingStore.SavePeople(path, ["Al"]);
        Write();
        Assert.Contains("\ntags: [meeting, budget, person/Al]\n", File.ReadAllText(path));
    }

    [Fact]
    public void Meetings_are_found_by_person()
    {
        Directory.CreateDirectory(_dir);
        foreach (var (title, day, people) in new[] { ("A", "01", "[alice, Bob]"), ("B", "02", "[Alice]"), ("C", "03", "[]") })
            File.WriteAllText(Path.Combine(_dir, title + ".md"), $"---\ntype: meeting\ndate: 2026-12-{day} 10-00-00\npeople: {people}\n---\n");
        var meetings = new MeetingStore(_dir).List();
        Assert.Equal([("Alice", 2), ("Bob", 1)], MeetingPeople.All(meetings));
        Assert.Equal(["B", "A"], meetings.Where(m => MeetingPeople.TookPart("ALICE", m)).Select(m => m.Title));
    }
}

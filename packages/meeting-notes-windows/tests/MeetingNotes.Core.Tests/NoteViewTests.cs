namespace MeetingNotes.Core.Tests;

public class NoteViewTests
{
    private static string Note(string summary, string transcript = "", string mine = "") => NoteFormat.BuildNote(
        "Meeting M", "2026-06-24 10-00-00", "recordings/Meeting M", 60, 0, summary, transcript, "0.12.0", personalNotes: mine);

    [Fact]
    public void Splits_the_summary_into_sections_without_the_title_my_notes_or_transcript()
    {
        var s = NoteView.Summary(Note(
            "## Short summary\nWe ship.\n\n## Topics discussed\n### Budget\n1. First\n- point\n\n## Action items\n- [ ] Call Bob\n- [x] Done",
            "[0:00] **You:** hi", "- [0:10] mine"));

        Assert.Equal(["Short summary", "Topics discussed", "Action items"], s.Select(x => x.Title));
        Assert.Equal(
            [new(NoteLineKind.Heading, "Budget"), new(NoteLineKind.Numbered, "First", "1."), new(NoteLineKind.Bullet, "point")],
            s[1].Lines);
        Assert.Equal([new(NoteLineKind.Todo, "Call Bob"), new(NoteLineKind.Done, "Done")], s[2].Lines);
    }

    [Fact]
    public void A_summary_without_headings_is_still_shown()
    {
        var s = Assert.Single(NoteView.Summary(Note("Just prose.")));
        Assert.Equal("Summary", s.Title);
        Assert.Equal("Just prose.", Assert.Single(s.Lines).Text);
    }

    [Fact]
    public void Nothing_to_show_when_there_is_no_summary() => Assert.Empty(NoteView.Summary(Note("")));

    [Theory]
    [InlineData("[0:03] **You:** Hello", "0:03", "You", "Hello")]
    [InlineData("[1:02:03] **Them 2:** Hi", "1:02:03", "Them 2", "Hi")]
    [InlineData("**Speaker:** text", "", "Speaker", "text")]
    [InlineData("[0:09] goes on", "0:09", "", "goes on")]
    [InlineData("[note] **Bold:** kept", "", "", "[note] **Bold:** kept")]
    public void Reads_the_time_and_speaker_of_a_spoken_line(string line, string time, string who, string text) =>
        Assert.Equal(new NoteLine(NoteLineKind.Speech, text, time, who), NoteView.ParseSpeech(line));

    [Fact]
    public void Inline_formatting_is_split_into_runs()
    {
        Assert.Equal(
            [new("a "), new("b", Bold: true), new(" "), new("c", Italic: true), new(" "), new("d", Code: true),
             new(" "), new("e", Url: "https://x.y/z")],
            NoteView.Inline("a **b** *c* `d` [e](https://x.y/z)"));
    }

    [Theory]
    [InlineData("2 * 3 * 4")]
    [InlineData("snake_case and 5*6*7")]
    [InlineData("[run](file:///c:/evil.exe)")]
    public void Text_that_only_looks_like_formatting_is_left_alone(string text) =>
        Assert.Equal([new InlineRun(text)], NoteView.Inline(text));

    [Theory]
    [InlineData("0.10.0", true)]
    [InlineData("", true)]
    [InlineData("0.11.0", false)]
    [InlineData("0.45.0", false)]
    public void Only_notes_from_before_the_last_quality_change_are_outdated(string version, bool outdated) =>
        Assert.Equal(outdated, NoteQuality.IsOutdated(version));
}

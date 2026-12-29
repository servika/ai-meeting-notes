using MeetingNotes.Core;

namespace MeetingNotes.Core.Tests;

public class SpeakerVoicesTests
{
    // Voices as directions: 0° and 30° are one person (0.87), 90° is somebody else.
    private static float[] Voice(double degrees) =>
        [(float)Math.Cos(degrees * Math.PI / 180), (float)Math.Sin(degrees * Math.PI / 180)];

    private static VoiceAnalysis Voices(params (double Start, double End, int Speaker, double Degrees)[] spans) => new(
        spans.Select(s => new VoiceSpan(s.Start, s.End, s.Speaker)).ToList(),
        spans.GroupBy(s => s.Speaker).ToDictionary(g => g.Key, g => Voice(g.First().Degrees)));

    private static int People(VoiceAnalysis v) => v.Spans.Select(s => s.Speaker).Distinct().Count();

    [Fact]
    public void One_person_split_in_two_is_joined()
    {
        var tidy = SpeakerVoices.Tidy(Voices((0, 60, 0, 0), (60, 120, 1, 90), (120, 180, 2, 30)));
        Assert.Equal(2, People(tidy));
        Assert.Equal(tidy.Spans[0].Speaker, tidy.Spans[2].Speaker);
        Assert.Equal(2, tidy.Prints.Count);
    }

    [Fact]
    public void A_crumb_joins_the_voice_most_like_it() =>
        Assert.Equal([0, 1, 1], SpeakerVoices.Tidy(Voices((0, 60, 0, 0), (60, 120, 1, 120), (120, 124, 2, 180))).Spans.Select(s => s.Speaker));

    [Fact]
    public void Everyone_counts_in_a_short_recording() =>
        Assert.Equal(3, People(SpeakerVoices.Tidy(Voices((0, 6, 0, 0), (6, 11, 1, 90), (11, 15, 2, 180)))));

    [Fact]
    public void The_given_number_of_people_wins()
    {
        var voices = Voices((0, 60, 0, 0), (60, 120, 1, 70), (120, 180, 2, 180));
        Assert.Equal(3, People(SpeakerVoices.Tidy(voices)));
        Assert.Equal(2, People(SpeakerVoices.Tidy(voices, 2)));
        // A person who said little is kept when the user counted them.
        Assert.Equal(2, People(SpeakerVoices.Tidy(Voices((0, 300, 0, 0), (300, 303, 1, 90)), 2)));
        Assert.Equal(1, People(SpeakerVoices.Tidy(Voices((0, 300, 0, 0), (300, 303, 1, 90)))));
    }

    [Fact]
    public void Nothing_heard_is_fine() => Assert.Empty(SpeakerVoices.Tidy(VoiceAnalysis.Empty, 3).Spans);

    [Fact]
    public void A_saved_voice_is_matched_only_when_it_is_clear()
    {
        SavedVoice olena = new("Olena", Voice(0)), ivan = new("Ivan", Voice(90)), twin = new("Twin", Voice(35));
        Assert.Equal("Olena", SpeakerVoices.Match(Voice(20), [olena, ivan]));
        Assert.Null(SpeakerVoices.Match(Voice(180), [olena, ivan]));   // a stranger
        Assert.Null(SpeakerVoices.Match(Voice(17), [olena, twin]));    // could be either
        Assert.Null(SpeakerVoices.Match(Voice(0), []));
        Assert.Null(SpeakerVoices.Match([1, 0, 0], [olena]));          // from another model
    }

    [Fact]
    public void Labels_count_only_the_people_without_a_name()
    {
        var v = Voices((0, 10, 5, 0), (10, 20, 3, 90), (20, 30, 1, 180));
        Assert.Equal(["Them 1", "Them 2", "Them 3"], SpeakerVoices.Labels(v, "Them", "").Values);
        var named = SpeakerVoices.Labels(v, "Them", "[0:10] **Olena:** Hi\n\n[0:20] **Them 3:** Hi");
        Assert.Equal(("Them 1", "Olena", "Them 2"), (named[5], named[3], named[1]));
        Assert.Equal("Them", Assert.Single(SpeakerVoices.Labels(Voices((0, 10, 0, 0)), "Them", "")).Value);
    }

    [Fact]
    public void Only_speakers_without_a_name_get_a_suggestion()
    {
        SavedVoice[] saved = [new("Olena", Voice(0))];
        var found = SpeakerVoices.Suggest([("Them 1", Voice(90)), ("Them 2", Voice(10)), ("Marta", Voice(0)), ("Them 3", null)], saved);
        Assert.Equal("Olena", Assert.Single(found).Value);
        Assert.Equal("Them 2", Assert.Single(found).Key);
    }

    [Fact]
    public void A_name_the_user_gave_survives()
    {
        const string before = "[0:00] **Marta:** Hello there\n\n[0:10] **Them 2:** Hi\n\n[0:20] **You:** Good";
        var labels = SpeakerVoices.Labels(Voices((0, 10, 0, 0), (10, 20, 1, 90)), "Them", before);
        Assert.Equal("Marta", labels[0]);
        Assert.Equal("Them 1", labels[1]);
    }

    [Fact]
    public void Segments_get_the_voice_heard_most_and_You_stays()
    {
        var spans = new List<VoiceSpan> { new(0, 5, 0), new(5, 20, 1) };
        var labels = new Dictionary<int, string> { [0] = "Them 1", [1] = "Olena" };
        TranscriptSegment[] segs = [new(0, 4, "a", "Them"), new(4, 9, "b", "Them"), new(30, 31, "c", "Them"), new(1, 2, "d", "You")];
        Assert.Equal(["Them 1", "Olena", "Olena", "You"], SpeakerVoices.Relabel(segs, "Them", spans, labels).Select(s => s.Speaker));
    }

    [Fact]
    public void Names_are_kept_without_recognition_but_numbers_are_not()
    {
        List<TranscriptSegment> segs = [new(0, 4, "a", "Them"), new(11, 14, "b", "Them")];
        Assert.Equal(["Olena", "Them 2"], SpeakerVoices.KeepNames(segs, "Them", "[0:00] **Olena:** a\n\n[0:10] **Them 2:** b").Select(s => s.Speaker));
        Assert.Equal(["Them", "Them"], SpeakerVoices.KeepNames(segs, "Them", "[0:00] **Them 1:** a\n\n[0:10] **Them 2:** b").Select(s => s.Speaker));
    }
}

public class SpeakerLabelsTests
{
    private const string RawNote = """
        ---
        type: meeting
        tags: [meeting]
        date: 2026-12-29 10-00-00
        audio: recordings/M
        duration: 60
        app_version: 0.21.0
        ---

        # M

        ## My notes

        Ask Them 1 about money

        ## Short summary
        Them 1 asked Them 10 to call. Them agreed.

        ## Transcript

        [0:00] **Them 1:** We say **Them 1:** aloud.

        [0:20] **You:** Fine.

        [0:30] **Them 10:** I will call.

        [0:40] Tomorrow.

        ## Audio

        **Them (system audio)**
        """;

    // The file has Windows line endings when git checks it out there.
    private static readonly string Note = RawNote.ReplaceLineEndings("\n");

    [Fact]
    public void Turns_know_who_speaks_and_for_how_long()
    {
        var turns = SpeakerLabels.Turns(NoteFormat.ExtractTranscript(Note));
        Assert.Equal(["Them 1", "You", "Them 10", "Them 10"], turns.Select(t => t.Speaker));
        Assert.Equal((0, 20), (turns[0].Start, turns[0].End));
        Assert.Equal(3725, SpeakerLabels.Turns("[1:02:05] **You:** late")[0].Start);
        Assert.Equal(["Them 1", "Them 10"], SpeakerLabels.Others(NoteFormat.ExtractTranscript(Note)));
    }

    [Fact]
    public void Renaming_changes_the_labels_the_summary_and_the_participants_only()
    {
        var note = SpeakerLabels.Rename(Note, new Dictionary<string, string> { ["Them 1"] = "Олена" });
        Assert.Contains("[0:00] **Олена:** We say **Them 1:** aloud.", note);
        Assert.Contains("Олена asked Them 10 to call. Them agreed.", note);
        Assert.Contains("[0:30] **Them 10:**", note);
        Assert.Contains("Ask Them 1 about money", note);   // the user's own words
        Assert.Contains("**Them (system audio)**", note);
        Assert.Equal(["Олена"], NoteFormat.People(note));

        var again = SpeakerLabels.Rename(note, new Dictionary<string, string> { ["Олена"] = "Ivan", ["Them 10"] = "Олена" });
        Assert.Contains("Ivan asked Олена to call.", again);
        Assert.Equal(["Олена", "Ivan"], NoteFormat.People(again));
        Assert.Equal(["Ivan"], NoteFormat.People(SpeakerLabels.Rename(note, new Dictionary<string, string> { ["Олена"] = "Ivan" })));
        Assert.Equal(Note, SpeakerLabels.Rename(Note, new Dictionary<string, string> { ["Them 1"] = "" }));
    }

    [Theory]
    [InlineData("  Олена   Коваль ", "Олена Коваль")]
    [InlineData("A*b:c,d", "A b c d")]
    [InlineData("You", "")]
    [InlineData("them 3", "")]
    [InlineData("Speaker", "")]
    [InlineData("Theo", "Theo")]
    [InlineData("**", "")]
    public void Names_are_cleaned(string typed, string name) => Assert.Equal(name, SpeakerLabels.Clean(typed));

    [Fact]
    public void Samples_are_long_and_stay_clear_of_other_voices()
    {
        Assert.Equal([(1, 19)], SpeakerLabels.Samples(NoteFormat.ExtractTranscript(Note), "Them 1"));
        Assert.Equal([(31, 39)], SpeakerLabels.Samples(NoteFormat.ExtractTranscript(Note), "Them 10"));
    }

    [Fact]
    public void The_number_of_people_is_saved_and_removed()
    {
        var three = NoteFormat.WithSpeakerCount(Note, 3);
        Assert.Contains("duration: 60\nspeakers: 3\napp_version", three);
        Assert.Contains("speakers: 4\n", NoteFormat.WithSpeakerCount(three, 4));
        Assert.Equal(Note, NoteFormat.WithSpeakerCount(three, 0));
        Assert.Equal(Note, NoteFormat.WithSpeakerCount(Note, 0));
    }

    [Fact]
    public void Named_speakers_are_shown_like_the_others()
    {
        var line = NoteView.ParseSpeech("[0:05] **Олена:** Добрий день");
        Assert.Equal(("Олена", "0:05", "Добрий день"), (line.Speaker, line.Marker, line.Text));
        Assert.Equal("Them 2", NoteView.ParseSpeech("**Them 2:** hi").Speaker);
        Assert.Equal("", NoteView.ParseSpeech("**Important:** hi").Speaker);
    }
}

public sealed class VoiceStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "voices-" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_dir, "voices.dat");
    private VoiceStore Store => new(File_, s => "x" + new string(s.Reverse().ToArray()), s => new string(s[1..].Reverse().ToArray()));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    [Fact]
    public void Voices_are_learned_improved_and_forgotten()
    {
        Assert.Empty(Store.Load());
        Store.Remember("Olena", [1, 0]);
        Store.Remember("Ivan", [0, 1]);
        Assert.DoesNotContain("Olena", File.ReadAllText(File_));   // goes through the encryption
        Store.Remember("olena", [0, 1]);
        var olena = Store.Load().Single(v => v.Name == "olena");
        Assert.Equal(2, olena.Samples);
        Assert.Equal(0.71, olena.Print[0], 2);
        Store.Rename("olena", "Olena K");
        Assert.Equal(2, Store.Load().Single(v => v.Name == "Olena K").Samples);
        Store.Rename("nobody", "x");
        Store.Forget("OLENA k");
        Assert.Equal(["Ivan"], Store.Load().Select(v => v.Name));
        Store.Forget("Ivan");
        Assert.False(File.Exists(File_));
    }

    [Fact]
    public void Renaming_to_a_known_person_joins_the_voices()
    {
        Store.Remember("Olena", [1, 0]);
        Store.Remember("Lena", [0, 1]);
        Store.Rename("Lena", "Olena");
        var one = Assert.Single(Store.Load());
        Assert.Equal(("Olena", 2), (one.Name, one.Samples));
        Assert.Equal(0.71, one.Print[0], 2);
    }

    [Fact]
    public void Suggestions_last_until_answered()
    {
        const string transcript = "[0:00] **Them 1:** a\n\n[0:10] **Them 2:** b";
        List<SavedVoice> voices = [new("Olena", [1, 0])];
        var path = Path.Combine(_dir, "suggestions.json");
        SpeakerSuggestions Reopened() => new(path);
        Assert.False(Reopened().IsChecked("m", voices));
        Reopened().Set("m", new Dictionary<string, string> { ["Them 1"] = "Olena", ["Them 7"] = "Olena" }, voices, relabeled: false);
        Assert.Equal([("Them 1", "Olena")], Reopened().Open("m", transcript, voices));
        Assert.True(Reopened().IsChecked("m", voices));
        Assert.False(Reopened().IsChecked("m", [.. voices, new("Ivan", [0, 1])]));   // somebody new to try
        Assert.Empty(Reopened().Open("m", transcript, []));                          // forgotten
        Assert.Empty(Reopened().Open("m", "[0:00] **Olena:** a", voices));           // named by now

        Reopened().Reject("m", "Them 1", "Olena");
        Assert.Empty(Reopened().Open("m", transcript, voices));
        Reopened().Set("m", new Dictionary<string, string> { ["Them 1"] = "Olena" }, voices, relabeled: false);
        Assert.Empty(Reopened().Open("m", transcript, voices));   // still a no
        Reopened().Set("m", new Dictionary<string, string> { ["Them 1"] = "Olena" }, voices, relabeled: true);
        Assert.Single(Reopened().Open("m", transcript, voices));
    }

    [Fact]
    public void Renaming_a_person_reaches_the_meetings_where_they_speak()
    {
        Directory.CreateDirectory(_dir);
        string Note(string name, string label, string people) => $"---\ntype: meeting\ndate: 2026-12-01 10-00-00\naudio: recordings/{name}\nspeakers: 2\npeople: [{people}]\napp_version: 0.21.0\n---\n\n# {name}\n\n## Transcript\n\n[0:00] **{label}:** hi\n\n## Audio\n";
        File.WriteAllText(Path.Combine(_dir, "A.md"), Note("A", "Olena", "Olena, Ivan"));
        File.WriteAllText(Path.Combine(_dir, "B.md"), Note("B", "Them 1", "Olena"));
        Assert.Equal(1, new MeetingStore(_dir).RenameSpeaker("Olena", "Olha"));
        var a = File.ReadAllText(Path.Combine(_dir, "A.md"));
        Assert.Contains("**Olha:** hi", a);
        Assert.Contains("speakers: 2", a);
        Assert.Equal(["Ivan", "Olha"], NoteFormat.People(a));
        Assert.Equal(["Olena"], NoteFormat.People(File.ReadAllText(Path.Combine(_dir, "B.md"))));   // maybe another Olena
    }

    [Fact]
    public void An_unreadable_file_means_no_voices()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(File_, "junk");
        Assert.Empty(Store.Load());
    }
}

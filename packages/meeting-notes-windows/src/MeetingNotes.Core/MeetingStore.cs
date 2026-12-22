using System.Globalization;

namespace MeetingNotes.Core;

/// <summary>A meeting note on disk, with the bits parsed from its frontmatter.</summary>
public sealed record Meeting(
    string Path,
    string Title,
    DateTime Date,
    int DurationSeconds,
    string AppVersion,
    int SpeakerCount,
    string AudioBase = "");

/// <summary>
/// Reads, writes, lists, renames, and deletes meeting notes (`*.md`) in the
/// configured Obsidian vault folder. C# port of the macOS MeetingStore +
/// RecordingController note I/O; uses <see cref="NoteFormat"/> for the body so
/// notes stay byte-compatible across platforms.
/// </summary>
public sealed class MeetingStore(string meetingsFolder)
{
    // Recording-timestamp format used in note frontmatter (`date:`).
    private const string DateFormat = "yyyy-MM-dd HH-mm-ss";

    /// <summary>Write (or overwrite) a meeting note named <paramref name="title"/>.md. Returns its path.</summary>
    public string WriteNote(
        string title, DateTime date, string audioBase, int durationSeconds,
        int speakerCount, string summary, string transcript, string appVersion,
        string audioExt = "wav", string summaryModel = "", string model = "")
    {
        Directory.CreateDirectory(meetingsFolder);
        var path = NotePath(title);
        // The user's own notes are carried across untouched - re-read at write time,
        // so notes added while a minutes-long run was going (in the app or in
        // Obsidian) aren't overwritten by the finished note.
        var body = NoteFormat.BuildNote(
            title, date.ToString(DateFormat, CultureInfo.InvariantCulture),
            audioBase, durationSeconds, speakerCount, summary, transcript, appVersion,
            audioExt, model: model, summaryModel: summaryModel, personalNotes: ReadPersonalNotes(title),
            people: ReadPeople(title), source: ReadSource(title));
        File.WriteAllText(path, body);
        return path;
    }

    /// <summary>Full path of the note named <paramref name="title"/>.</summary>
    public string NotePath(string title) => Path.Combine(meetingsFolder, Sanitize(title) + ".md");

    /// <summary>
    /// The current title of the note for a recording. Processing takes minutes and the
    /// user can rename the note meanwhile, so callers ask again before each read or
    /// write; using the title from before would leave two notes for one meeting.
    /// </summary>
    public string CurrentTitle(string audioBase, string title)
    {
        var path = NotePath(title);
        var taken = File.Exists(path);
        if (taken)
        {
            // No audio: line means a hand-made or very old note; the name decides.
            var linked = NoteFormat.FrontmatterValue("audio", File.ReadAllText(path));
            if (linked is null || linked == audioBase) return title;
        }
        if (FindNoteByAudio(audioBase, meetingsFolder) is { } moved)
            return Path.GetFileNameWithoutExtension(moved);
        // The name now belongs to another meeting: never write over it.
        return taken ? AudioImport.UniqueName(title, n => File.Exists(NotePath(n))) : title;
    }

    /// <summary>
    /// After a run that was stopped or failed: make sure the recording has a note it can
    /// be re-generated from. A note that already has a real transcript is left alone.
    /// Returns the note's path.
    /// </summary>
    public string KeepForRegenerate(string title, DateTime date, string audioBase, int durationSeconds,
        string placeholder, string appVersion, string audioExt = "wav")
    {
        title = CurrentTitle(audioBase, title);
        var path = NotePath(title);
        if (File.Exists(path) && !NoteFormat.HasPlaceholderTranscript(File.ReadAllText(path))) return path;
        var (summary, summaryModel) = ReadSummary(title);
        return WriteNote(title, date, audioBase, durationSeconds, 0, summary, placeholder, appVersion,
            audioExt, summaryModel);
    }

    /// <summary>The <c>## My notes</c> currently on disk for a meeting ("" when none).</summary>
    public string ReadPersonalNotes(string title)
    {
        var path = NotePath(title);
        return File.Exists(path) ? NoteFormat.ExistingPersonalNotes(File.ReadAllText(path)) : "";
    }

    /// <summary>The note's <c>source:</c> ("import" for an imported file, "" for a recording).</summary>
    public string ReadSource(string title)
    {
        var path = NotePath(title);
        return File.Exists(path) ? NoteFormat.FrontmatterValue("source", File.ReadAllText(path)) ?? "" : "";
    }

    /// <summary>The summary on disk and the model that wrote it ("" when none).</summary>
    public (string Summary, string Model) ReadSummary(string title)
    {
        var path = NotePath(title);
        if (!File.Exists(path)) return ("", "");
        var content = File.ReadAllText(path);
        var summary = NoteFormat.ExtractSummary(content);
        return (summary, summary.Length == 0 ? "" : NoteFormat.FrontmatterValue("summary_model", content) ?? "");
    }

    /// <summary>The participants (<c>people:</c>) currently on disk for a meeting.</summary>
    public List<string> ReadPeople(string title)
    {
        var path = NotePath(title);
        return File.Exists(path) ? NoteFormat.People(File.ReadAllText(path)) : [];
    }

    /// <summary>Write a meeting's participants into its <c>people:</c> frontmatter. False when unchanged.</summary>
    public static bool SavePeople(string notePath, IEnumerable<string> people)
    {
        if (!File.Exists(notePath)) return false;
        var content = File.ReadAllText(notePath);
        var updated = NoteFormat.WithPeople(content, people);
        if (updated == content) return false;
        File.WriteAllText(notePath, updated);
        return true;
    }

    /// <summary>
    /// Write the user's own notes into a meeting's <c>## My notes</c> section,
    /// leaving the rest of the note untouched. Returns false when nothing changed.
    /// </summary>
    public static bool SavePersonalNotes(string notePath, string notes)
    {
        if (!File.Exists(notePath)) return false;
        var content = File.ReadAllText(notePath);
        var updated = NoteFormat.WithPersonalNotes(content, notes);
        if (updated == content) return false;
        File.WriteAllText(notePath, updated);
        return true;
    }

    /// <summary>List meeting notes, newest first by the note's own <c>date:</c> frontmatter.</summary>
    public List<Meeting> List()
    {
        if (!Directory.Exists(meetingsFolder)) return [];
        var meetings = new List<Meeting>();
        foreach (var path in Directory.EnumerateFiles(meetingsFolder, "*.md"))
        {
            var content = File.ReadAllText(path);
            var title = Path.GetFileNameWithoutExtension(path);
            var dur = ParseInt(NoteFormat.FrontmatterValue("duration", content));
            var ver = NoteFormat.FrontmatterValue("app_version", content) ?? "";
            var speakers = ParseInt(NoteFormat.FrontmatterValue("speakers", content));
            var date = ParseDate(NoteFormat.FrontmatterValue("date", content))
                       ?? File.GetLastWriteTime(path);
            meetings.Add(new Meeting(path, title, date, dur, ver, speakers,
                NoteFormat.FrontmatterValue("audio", content) ?? $"recordings/{title}"));
        }
        return meetings.OrderByDescending(m => m.Date).ToList();
    }

    /// <summary>Rename a note's file. Returns the new path, or null on no-op/conflict.</summary>
    public string? Rename(Meeting meeting, string newName)
    {
        var safe = Sanitize(newName);
        if (safe.Length == 0 || safe == meeting.Title) return null;
        var dir = Path.GetDirectoryName(meeting.Path)!;
        var dest = Path.Combine(dir, safe + ".md");
        if (File.Exists(dest)) return null;
        File.Move(meeting.Path, dest);
        // Keep the note's "# H1" heading in step with the filename (mirrors the
        // macOS rename fix) so the old title doesn't linger in the body or leak
        // into a later re-generation.
        try
        {
            var content = File.ReadAllText(dest);
            var updated = NoteFormat.ReplaceFirstHeading(content, safe);
            if (updated != content) File.WriteAllText(dest, updated);
        }
        catch { /* best effort - the rename itself already succeeded */ }
        return dest;
    }

    /// <summary>Delete a note and its linked audio tracks (unless another note still references them).</summary>
    public void Delete(Meeting meeting)
    {
        var dir = Path.GetDirectoryName(meeting.Path)!;
        var content = File.Exists(meeting.Path) ? File.ReadAllText(meeting.Path) : "";
        var audioBase = NoteFormat.FrontmatterValue("audio", content) ?? $"recordings/{meeting.Title}";
        TryDelete(meeting.Path);
        if (FindNoteByAudio(audioBase, dir) is null)
            foreach (var ext in new[] { "system.wav", "mic.wav", "system.m4a", "mic.m4a" })
                TryDelete(Path.Combine(dir, NormalizeRelative(audioBase) + "." + ext));
    }

    /// <summary>Find a note in <paramref name="dir"/> that links the given audio base, if any.</summary>
    internal static string? FindNoteByAudio(string audioBase, string dir)
    {
        if (!Directory.Exists(dir)) return null;
        foreach (var path in Directory.EnumerateFiles(dir, "*.md"))
            if (NoteFormat.FrontmatterValue("audio", File.ReadAllText(path)) == audioBase)
                return path;
        return null;
    }

    /// <summary>
    /// Sanitize a title into a safe note filename stem. Replaces all characters
    /// forbidden on Windows (<c>/ \ : * ? " &lt; &gt; |</c>) with dashes and
    /// strips leading/trailing whitespace.
    /// </summary>
    public static string Sanitize(string name)
    {
        var s = name;
        foreach (var c in new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' })
            s = s.Replace(c, '-');
        return s.Trim();
    }

    private static string NormalizeRelative(string p) => p.Replace('/', Path.DirectorySeparatorChar);

    private static int ParseInt(string? s) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static DateTime? ParseDate(string? s) =>
        DateTime.TryParseExact(s, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : null;

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }
}
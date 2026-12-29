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
    string AudioBase = "",
    // Folder inside the meetings folder ("Clients/Acme"); "" at the top level.
    string Folder = "",
    // The meetings folder itself: what AudioBase is relative to.
    string Root = "")
{
    /// <summary>Participants (<c>people:</c> frontmatter).</summary>
    public IReadOnlyList<string> People { get; init; } = [];

    /// <summary>What the search box looks in (see <see cref="MeetingSearch"/>).</summary>
    internal string SearchText { get; init; } = "";
}

/// <summary>
/// Reads, writes, lists, renames, and deletes meeting notes (`*.md`) in the
/// configured Obsidian vault folder. C# port of the macOS MeetingStore +
/// RecordingController note I/O; uses <see cref="NoteFormat"/> for the body so
/// notes stay byte-compatible across platforms.
/// </summary>
public sealed class MeetingStore(string meetingsFolder)
{
    // Recording-timestamp format used in note frontmatter (`date:`).
    public string Root => meetingsFolder;

    private const string DateFormat = "yyyy-MM-dd HH-mm-ss";

    /// <summary>Write (or overwrite) a meeting note named <paramref name="title"/>.md. Returns its path.</summary>
    public string WriteNote(
        string title, DateTime date, string audioBase, int durationSeconds,
        int speakerCount, string summary, string transcript, string appVersion,
        string audioExt = "wav", string summaryModel = "", string model = "") =>
        WriteNoteAt(NotePath(title), date, audioBase, durationSeconds, speakerCount, summary, transcript,
            appVersion, audioExt, summaryModel, model);

    /// <summary>Write (or overwrite) the meeting note at <paramref name="path"/>, in whichever folder it is.</summary>
    public string WriteNoteAt(
        string path, DateTime date, string audioBase, int durationSeconds,
        int speakerCount, string summary, string transcript, string appVersion,
        string audioExt = "wav", string summaryModel = "", string model = "")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (speakerCount == 0) speakerCount = ReadSpeakerCount(path);
        // The user's own notes are carried across untouched - re-read at write time,
        // so notes added while a minutes-long run was going (in the app or in
        // Obsidian) aren't overwritten by the finished note.
        var body = NoteFormat.BuildNote(
            Path.GetFileNameWithoutExtension(path), date.ToString(DateFormat, CultureInfo.InvariantCulture),
            audioBase, durationSeconds, speakerCount, summary, transcript, appVersion,
            audioExt, model: model, summaryModel: summaryModel, personalNotes: ReadPersonalNotes(path),
            people: ReadPeople(path), source: ReadSource(path), tags: ReadOwnTags(path));
        File.WriteAllText(path, body);
        return path;
    }

    /// <summary>Full path of the note named <paramref name="title"/>.</summary>
    public string NotePath(string title) => Path.Combine(meetingsFolder, Sanitize(title) + ".md");

    /// <summary>
    /// Where the note for a recording is now. Processing takes minutes and the user can
    /// rename the note or move it to a folder meanwhile, so callers ask again before each
    /// read or write; using the path from before would leave two notes for one meeting.
    /// </summary>
    public string CurrentPath(string audioBase, string title)
    {
        var path = NotePath(title);
        if (!File.Exists(path)) return FindNoteByAudio(audioBase, meetingsFolder) ?? path;
        var linked = NoteFormat.FrontmatterValue("audio", File.ReadAllText(path));
        if (linked == audioBase) return path;
        if (FindNoteByAudio(audioBase, meetingsFolder) is { } moved) return moved;
        // No audio: line means a hand-made or very old note; the name decides. Otherwise
        // the name now belongs to another meeting: never write over it.
        return linked is null ? path : NotePath(AudioImport.UniqueName(title, n => File.Exists(NotePath(n))));
    }

    /// <summary>
    /// After a run that was stopped or failed: make sure the recording has a note it can
    /// be re-generated from. A note that already has a real transcript is left alone.
    /// Returns the note's path.
    /// </summary>
    public string KeepForRegenerate(string title, DateTime date, string audioBase, int durationSeconds,
        string placeholder, string appVersion, string audioExt = "wav")
    {
        var path = CurrentPath(audioBase, title);
        if (File.Exists(path) && !NoteFormat.HasPlaceholderTranscript(File.ReadAllText(path))) return path;
        var (summary, summaryModel) = ReadSummary(path);
        return WriteNoteAt(path, date, audioBase, durationSeconds, 0, summary, placeholder, appVersion,
            audioExt, summaryModel);
    }

    /// <summary>The <c>## My notes</c> currently on disk for a meeting ("" when none).</summary>
    public static string ReadPersonalNotes(string path)
    {
        return File.Exists(path) ? NoteFormat.ExistingPersonalNotes(File.ReadAllText(path)) : "";
    }

    /// <summary>The note's <c>source:</c> ("import" for an imported file, "" for a recording).</summary>
    public static string ReadSource(string path)
    {
        return File.Exists(path) ? NoteFormat.FrontmatterValue("source", File.ReadAllText(path)) ?? "" : "";
    }

    /// <summary>The transcript on disk and the model that wrote it ("" when none).</summary>
    public static (string Transcript, string Model) ReadTranscript(string path)
    {
        if (!File.Exists(path)) return ("", "");
        var content = File.ReadAllText(path);
        var transcript = NoteFormat.ExistingTranscript(content);
        return (transcript, transcript.Length == 0 ? "" : NoteFormat.FrontmatterValue("model", content) ?? "");
    }

    /// <summary>The summary on disk and the model that wrote it ("" when none).</summary>
    public static (string Summary, string Model) ReadSummary(string path)
    {
        if (!File.Exists(path)) return ("", "");
        var content = File.ReadAllText(path);
        var summary = NoteFormat.ExtractSummary(content);
        return (summary, summary.Length == 0 ? "" : NoteFormat.FrontmatterValue("summary_model", content) ?? "");
    }

    /// <summary>The participants (<c>people:</c>) currently on disk for a meeting.</summary>
    public static List<string> ReadPeople(string path)
    {
        return File.Exists(path) ? NoteFormat.People(File.ReadAllText(path)) : [];
    }

    /// <summary>How many people besides the user there are, as the user said (<c>speakers:</c>); 0 = not said.</summary>
    public static int ReadSpeakerCount(string path) =>
        File.Exists(path) && int.TryParse(NoteFormat.FrontmatterValue("speakers", File.ReadAllText(path)), out var n) ? n : 0;

    /// <summary>Add participants the note doesn't list yet.</summary>
    public static void AddPeople(string path, IEnumerable<string> names)
    {
        var added = names.ToList();
        if (added.Count > 0) SavePeople(path, ReadPeople(path).Concat(added));
    }

    /// <summary>
    /// Rename speakers and set how many people there are (0 = find out). False when nothing changed.
    /// </summary>
    public static bool SaveSpeakers(string path, IReadOnlyDictionary<string, string> names, int count)
    {
        if (!File.Exists(path)) return false;
        var content = File.ReadAllText(path);
        var updated = NoteFormat.WithSpeakerCount(SpeakerLabels.Rename(content, names), count);
        if (updated == content) return false;
        File.WriteAllText(path, updated);
        return true;
    }

    /// <summary>
    /// Rename a person in every meeting where they are a speaker. A meeting that only lists the name
    /// among its participants is left alone: that can be somebody else. Returns how many changed.
    /// </summary>
    public int RenameSpeaker(string from, string to)
    {
        var changed = 0;
        foreach (var m in List())
            if (SpeakerLabels.Others(ReadTranscript(m.Path).Transcript).Contains(from)
                && SaveSpeakers(m.Path, new Dictionary<string, string> { [from] = to }, ReadSpeakerCount(m.Path))) changed++;
        return changed;
    }

    /// <summary>The tags the user added to the note, to carry across a re-generate.</summary>
    private static List<string> ReadOwnTags(string path) =>
        File.Exists(path) ? NoteFormat.OwnTags(File.ReadAllText(path)) : [];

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

    /// <summary>List meeting notes, in folders too, newest first by the note's own <c>date:</c> frontmatter.</summary>
    public List<Meeting> List()
    {
        var meetings = new List<Meeting>();
        foreach (var (path, folder) in MeetingFolders.Scan(meetingsFolder).Notes)
        {
            var content = File.ReadAllText(path);
            var title = Path.GetFileNameWithoutExtension(path);
            var dur = ParseInt(NoteFormat.FrontmatterValue("duration", content));
            var ver = NoteFormat.FrontmatterValue("app_version", content) ?? "";
            var speakers = ParseInt(NoteFormat.FrontmatterValue("speakers", content));
            var date = ParseDate(NoteFormat.FrontmatterValue("date", content))
                       ?? File.GetLastWriteTime(path);
            var people = NoteFormat.People(content);
            meetings.Add(new Meeting(path, title, date, dur, ver, speakers,
                NoteFormat.FrontmatterValue("audio", content) ?? $"recordings/{title}", folder, meetingsFolder)
                { People = people, SearchText = MeetingSearch.Text(title, folder, people, content) });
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

    // ---- folders ----

    /// <summary>Folders to show, relative to the meetings folder.</summary>
    public List<string> Folders() => MeetingFolders.Scan(meetingsFolder).Folders;

    private string FolderPath(string folder) => Path.Combine(meetingsFolder, NormalizeRelative(folder));

    /// <summary>Create a folder. Returns its path, or null when the name is unusable or taken.</summary>
    public string? CreateFolder(string name, string parent = "")
    {
        if (MeetingFolders.ValidName(name, parent) is not { } valid) return null;
        var folder = MeetingFolders.Join(parent, valid);
        if (Path.Exists(FolderPath(folder))) return null;
        try { Directory.CreateDirectory(FolderPath(folder)); }
        catch (Exception ex) when (IsFileError(ex)) { return null; }
        return folder;
    }

    /// <summary>Rename a folder in place. Returns its new path, or null when that's not possible.</summary>
    public string? RenameFolder(string folder, string name)
    {
        var parent = MeetingFolders.Parent(folder);
        var old = MeetingFolders.Name(folder);
        if (folder.Length == 0 || MeetingFolders.ValidName(name, parent) is not { } valid || valid == old) return null;
        var renamed = MeetingFolders.Join(parent, valid);
        // "acme" -> "Acme" is the same folder on a case-insensitive disk, not a clash.
        if (!valid.Equals(old, StringComparison.OrdinalIgnoreCase) && Path.Exists(FolderPath(renamed))) return null;
        try { Directory.Move(FolderPath(folder), FolderPath(renamed)); }
        catch (Exception ex) when (IsFileError(ex)) { return null; }
        return renamed;
    }

    /// <summary>Delete a folder nothing is in. Never deletes notes.</summary>
    public bool DeleteEmptyFolder(string folder)
    {
        if (folder.Length == 0) return false;
        try
        {
            if (Directory.EnumerateFiles(FolderPath(folder), "*", SearchOption.AllDirectories)
                .Any(f => Path.GetFileName(f) is var n && n != ".DS_Store"
                    && (n.StartsWith('.') || !MeetingFolders.IsClutter(n)))) return false;
            Directory.Delete(FolderPath(folder), recursive: true);
            return true;
        }
        catch (Exception ex) when (IsFileError(ex)) { return false; }
    }

    /// <summary>
    /// Move a meeting's note into <paramref name="folder"/>. If the name is taken there,
    /// the note becomes "name (2)". Returns the new path, or null when nothing moved.
    /// </summary>
    public string? Move(Meeting meeting, string folder)
    {
        if (folder == meeting.Folder) return null;
        // Any other note would drop out of the list down there.
        if (folder.Length > 0 && !MeetingFolders.IsMeeting(meeting.Path)) return null;
        var dir = FolderPath(folder);
        var title = AudioImport.UniqueName(meeting.Title, n => File.Exists(Path.Combine(dir, n + ".md")));
        var dest = Path.Combine(dir, title + ".md");
        try
        {
            File.Move(meeting.Path, dest);
            if (title != meeting.Title)
                File.WriteAllText(dest, NoteFormat.ReplaceFirstHeading(File.ReadAllText(dest), title));
        }
        catch (Exception ex) when (IsFileError(ex)) { return File.Exists(dest) ? dest : null; }
        return dest;
    }

    private static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException;

    /// <summary>Delete a note and its linked audio tracks (unless another note still references them).</summary>
    public void Delete(Meeting meeting)
    {
        var content = File.Exists(meeting.Path) ? File.ReadAllText(meeting.Path) : "";
        var audioBase = NoteFormat.FrontmatterValue("audio", content) ?? $"recordings/{meeting.Title}";
        TryDelete(meeting.Path);
        if (FindNoteByAudio(audioBase, meetingsFolder) is null)
            foreach (var ext in new[] { "system.wav", "mic.wav", "system.m4a", "mic.m4a" })
                TryDelete(Path.Combine(meetingsFolder, NormalizeRelative(audioBase) + "." + ext));
    }

    /// <summary>Find a note in <paramref name="dir"/> or its folders that links the given audio base, if any.</summary>
    internal static string? FindNoteByAudio(string audioBase, string dir)
    {
        foreach (var (path, _) in MeetingFolders.Scan(dir).Notes)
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
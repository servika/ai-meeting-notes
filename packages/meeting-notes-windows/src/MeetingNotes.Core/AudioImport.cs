using System.Globalization;

namespace MeetingNotes.Core;

/// <summary>Where an imported audio file lands in the vault.</summary>
/// <param name="Title">Note title (file name without .md), unique in the folder.</param>
/// <param name="AudioBase">Vault-relative track stem, e.g. "recordings/Meeting 2025-03-04 09-15-00".</param>
/// <param name="NotePath">Full path of the note.</param>
/// <param name="SystemTrack">Full path the converted audio is written to (the "system" track).</param>
/// <param name="MicTrack">Full path of the mic track - never created for an import.</param>
public sealed record ImportPlan(string Title, string AudioBase, string NotePath, string SystemTrack, string MicTrack);

/// <summary>
/// Importing an existing audio file: it becomes an ordinary meeting. The file is
/// converted (by the Audio project) into the vault as the *system* track - one
/// mixed track, no You/Them split - the note says <c>source: import</c>, and the
/// usual pipeline runs. Port of macOS RecordingController+Import.swift.
/// </summary>
public static class AudioImport
{
    /// <summary>Extensions the importer accepts (decoded by Media Foundation).</summary>
    public static readonly string[] Extensions = [".mp3", ".m4a", ".wav", ".aac", ".flac"];

    /// <summary>File-dialog filter for <see cref="Extensions"/>.</summary>
    public static string DialogFilter =>
        "Audio files (MP3, M4A, WAV, AAC, FLAC)|" + string.Join(";", Extensions.Select(e => "*" + e));

    /// <summary>Pick unique note + audio names for an import dated <paramref name="date"/>.</summary>
    public static ImportPlan Plan(string meetingsFolder, string title, DateTime date)
    {
        var stamp = date.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
        var recordings = Path.Combine(meetingsFolder, "recordings");
        var audioName = UniqueName("Meeting " + stamp, n =>
            new[] { "system.wav", "system.m4a", "mic.wav", "mic.m4a" }
                .Any(ext => File.Exists(Path.Combine(recordings, n + "." + ext))));
        var wanted = MeetingStore.Sanitize(title);
        if (wanted.Length == 0) wanted = audioName;
        var noteTitle = UniqueName(wanted, n => File.Exists(Path.Combine(meetingsFolder, n + ".md")));
        return new ImportPlan(
            noteTitle,
            "recordings/" + audioName,
            Path.Combine(meetingsFolder, noteTitle + ".md"),
            Path.Combine(recordings, audioName + ".system.wav"),
            Path.Combine(recordings, audioName + ".mic.wav"));
    }

    /// <summary>The note shown while the file is being converted and processed.</summary>
    public static string PlaceholderNote(ImportPlan plan, DateTime date, IReadOnlyList<string> people,
        string fileName, string appVersion) =>
        NoteFormat.BuildNote(plan.Title, date.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture),
            plan.AudioBase, 0, 0, "", $"_Importing {fileName}…_", appVersion,
            people: people, source: NoteFormat.ImportSource);

    /// <summary><paramref name="name"/>, or "name (2)", "name (3)", … - the first not taken.</summary>
    public static string UniqueName(string name, Func<string, bool> taken)
    {
        if (!taken(name)) return name;
        var n = 2;
        while (taken($"{name} ({n})")) n++;
        return $"{name} ({n})";
    }
}

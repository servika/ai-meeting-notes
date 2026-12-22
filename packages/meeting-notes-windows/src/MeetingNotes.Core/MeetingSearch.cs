using System.Text;

namespace MeetingNotes.Core;

/// <summary>
/// The search box: every word must be found, in any order, in the title, folder,
/// participants, your tags or the note's text. <c>@ann</c> looks at participants only.
/// Same rules as macOS (MeetingSearch.swift).
/// </summary>
public static class MeetingSearch
{
    /// <summary>
    /// What a note is searched by. Leaves out the other properties: with those in, words
    /// like "meeting" or "model" would match every note.
    /// </summary>
    internal static string Text(string title, string folder, IEnumerable<string> people, string content) =>
        Fold(string.Join('\n', [title, folder, .. people, .. NoteFormat.OwnTags(content), NoteFormat.StripFrontmatter(content)]));

    public static bool Matches(string query, Meeting meeting) => Words(query).All(word =>
        word.StartsWith('@')
            ? word == "@" || meeting.People.Any(p => HasWord(p, word[1..]))
            : meeting.SearchText.Contains(word, StringComparison.Ordinal));

    /// <summary>Participants whose name is being typed ("bo", "@bo", "bob sm"), to offer as a filter.</summary>
    public static List<(string Name, int Count)> Suggestions(string query, IEnumerable<Meeting> meetings, int limit = 5)
    {
        var typed = Words(query);
        return typed.Length == 0 ? [] : MeetingPeople.All(meetings)
            .Where(p => typed.All(t => HasWord(p.Name, t.StartsWith('@') ? t[1..] : t))).Take(limit).ToList();
    }

    // One form for letters like й, which can also be written as two characters.
    private static string Fold(string s)
    {
        try { return s.Normalize(NormalizationForm.FormC).ToLowerInvariant(); }
        catch (ArgumentException) { return s.ToLowerInvariant(); }   // broken Unicode in the file
    }

    private static string[] Words(string s) => Fold(s).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static bool HasWord(string name, string start) =>
        start.Length == 0 || Words(name).Any(w => w.StartsWith(start, StringComparison.Ordinal));
}

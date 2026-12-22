namespace MeetingNotes.Core;

/// <summary>
/// Finding meetings by who took part. Names are compared ignoring case, as they are
/// when a note's <c>people:</c> is saved. Same rules as macOS (MeetingPeople.swift).
/// </summary>
public static class MeetingPeople
{
    /// <summary>
    /// Everyone listed in <paramref name="meetings"/>, by name, with how many meetings
    /// they're in. A name in different case is shown as in the first (newest) meeting.
    /// </summary>
    public static List<(string Name, int Count)> All(IEnumerable<Meeting> meetings) =>
        meetings.SelectMany(m => m.People).GroupBy(n => n.ToLowerInvariant())
            .Select(g => (Name: g.First(), Count: g.Count()))
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public static bool TookPart(string person, Meeting meeting) =>
        meeting.People.Any(n => n.ToLowerInvariant() == person.ToLowerInvariant());
}

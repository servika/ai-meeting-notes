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

    /// <summary>
    /// The names to choose from when filling in participants. A name with a separator in it
    /// can't be typed in the comma-separated field either, so it isn't offered.
    /// </summary>
    public static List<string> Choices(IEnumerable<Meeting> meetings) =>
        All(meetings).Select(p => p.Name).Where(n => n.IndexOfAny([',', ';']) < 0).ToList();

    /// <summary>
    /// The participants field after <paramref name="name"/> is picked from the list: added,
    /// or removed when it was there. A started name the pick completes ("Al" → Alice) is replaced.
    /// </summary>
    public static string Toggled(string name, string typed, IReadOnlyCollection<string> choices)
    {
        var people = NoteFormat.ParsePeopleInput(typed);
        bool Same(string a, string b) => a.ToLowerInvariant() == b.ToLowerInvariant();
        if (people.RemoveAll(n => Same(n, name)) == 0)
        {
            if (people.Count > 0 && name.ToLowerInvariant().StartsWith(people[^1].ToLowerInvariant(), StringComparison.Ordinal)
                && !choices.Any(c => Same(c, people[^1])))
                people.RemoveAt(people.Count - 1);
            people.Add(name);
        }
        return string.Join(", ", people);
    }

    public static bool TookPart(string person, Meeting meeting) =>
        meeting.People.Any(n => n.ToLowerInvariant() == person.ToLowerInvariant());
}

using System.Text.RegularExpressions;

namespace MeetingNotes.Core;

/// <summary>One paragraph of a transcript: who says it, from when until the next one starts.</summary>
public sealed record SpeakerTurn(double Start, double End, string Speaker, string Text);

/// <summary>Reads and changes the speaker labels of a note: <c>[0:12] **Them 1:** text</c>.</summary>
public static partial class SpeakerLabels
{
    public const string You = "You";

    /// <summary>A person's name, not one of the labels the app hands out.</summary>
    public static bool IsName(string label) => label.Length > 0 && !GenericPattern().IsMatch(label);

    /// <summary>What was typed as a usable label, or "" when it can't be one.</summary>
    public static string Clean(string name)
    {
        // These would end the label or the participants entry early.
        var clean = SpacePattern().Replace(ForbiddenPattern().Replace(name, " "), " ").Trim();
        if (clean.Length > 60) clean = clean[..60].Trim();
        return IsName(clean) ? clean : "";
    }

    public static List<SpeakerTurn> Turns(string transcript)
    {
        var turns = new List<SpeakerTurn>();
        var speaker = "";
        foreach (var raw in transcript.Split('\n'))
        {
            if (LinePattern().Match(raw.Trim()) is not { Success: true } m) continue;
            if (m.Groups["who"].Success) speaker = m.Groups["who"].Value;
            var start = m.Groups["time"].Value.Split(':').Aggregate(0.0, (t, part) => t * 60 + int.Parse(part));
            if (turns.Count > 0) turns[^1] = turns[^1] with { End = Math.Max(turns[^1].Start, start) };
            turns.Add(new(start, start, speaker, m.Groups["text"].Value));
        }
        // Nothing follows the last one: go by about 2.5 words a second.
        if (turns.Count > 0) turns[^1] = turns[^1] with { End = turns[^1].Start + Math.Max(1, turns[^1].Text.Split(' ').Length / 2.5) };
        return turns.Where(t => t.Speaker.Length > 0).ToList();
    }

    /// <summary>Everyone but "You", in order of appearance.</summary>
    public static List<string> Others(string transcript) =>
        Turns(transcript).Select(t => t.Speaker).Where(s => s != You).Distinct().ToList();

    /// <summary>
    /// The note with speakers renamed: in the transcript, in the summary (which quotes the
    /// labels) and in the participants. All at once, so names can be swapped.
    /// </summary>
    public static string Rename(string content, IReadOnlyDictionary<string, string> names)
    {
        names = names.Where(n => n.Value.Length > 0 && n.Key != n.Value).ToDictionary(n => n.Key, n => n.Value);
        if (names.Count == 0) return content;
        var people = NoteFormat.People(content);
        var at = content.IndexOf("\n## Transcript", StringComparison.Ordinal);
        if (at < 0) return content;
        var end = content.IndexOf("\n## Audio", at, StringComparison.Ordinal);
        if (end < 0) end = content.Length;
        var transcript = LabelPattern().Replace(content[at..end], m =>
            names.TryGetValue(m.Groups["who"].Value, out var name) ? $"{m.Groups["before"].Value}**{name}:**" : m.Value);

        var head = content[..at];
        // The user's own notes are theirs, and a bare "Them" is also just a word.
        var summary = NoteFormat.ExtractSummary(content);
        var quoted = names.Keys.Where(k => k.Any(char.IsAsciiDigit) || IsName(k)).OrderByDescending(k => k.Length).Select(Regex.Escape).ToList();
        if (summary.Length > 0 && quoted.Count > 0 && head.LastIndexOf(summary, StringComparison.Ordinal) is >= 0 and var from)
            head = head[..from]
                + Regex.Replace(summary, $@"(?<!\w)(?:{string.Join('|', quoted)})(?!\w)", m => names.GetValueOrDefault(m.Value, m.Value))
                + head[(from + summary.Length)..];

        var renamed = head + transcript + content[end..];
        var still = Others(NoteFormat.ExtractTranscript(renamed));
        people.RemoveAll(p => names.ContainsKey(p) && !still.Contains(p));
        return NoteFormat.WithPeople(renamed, people.Concat(names.Values));
    }

    /// <summary>The longest stretches of one speaker, clear of the edges where voices overlap.</summary>
    public static List<(double Start, double End)> Samples(string transcript, string speaker, int most = 15) =>
        Turns(transcript).Where(t => t.Speaker == speaker && t.End - t.Start >= 4)
            .OrderByDescending(t => Math.Min(t.End - t.Start, 20)).Take(most)
            .Select(t => (t.Start + 1, Math.Min(t.End - 1, t.Start + 20))).ToList();

    [GeneratedRegex(@"^(?:You|(?:Them|Speaker)(?: \d+)?)$", RegexOptions.IgnoreCase)] private static partial Regex GenericPattern();
    [GeneratedRegex(@"[*:,;\[\]\r\n\t]")] private static partial Regex ForbiddenPattern();
    [GeneratedRegex(@"\s+")] private static partial Regex SpacePattern();
    [GeneratedRegex(@"^\[(?<time>\d+(?::\d{2})+)\]\s*(?:\*\*(?<who>[^*:]+):\*\*\s*)?(?<text>.*)$")] private static partial Regex LinePattern();
    [GeneratedRegex(@"(?<=^|\n)(?<before>\[\d+(?::\d{2})+\] )\*\*(?<who>[^*:\n]+):\*\*")] private static partial Regex LabelPattern();
}

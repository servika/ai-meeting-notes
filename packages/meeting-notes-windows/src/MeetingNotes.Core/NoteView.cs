using System.Text.RegularExpressions;

namespace MeetingNotes.Core;

public enum NoteLineKind { Text, Heading, Bullet, Numbered, Todo, Done, Speech }

/// <summary>
/// One displayable line. <see cref="Marker"/> is the number of a numbered item or
/// the timestamp of a spoken line; <see cref="Speaker"/> is set on speech only
/// ("" when the same speaker continues).
/// </summary>
public sealed record NoteLine(NoteLineKind Kind, string Text, string Marker = "", string Speaker = "");

/// <summary>A <c>## </c> section of a note.</summary>
public sealed record NoteSection(string Title, IReadOnlyList<NoteLine> Lines);

/// <summary>A run of text with its inline formatting.</summary>
public sealed record InlineRun(string Text, bool Bold = false, bool Italic = false, bool Code = false, string? Url = null);

/// <summary>
/// Splits a note into what the Summary and Transcript tabs show. Platform-neutral
/// half of the macOS NoteView; the app turns the result into WPF elements.
/// </summary>
public static partial class NoteView
{
    /// <summary>The summary sections - everything the model wrote except the transcript.</summary>
    public static List<NoteSection> Summary(string content)
    {
        var body = NoteFormat.WithPersonalNotes(NoteFormat.StripFrontmatter(content), "");
        foreach (var marker in new[] { "\n## Transcript", "\n## Audio" })
        {
            var i = body.IndexOf(marker, StringComparison.Ordinal);
            if (i >= 0) { body = body[..i]; break; }
        }

        var sections = new List<NoteSection>();
        var lead = new List<NoteLine>();
        List<NoteLine> current = lead;
        foreach (var raw in body.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                current = [];
                sections.Add(new NoteSection(line[3..].Trim(), current));
            }
            else if (line.StartsWith("# ", StringComparison.Ordinal) && sections.Count == 0) { }  // the title
            else if (line.Length > 0) current.Add(ParseLine(line));
        }
        // Some models answer without any headings; show that instead of an empty tab.
        if (lead.Count > 0) sections.Insert(0, new NoteSection("Summary", lead));
        return sections;
    }

    /// <summary>The transcript, line by line.</summary>
    public static List<NoteLine> Transcript(string content) =>
        NoteFormat.ExtractTranscript(content).Split('\n')
            .Select(l => l.Trim()).Where(l => l.Length > 0).Select(ParseSpeech).ToList();

    internal static NoteLine ParseLine(string line)
    {
        if (HeadingPattern().Match(line) is { Success: true } h) return new(NoteLineKind.Heading, h.Groups[1].Value);
        if (TodoPattern().Match(line) is { Success: true } t)
            return new(t.Groups[1].Value == " " ? NoteLineKind.Todo : NoteLineKind.Done, t.Groups[2].Value);
        if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            return new(NoteLineKind.Bullet, line[2..].Trim());
        if (NumberedPattern().Match(line) is { Success: true } n)
            return new(NoteLineKind.Numbered, n.Groups[2].Value, n.Groups[1].Value + ".");
        return new(NoteLineKind.Text, line);
    }

    internal static NoteLine ParseSpeech(string line)
    {
        var m = SpeechPattern().Match(line);
        return new(NoteLineKind.Speech, m.Groups["text"].Value, m.Groups["time"].Value, m.Groups["who"].Value);
    }

    /// <summary>Split a line on <c>**bold**</c>, <c>*italic*</c>, <c>`code`</c> and <c>[links](url)</c>.</summary>
    public static List<InlineRun> Inline(string text)
    {
        var runs = new List<InlineRun>();
        var at = 0;
        foreach (Match m in InlinePattern().Matches(text))
        {
            if (m.Index > at) runs.Add(new(text[at..m.Index]));
            if (m.Groups["code"].Success) runs.Add(new(m.Groups["code"].Value, Code: true));
            else if (m.Groups["bold"].Success) runs.Add(new(m.Groups["bold"].Value, Bold: true));
            else if (m.Groups["italic"].Success) runs.Add(new(m.Groups["italic"].Value, Italic: true));
            else runs.Add(new(m.Groups["label"].Value, Url: m.Groups["url"].Value));
            at = m.Index + m.Length;
        }
        if (at < text.Length) runs.Add(new(text[at..]));
        return runs;
    }

    [GeneratedRegex(@"^#{1,6}\s+(.+)$")] private static partial Regex HeadingPattern();
    [GeneratedRegex(@"^[-*] \[([ xX])\]\s*(.*)$")] private static partial Regex TodoPattern();
    [GeneratedRegex(@"^(\d+)[.)] (.*)$")] private static partial Regex NumberedPattern();
    // "[1:02:03] **You:** text" - the time and the speaker are each optional. A name the user
    // gave counts only after a time, so other bold text isn't taken for one.
    [GeneratedRegex(@"^(?:\[(?<time>\d+(?::\d{2})+)\]\s*(?:\*\*(?<who>[^*:]+):\*\*\s*)?|\*\*(?<who>You|Them(?: \d+)?|Speaker(?: \d+)?):\*\*\s*)?(?<text>.*)$")]
    private static partial Regex SpeechPattern();
    // Only http(s) links become clickable: the text comes from a model.
    [GeneratedRegex(@"`(?<code>[^`]+)`|\*\*(?<bold>[^*]+)\*\*|(?<![\w*])\*(?<italic>[^\s*](?:[^*]*[^\s*])?)\*(?![\w*])|\[(?<label>[^\]]+)\]\((?<url>https?://[^)\s]+)\)")]
    private static partial Regex InlinePattern();
}

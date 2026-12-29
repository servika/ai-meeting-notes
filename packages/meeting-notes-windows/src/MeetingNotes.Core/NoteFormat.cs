using System.Globalization;
using System.Text;

namespace MeetingNotes.Core;

/// <summary>
/// Builds and parses the Obsidian Markdown note for a meeting. The format is kept
/// byte-for-byte compatible with the macOS app (packages/meeting-engine
/// RecordingController.buildNote / frontmatterValue) so notes are interchangeable
/// across platforms.
/// </summary>
public static partial class NoteFormat
{
    /// <summary>
    /// Build the full note Markdown. <paramref name="audioBase"/> is the
    /// vault-relative recording path stem, e.g. "recordings/Meeting 2026-06-24".
    /// </summary>
    public static string BuildNote(
        string title,
        string date,
        string audioBase,
        int durationSeconds,
        int speakerCount,
        string summary,
        string transcript,
        string appVersion,
        string audioExt = "wav",
        string model = "",
        string summaryModel = "",
        string personalNotes = "",
        IReadOnlyList<string>? people = null,
        string source = "",
        IReadOnlyList<string>? tags = null)
    {
        var audioName = LastPathComponent(audioBase);

        var s = "---\ntype: meeting\n" + TagsFrontmatter(people ?? [], tags ?? []) + "date: " + date + "\naudio: " + audioBase + "\n";
        // Where the audio came from when it wasn't recorded here ("import").
        if (source.Length > 0) s += "source: " + source + "\n";
        if (durationSeconds > 0) s += "duration: " + durationSeconds + "\n";
        if (speakerCount >= 2) s += "speakers: " + speakerCount + "\n";
        // Who took part, as the user listed them (never generated).
        s += PeopleFrontmatter(people ?? []);
        if (!string.IsNullOrEmpty(model)) s += "model: " + model + "\n";
        // Which engine + model wrote the summary ("provider/model"), so summary
        // quality is comparable across engines. Absent when there's no summary.
        if (!string.IsNullOrEmpty(summaryModel)) s += "summary_model: " + summaryModel + "\n";
        s += "app_version: " + appVersion + "\n";
        s += "---\n\n# " + title + "\n\n";
        // The user's own notes come first: they're what the user wrote, and they stay
        // above the model's summary so re-generating never buries them.
        var mine = personalNotes.Trim();
        if (mine.Length > 0) s += PersonalNotesHeading + "\n\n" + mine + "\n\n";
        if (!string.IsNullOrEmpty(summary)) s += summary + "\n\n";
        s += "## Transcript\n\n" + (string.IsNullOrEmpty(transcript) ? NoSpeech : transcript) + "\n";
        s += "\n## Audio\n\n" + AudioSectionBody(audioName, audioExt, source == ImportSource);
        return s;
    }

    /// <summary><c>source:</c> value of a meeting imported from an audio file.</summary>
    public const string ImportSource = "import";

    /// <summary>Transcript label for an imported (single-track) recording.</summary>
    public const string ImportedSpeakerLabel = "Speaker";

    /// <summary>The "## Audio" body: two embeds, one for an import, or the removed note.</summary>
    private static string AudioSectionBody(string audioName, string? audioExt, bool imported)
    {
        if (audioExt is null) return "_Audio removed after transcription to save space._\n";
        // An imported file is one mixed track, stored as the system track.
        if (imported) return "**Recording**\n\n![[" + audioName + ".system." + audioExt + "]]\n";
        return "**You (microphone)**\n\n![[" + audioName + ".mic." + audioExt + "]]\n\n" +
            "**Them (system audio)**\n\n![[" + audioName + ".system." + audioExt + "]]\n";
    }

    /// <summary>
    /// Replace the first top-level heading ("# ...") with "# " + <paramref name="title"/>,
    /// leaving the rest of the note (and its line endings) untouched. Returns the
    /// input unchanged when there is no such heading.
    /// </summary>
    public static string ReplaceFirstHeading(string content, string title)
    {
        var lines = content.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var bare = lines[i].TrimEnd('\r');
            if (bare.StartsWith("# ", StringComparison.Ordinal))
            {
                var cr = lines[i].Length > bare.Length ? "\r" : "";
                lines[i] = "# " + title + cr;
                return string.Join('\n', lines);
            }
        }
        return content;
    }

    /// <summary>
    /// Rewrite a note's "## Audio" section after an audio-retention pass:
    /// <paramref name="audioExt"/> is the new embed extension ("m4a"/"wav"), or
    /// null when the audio was deleted (emits the "removed" placeholder). Returns
    /// the content unchanged if the note has no Audio section.
    /// </summary>
    public static string RewriteAudioSection(string content, string audioName, string? audioExt)
    {
        const string marker = "\n## Audio\n";
        var idx = content.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0) return content;
        var head = content[..(idx + marker.Length)];
        var imported = FrontmatterValue("source", content) == ImportSource;
        return head + "\n" + AudioSectionBody(audioName, audioExt, imported);
    }

    /// <summary>
    /// Read a <c>key: value</c> line from a note's YAML frontmatter block, or null
    /// if the content has no frontmatter or the key is absent.
    /// </summary>
    public static string? FrontmatterValue(string key, string content)
    {
        if (!content.StartsWith("---", StringComparison.Ordinal)) return null;
        var prefix = key + ":";
        var inBlock = false;
        var lines = content.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (i == 0 && line == "---") { inBlock = true; continue; }
            if (inBlock && line == "---") break;
            if (inBlock && line.StartsWith(prefix, StringComparison.Ordinal))
                return line.Substring(prefix.Length).Trim();
        }
        return null;
    }

    /// <summary>The note with its <c>speakers:</c> set, or removed below 2 (as <see cref="BuildNote"/> writes it).</summary>
    public static string WithSpeakerCount(string content, int count)
    {
        var lines = content.Split('\n').ToList();
        if (FrontmatterRange(lines.Select(l => l.TrimEnd('\r')).ToList()) is not var (from, to)) return content;
        var i = FindKey("speakers", lines, from, to);
        if (i >= 0) lines.RemoveAt(i);
        else
        {
            if (count < 2) return content;
            i = FindKey("duration", lines, from, to);
            i = i >= 0 ? i + 1 : to;
        }
        if (count >= 2) lines.Insert(i, "speakers: " + count + (lines[from - 1].EndsWith('\r') ? "\r" : ""));
        return string.Join('\n', lines);
    }

    /// <summary>Extract the summary Markdown (sections between title and Transcript).</summary>
    public static string ExtractSummary(string content)
    {
        var body = StripFrontmatter(content);
        // Cut off everything after the summary. A note whose transcript section is
        // missing still has an Audio section to stop at.
        foreach (var marker in new[] { "\n## Transcript", "\n## Audio" })
        {
            var idx = body.IndexOf(marker, StringComparison.Ordinal);
            if (idx >= 0) { body = body[..idx]; break; }
        }
        // The user's own notes sit above the summary but aren't part of it - they're
        // carried separately and must not be duplicated into a kept summary.
        body = WithPersonalNotes(body, "");
        // Start at the first "## " heading, which skips the leading "# Title" line;
        // a note with no summary sections has nothing to extract.
        var start = body.IndexOf("## ", StringComparison.Ordinal);
        return start < 0 ? "" : body[start..].Trim();
    }

    /// <summary>Extract just the Transcript section body.</summary>
    public static string ExtractTranscript(string content)
    {
        var body = StripFrontmatter(content);
        var start = body.IndexOf("## Transcript", StringComparison.Ordinal);
        if (start < 0) return "";
        var after = body[(start + "## Transcript".Length)..];
        var audioIdx = after.IndexOf("\n## Audio", StringComparison.Ordinal);
        if (audioIdx >= 0) after = after[..audioIdx];
        return after.Trim();
    }

    /// <summary>
    /// True when the transcript is only a stand-in the app wrote ("Recording in
    /// progress…", "Importing…", "Transcription stopped…"), so there is nothing to lose
    /// by replacing it.
    /// </summary>
    public static bool HasPlaceholderTranscript(string content)
    {
        var t = ExtractTranscript(content);
        return t.Length == 0 || PlaceholderStarts.Any(p => t.StartsWith(p, StringComparison.Ordinal));
    }

    /// <summary>The transcript worth keeping: "" for a stand-in or "no speech detected".</summary>
    public static string ExistingTranscript(string content)
    {
        var t = ExtractTranscript(content);
        return HasPlaceholderTranscript(content) || t.StartsWith(NoSpeech, StringComparison.Ordinal) ? "" : t;
    }

    private const string NoSpeech = "_(no speech detected)_";

    private static readonly string[] PlaceholderStarts =
        ["_Recording in progress", "_Importing ", "_Import stopped", "_Transcription stopped", "_Processing failed"];

    public const string RecordingPlaceholder = "_Recording in progress…_";
    public const string StoppedPlaceholder =
        "_Transcription stopped. Open this meeting and click Re-generate to process it._";

    public static string FailedPlaceholder(string error) =>
        $"_Processing failed: {error.ReplaceLineEndings(" ").Trim()} Click Re-generate to try again._";

    // ---- personal notes (## My notes) ----

    /// <summary>
    /// Heading of the section holding what the user wrote during the meeting, as
    /// opposed to what the model wrote. It sits directly under the title, above the
    /// summary, and is never generated - the app only ever carries it across.
    /// Same heading and placement as the macOS app (see NOTE-FORMAT.md).
    /// </summary>
    public const string PersonalNotesHeading = "## My notes";

    /// <summary>The body of the <c>## My notes</c> section ("" when absent).</summary>
    public static string ExistingPersonalNotes(string content)
    {
        var lines = content.Split('\n');
        var start = PersonalNotesIndex(lines);
        if (start < 0) return "";
        var end = SectionEnd(lines, start);
        return string.Join("\n", lines[(start + 1)..end].Select(l => l.TrimEnd('\r'))).Trim();
    }

    /// <summary>
    /// A copy of <paramref name="content"/> whose <c>## My notes</c> section holds
    /// <paramref name="notes"/> - adding the section (under the title, above the
    /// summary) when it's missing, and removing it when the notes are empty.
    /// Everything else is left byte-for-byte alone.
    /// </summary>
    public static string WithPersonalNotes(string content, string notes)
    {
        var body = notes.Replace("\r\n", "\n").Trim();
        var block = body.Length == 0
            ? new List<string>()
            : new List<string> { PersonalNotesHeading, "" }.Concat(body.Split('\n')).Append("").ToList();
        var lines = content.Split('\n').ToList();

        var start = PersonalNotesIndex(lines);
        if (start >= 0)
        {
            var end = SectionEnd(lines, start);
            lines.RemoveRange(start, end - start);
            lines.InsertRange(start, block);
            return string.Join('\n', lines);
        }
        if (block.Count == 0) return content;

        // No section yet: right below the "# Title" (and the blank line under it),
        // falling back to just above the first "## " section, then to the end.
        var h1 = lines.FindIndex(l => l.StartsWith("# ", StringComparison.Ordinal));
        var firstSection = lines.FindIndex(l => l.StartsWith("## ", StringComparison.Ordinal));
        if (h1 >= 0)
        {
            var at = h1 + 1;
            while (at < lines.Count && lines[at].Trim().Length == 0) at++;
            lines.InsertRange(at, block);
        }
        else if (firstSection >= 0)
        {
            lines.InsertRange(firstSection, block);
        }
        else
        {
            while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
            if (lines.Count > 0) lines.Add("");
            lines.AddRange(block);
        }
        return string.Join('\n', lines);
    }

    /// <summary>
    /// Append <c>- [m:ss] text</c> to the <c>## My notes</c> of the note at
    /// <paramref name="path"/>, keeping what's already there. When the note doesn't
    /// exist yet (a recording in progress), <paramref name="stub"/> supplies its
    /// initial content. Written straight to disk so a crash can't lose it.
    /// </summary>
    public static void AppendPersonalNote(string path, string text, double seconds, Func<string> stub)
    {
        var line = text.Trim();
        if (line.Length == 0) return;
        var content = File.Exists(path) ? File.ReadAllText(path) : stub();
        var existing = ExistingPersonalNotes(content);
        var entry = $"- [{Transcriber.Timestamp(seconds)}] {line}";
        var merged = existing.Length == 0 ? entry : existing + "\n" + entry;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, WithPersonalNotes(content, merged));
    }

    private static int PersonalNotesIndex(IList<string> lines)
    {
        for (var i = 0; i < lines.Count; i++)
            if (lines[i].Trim() == PersonalNotesHeading) return i;
        return -1;
    }

    private static int SectionEnd(IList<string> lines, int start)
    {
        var end = start + 1;
        while (end < lines.Count && !lines[end].StartsWith("## ", StringComparison.Ordinal)) end++;
        return end;
    }

    // ---- participants (people: frontmatter) ----
    // A YAML block list - the shape Obsidian's Properties editor writes - kept
    // byte-identical to the macOS app (RecordingController+People.swift).

    public const string PeopleKey = "people";

    /// <summary>The participants in a note's frontmatter (block or flow list, or a scalar).</summary>
    public static List<string> People(string content) => FrontmatterList(PeopleKey, content);

    /// <summary>A list in the frontmatter, however it's written: block, inline or one value.</summary>
    private static List<string> FrontmatterList(string key, string content)
    {
        var lines = content.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (FrontmatterRange(lines) is not var (from, to)) return [];
        var i = FindKey(key, lines, from, to);
        if (i < 0) return [];
        var rest = lines[i][(key.Length + 1)..].Trim();
        var names = new List<string>();
        if (rest.StartsWith('[') && rest.EndsWith(']'))
            names = SplitFlowList(rest[1..^1]);
        else if (rest.Length == 0)
        {
            for (var j = i + 1; j < to; j++)
            {
                var t = lines[j].Trim();
                if (t != "-" && !t.StartsWith("- ", StringComparison.Ordinal)) break;
                names.Add(Unquote(t[1..].Trim()));
            }
        }
        else names.Add(Unquote(rest));
        return NormalizedPeople(names);
    }

    /// <summary>
    /// A copy of <paramref name="content"/> whose frontmatter lists
    /// <paramref name="people"/>: an existing entry is replaced in place, a missing
    /// one added before model:/summary_model:/app_version:, an empty list removes
    /// it. The rest of the note is left untouched.
    /// </summary>
    public static string WithPeople(string content, IEnumerable<string> people)
    {
        people = NormalizedPeople(people);
        content = WithPersonTags(content, People(content), people);
        var lines = content.Split('\n').ToList();
        var bare = lines.Select(l => l.TrimEnd('\r')).ToList();
        if (FrontmatterRange(bare) is not var (from, to)) return content;
        var block = PeopleFrontmatter(NormalizedPeople(people))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();

        var i = FindKey(PeopleKey, bare, from, to);
        if (i >= 0)
        {
            var end = i + 1;
            while (end < to && (bare[end].StartsWith(' ') || bare[end].StartsWith('\t') || bare[end].StartsWith('-'))) end++;
            lines.RemoveRange(i, end - i);
            lines.InsertRange(i, block);
            return string.Join('\n', lines);
        }
        if (block.Count == 0) return content;
        string[] anchors = ["model:", "summary_model:", "app_version:"];
        var at = to;
        for (var k = from; k < to; k++)
            if (anchors.Any(a => bare[k].StartsWith(a, StringComparison.Ordinal))) { at = k; break; }
        lines.InsertRange(at, block);
        return string.Join('\n', lines);
    }

    /// <summary>The frontmatter lines for <paramref name="people"/> ("" when empty).</summary>
    public static string PeopleFrontmatter(IReadOnlyCollection<string> people)
    {
        if (people.Count == 0) return "";
        var sb = new StringBuilder(PeopleKey + ":\n");
        foreach (var p in people) sb.Append("  - ").Append(YamlScalar(p)).Append('\n');
        return sb.ToString();
    }

    /// <summary>Parse what the user typed (comma-, semicolon- or newline-separated).</summary>
    public static List<string> ParsePeopleInput(string text) =>
        NormalizedPeople(text.Split([',', ';', '\n', '\r']));

    /// <summary>Trimmed, non-empty, de-duplicated case-insensitively, order kept.</summary>
    public static List<string> NormalizedPeople(IEnumerable<string> names)
    {
        var seen = new HashSet<string>();
        return names.Select(n => n.Trim())
            .Where(n => n.Length > 0 && seen.Add(n.ToLowerInvariant())).ToList();
    }

    /// <summary>Whisper's initial prompt: the vocabulary hint plus the participants' names.</summary>
    public static string WhisperHint(string vocabulary, IReadOnlyList<string> people)
    {
        var v = vocabulary.Trim();
        var parts = new[] { v, string.Join(", ", people) }.Where(x => x.Length > 0);
        return string.Join(v.EndsWith('.') ? " " : ". ", parts);
    }

    /// <summary>A name as a YAML scalar, double-quoted only when plain would be ambiguous.</summary>
    internal static string YamlScalar(string s)
    {
        const string special = ":#,[]{}\"'\\&*!|>%@`";
        string[] reserved = ["true", "false", "yes", "no", "on", "off", "null", "~"];
        var needsQuotes = s.IndexOfAny(special.ToCharArray()) >= 0
            || s.StartsWith('-') || s.StartsWith('?')
            || reserved.Contains(s.ToLowerInvariant())
            || double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
        return needsQuotes ? "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"" : s;
    }

    private static string Unquote(string s)
    {
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
            return s[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
        if (s.Length >= 2 && s[0] == '\'' && s[^1] == '\'')
            return s[1..^1].Replace("''", "'");
        return s;
    }

    private static List<string> SplitFlowList(string s)
    {
        var items = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        var escaped = false;
        foreach (var c in s)
        {
            if (quote is { } q)
            {
                current.Append(c);
                if (escaped) escaped = false;
                else if (c == '\\' && q == '"') escaped = true;
                else if (c == q) quote = null;
            }
            else if (c is '"' or '\'') { quote = c; current.Append(c); }
            else if (c == ',') { items.Add(Unquote(current.ToString().Trim())); current.Clear(); }
            else current.Append(c);
        }
        items.Add(Unquote(current.ToString().Trim()));
        return items;
    }

    private static (int From, int To)? FrontmatterRange(IList<string> lines)
    {
        if (lines.Count == 0 || lines[0].Trim() != "---") return null;
        for (var i = 1; i < lines.Count; i++)
            if (lines[i].Trim() == "---") return (1, i);
        return null;
    }

    private static int FindKey(string key, IList<string> lines, int from, int to)
    {
        for (var i = from; i < to; i++)
            if (lines[i].StartsWith(key + ":", StringComparison.Ordinal)) return i;
        return -1;
    }

    /// <summary>Strip YAML frontmatter (--- ... ---) from content.</summary>
    public static string StripFrontmatter(string content)
    {
        if (!content.StartsWith("---", StringComparison.Ordinal)) return content;
        var end = content.IndexOf("\n---", 3, StringComparison.Ordinal);
        if (end < 0) return content;
        return content[(end + 4)..];
    }

    /// <summary>Last path component of a "/"-separated stem (no OS path rules).</summary>
    private static string LastPathComponent(string path)
    {
        var idx = path.LastIndexOf('/');
        return idx < 0 ? path : path[(idx + 1)..];
    }
}

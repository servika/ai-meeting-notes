namespace MeetingNotes.Core;

/// <summary>
/// Builds and parses the Obsidian Markdown note for a meeting. The format is kept
/// byte-for-byte compatible with the macOS app (packages/meeting-engine
/// RecordingController.buildNote / frontmatterValue) so notes are interchangeable
/// across platforms.
/// </summary>
public static class NoteFormat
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
        string personalNotes = "")
    {
        var audioName = LastPathComponent(audioBase);

        var s = "---\ntype: meeting\ntags: [meeting]\ndate: " + date + "\naudio: " + audioBase + "\n";
        if (durationSeconds > 0) s += "duration: " + durationSeconds + "\n";
        if (speakerCount >= 2) s += "speakers: " + speakerCount + "\n";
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
        s += "## Transcript\n\n" + (string.IsNullOrEmpty(transcript) ? "_(no speech detected)_" : transcript) + "\n";
        s += "\n## Audio\n\n";
        if (audioExt is not null)
        {
            s += "**You (microphone)**\n\n![[" + audioName + ".mic." + audioExt + "]]\n\n";
            s += "**Them (system audio)**\n\n![[" + audioName + ".system." + audioExt + "]]\n";
        }
        else
        {
            s += "_Audio removed after transcription to save space._\n";
        }
        return s;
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
        var body = "\n";
        if (audioExt is not null)
        {
            body += "**You (microphone)**\n\n![[" + audioName + ".mic." + audioExt + "]]\n\n";
            body += "**Them (system audio)**\n\n![[" + audioName + ".system." + audioExt + "]]\n";
        }
        else
        {
            body += "_Audio removed after transcription to save space._\n";
        }
        return head + body;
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

using System.Globalization;
using System.Text;

namespace MeetingNotes.Core;

// Participants as nested tags, so notes can be found by person in Obsidian (search
// `tag:#person/Bob-Smith`, or the tag pane):
//
//     tags: [meeting, person/Alice, person/Bob-Smith]
//
// `people:` stays the source; the tags follow it. Tags the user added are kept.
// Byte-identical to the macOS app (RecordingController+Tags.swift).
public static partial class NoteFormat
{
    public const string PersonTagPrefix = "person/";

    /// <summary>Tags for <paramref name="people"/>. Tags can't hold spaces or punctuation: those become "-".</summary>
    public static List<string> PersonTags(IEnumerable<string> people) =>
        NormalizedPeople(people.Select(name =>
        {
            var s = new StringBuilder();
            foreach (var r in name.Normalize(NormalizationForm.FormC).EnumerateRunes())
            {
                if (IsWordRune(r)) s.Append(r.ToString());
                else if (s.Length > 0 && s[^1] != '-') s.Append('-');
            }
            var slug = s.ToString().TrimEnd('-');
            return slug.Length == 0 ? "" : PersonTagPrefix + slug;
        }));

    // Letters, marks and numbers: what Swift's CharacterSet.alphanumerics holds.
    private static bool IsWordRune(Rune r) => r.Value == '_' || Rune.GetUnicodeCategory(r) is
        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
        or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
        or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark
        or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber;

    /// <summary>The tags the user added to a note: all but <c>meeting</c> and its participants'.</summary>
    public static List<string> OwnTags(string content)
    {
        var ours = PersonTags(People(content)).Append("meeting").Select(t => t.ToLowerInvariant()).ToHashSet();
        return FrontmatterList("tags", content).Where(t => !ours.Contains(t.ToLowerInvariant())).ToList();
    }

    private static string FlowTags(IEnumerable<string> tags) => "tags: [" + string.Join(", ", tags.Select(YamlScalar)) + "]";

    private static string TagsFrontmatter(IEnumerable<string> people, IEnumerable<string> own) =>
        FlowTags(NormalizedPeople(["meeting", .. own, .. PersonTags(people)])) + "\n";

    /// <summary>
    /// <paramref name="content"/> with its person tags changed from <paramref name="old"/>
    /// participants' to <paramref name="now"/>'s. Keeps every other tag and the list's style;
    /// a list we can't safely rewrite (comments, several lines in brackets) is left alone.
    /// </summary>
    internal static string WithPersonTags(string content, IEnumerable<string> old, IEnumerable<string> now)
    {
        var lines = content.Split('\n').ToList();
        var bare = lines.Select(l => l.TrimEnd('\r')).ToList();
        if (FrontmatterRange(bare) is not var (from, to)) return content;
        var wanted = PersonTags(now);
        var keep = wanted.Select(t => t.ToLowerInvariant()).ToHashSet();
        var drop = PersonTags(old).Select(t => t.ToLowerInvariant()).Where(t => !keep.Contains(t)).ToHashSet();

        var i = FindKey("tags", bare, from, to);
        if (i < 0)
        {
            if (wanted.Count == 0) return content;
            var type = FindKey("type", bare, from, to);
            lines.Insert(type < 0 ? from : type + 1, FlowTags(wanted) + (lines[0].EndsWith('\r') ? "\r" : ""));
            return string.Join('\n', lines);
        }

        var end = i + 1;
        var rest = bare[i]["tags:".Length..].Trim();
        if (rest.Length == 0)
            while (end < to && bare[end].Trim() is var t && (t == "-" || t.StartsWith("- ", StringComparison.Ordinal))) end++;
        if (rest.StartsWith('[') != rest.EndsWith(']') || (!rest.StartsWith('[') && rest.Contains(','))
            || bare.Skip(i).Take(end - i).Any(l => l.Contains(" #", StringComparison.Ordinal))) return content;

        var current = FrontmatterList("tags", content);
        var tags = current.Where(t => !drop.Contains(t.ToLowerInvariant())).ToList();
        var have = tags.Select(t => t.ToLowerInvariant()).ToHashSet();
        tags.AddRange(wanted.Where(t => !have.Contains(t.ToLowerInvariant())));
        if (tags.SequenceEqual(current)) return content;

        var cr = lines[i].EndsWith('\r') ? "\r" : "";
        List<string> block = [];
        if (tags.Count > 0 && rest.Length == 0 && end > i + 1)
        {
            var indent = bare[i + 1][..(bare[i + 1].Length - bare[i + 1].TrimStart().Length)];
            block = [lines[i], .. tags.Select(t => indent + "- " + YamlScalar(t) + cr)];
        }
        else if (tags.Count > 0) block = [FlowTags(tags) + cr];
        lines.RemoveRange(i, end - i);
        lines.InsertRange(i, block);
        return string.Join('\n', lines);
    }
}

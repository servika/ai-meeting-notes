namespace MeetingNotes.Core;

/// <summary>A stretch of the recording where one voice speaks, in seconds.</summary>
public sealed record VoiceSpan(double Start, double End, int Speaker);

/// <summary>Who speaks when, and what each voice sounds like (a unit-length vector).</summary>
public sealed record VoiceAnalysis(List<VoiceSpan> Spans, Dictionary<int, float[]> Prints)
{
    public static readonly VoiceAnalysis Empty = new([], []);
}

/// <summary>
/// Turns the raw groups of voices into the people of a meeting, and puts their labels on
/// the transcript. The thresholds are for TitaNet Small: on real calls the same person
/// scored 0.63-0.97 against themselves, different people mostly below 0.5.
/// </summary>
public static class SpeakerVoices
{
    /// <summary>Two voices this similar are the same person.</summary>
    public const double SamePerson = 0.6;
    /// <summary>A saved voice must beat the next saved person by this much, or nobody is named.</summary>
    public const double ClearLead = 0.1;
    /// <summary>A voice heard for less than this isn't a person of its own: "mm-hm", a cough,
    /// crosstalk. In a short recording it's 5% of the speech instead.</summary>
    public const double MinSeconds = 10;

    public static double Similarity(float[] a, float[] b)
    {
        if (a.Length != b.Length) return -1;
        double dot = 0, aa = 0, bb = 0;
        for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; aa += a[i] * a[i]; bb += b[i] * b[i]; }
        return aa == 0 || bb == 0 ? -1 : dot / Math.Sqrt(aa * bb);
    }

    /// <summary>The weighted average of voice prints, unit length. Null when there are none.</summary>
    public static float[]? Average(IEnumerable<(float[] Print, double Weight)> prints)
    {
        double[]? sum = null;
        foreach (var (p, w) in prints)
        {
            sum ??= new double[p.Length];
            if (p.Length != sum.Length) continue;
            var norm = Math.Sqrt(p.Sum(x => (double)x * x));
            if (norm > 0) for (var i = 0; i < p.Length; i++) sum[i] += p[i] / norm * w;
        }
        if (sum is null) return null;
        var length = Math.Sqrt(sum.Sum(x => x * x));
        return length == 0 ? null : sum.Select(x => (float)(x / length)).ToArray();
    }

    /// <summary>
    /// Join groups that are one person: the engine splits a voice that changes during a call,
    /// and leaves crumbs. <paramref name="count"/> is the number of people the user gave
    /// (below 2 = find out).
    /// </summary>
    public static VoiceAnalysis Tidy(VoiceAnalysis raw, int count = 0)
    {
        // A group without a print never spoke long enough to be told apart.
        var groups = raw.Spans.GroupBy(s => s.Speaker).Where(g => raw.Prints.ContainsKey(g.Key))
            .Select(g => (Ids: new List<int> { g.Key }, Print: raw.Prints[g.Key], Seconds: g.Sum(s => s.End - s.Start)))
            .ToList();
        while (groups.Count > 1)
        {
            var (a, b, similarity) = ClosestPair();
            if (similarity < SamePerson) break;
            Join(a, b);
        }
        var shortest = Math.Min(MinSeconds, groups.Sum(g => g.Seconds) * 0.05);
        while (groups.Count > Math.Max(1, count))
        {
            var least = Enumerable.Range(0, groups.Count).MinBy(i => groups[i].Seconds);
            if (groups[least].Seconds >= shortest) break;
            Join(Enumerable.Range(0, groups.Count).Where(i => i != least)
                .MaxBy(i => Similarity(groups[i].Print, groups[least].Print)), least);
        }
        while (count >= 2 && groups.Count > count)
        {
            var (a, b, _) = ClosestPair();
            Join(a, b);
        }

        var to = groups.SelectMany(g => g.Ids.Select(id => (id, g.Ids[0]))).ToDictionary(p => p.id, p => p.Item2);
        return new(
            raw.Spans.Where(s => to.ContainsKey(s.Speaker)).Select(s => s with { Speaker = to[s.Speaker] }).ToList(),
            groups.ToDictionary(g => g.Ids[0], g => g.Print));

        (int A, int B, double Similarity) ClosestPair()
        {
            var best = (A: 0, B: 1, Similarity: double.MinValue);
            for (var i = 0; i < groups.Count; i++)
                for (var j = i + 1; j < groups.Count; j++)
                    if (Similarity(groups[i].Print, groups[j].Print) is var s && s > best.Similarity) best = (i, j, s);
            return best;
        }

        void Join(int into, int from)
        {
            var (a, b) = (groups[into], groups[from]);
            a.Ids.AddRange(b.Ids);
            groups[into] = (a.Ids, Average([(a.Print, a.Seconds), (b.Print, b.Seconds)]) ?? a.Print, a.Seconds + b.Seconds);
            groups.RemoveAt(from);
        }
    }

    /// <summary>The saved person this voice belongs to, or null when unknown or too close to call.</summary>
    public static string? Match(float[] print, IEnumerable<SavedVoice> saved)
    {
        var ranked = saved.Select(v => (v.Name, Score: Similarity(print, v.Print))).OrderByDescending(v => v.Score).Take(2).ToList();
        if (ranked.Count == 0 || ranked[0].Score < SamePerson) return null;
        return ranked.Count > 1 && ranked[0].Score - ranked[1].Score < ClearLead ? null : ranked[0].Name;
    }

    /// <summary>
    /// The label of each voice: a name the user gave in the earlier <paramref name="transcript"/>,
    /// else "Them 1", "Them 2"… in order of appearance (just "Them" for a single voice).
    /// </summary>
    public static Dictionary<int, string> Labels(VoiceAnalysis voices, string generic, string transcript)
    {
        var before = SpeakerLabels.Turns(transcript);
        var order = voices.Spans.OrderBy(s => s.Start).Select(s => s.Speaker).Distinct().ToList();
        var labels = new Dictionary<int, string>();
        foreach (var id in order)
        {
            var said = new Dictionary<string, double>();
            foreach (var span in voices.Spans.Where(s => s.Speaker == id))
                foreach (var turn in before)
                    if (Overlap(span.Start, span.End, turn.Start, turn.End) is > 0 and var o && turn.Speaker != SpeakerLabels.You)
                        said[turn.Speaker] = said.GetValueOrDefault(turn.Speaker) + o;
            var top = said.OrderByDescending(s => s.Value).FirstOrDefault();
            if (top.Key is not null && SpeakerLabels.IsName(top.Key) && top.Value > said.Values.Sum() / 2) labels[id] = top.Key;
        }
        var number = 0;
        foreach (var id in order.Where(id => !labels.ContainsKey(id)))
            labels[id] = order.Count == 1 ? generic : $"{generic} {++number}";
        return labels;
    }

    /// <summary>
    /// Who the speakers without a name sound like, by label. Only a suggestion: a wrong name in a
    /// note is worse than none, so the user confirms it.
    /// </summary>
    public static Dictionary<string, string> Suggest(
        IEnumerable<(string Label, float[]? Print)> speakers, IReadOnlyCollection<SavedVoice> saved)
    {
        var found = new Dictionary<string, string>();
        foreach (var (label, print) in speakers)
            if (print is not null && !SpeakerLabels.IsName(label) && Match(print, saved) is { } name) found[label] = name;
        return found;
    }

    /// <summary>Give every <paramref name="generic"/> segment the label of the voice heard most during it.</summary>
    public static List<TranscriptSegment> Relabel(
        IEnumerable<TranscriptSegment> segments, string generic, IReadOnlyList<VoiceSpan> spans, IReadOnlyDictionary<int, string> labels)
    {
        return segments.Select(seg =>
        {
            if (seg.Speaker != generic || spans.Count == 0) return seg;
            var heard = spans.GroupBy(s => s.Speaker)
                .Select(g => (g.Key, Seconds: g.Sum(s => Math.Max(0, Overlap(seg.Start, seg.End, s.Start, s.End)))))
                .MaxBy(g => g.Seconds);
            var middle = (seg.Start + seg.End) / 2;
            var id = heard.Seconds > 0 ? heard.Key
                : spans.MinBy(s => Math.Max(0, Math.Max(s.Start - middle, middle - s.End)))!.Speaker;
            return seg with { Speaker = labels.GetValueOrDefault(id, generic) };
        }).ToList();
    }

    /// <summary>
    /// The labels of an earlier transcript, put on a new one by time. Only when the user named
    /// somebody: re-generating without speaker recognition must not lose those names.
    /// </summary>
    public static List<TranscriptSegment> KeepNames(List<TranscriptSegment> segments, string generic, string transcript)
    {
        var turns = SpeakerLabels.Turns(transcript).Where(t => t.Speaker != SpeakerLabels.You).ToList();
        if (!turns.Any(t => SpeakerLabels.IsName(t.Speaker))) return segments;
        var names = turns.Select(t => t.Speaker).Distinct().ToList();
        return Relabel(segments, generic, turns.Select(t => new VoiceSpan(t.Start, t.End, names.IndexOf(t.Speaker))).ToList(),
            names.Select((n, i) => (n, i)).ToDictionary(p => p.i, p => p.n));
    }

    private static double Overlap(double a, double b, double c, double d) => Math.Min(b, d) - Math.Max(a, c);
}

using System.Text.Json;

namespace MeetingNotes.Core;

/// <summary>
/// Who the unnamed speakers of each meeting may be, until the user says yes or no. Names only:
/// the voices themselves aren't kept.
/// </summary>
public sealed class SpeakerSuggestions(string path)
{
    /// <param name="Names">Label → the person it sounds like.</param>
    /// <param name="CheckedWith">The saved voices it was compared to, so a new one is tried too.</param>
    /// <param name="Rejected">"label|name" the user said no to.</param>
    public sealed record Entry(Dictionary<string, string> Names, string CheckedWith, List<string> Rejected);

    private Dictionary<string, Entry>? _all;

    private Dictionary<string, Entry> All
    {
        get
        {
            if (_all is not null) return _all;
            try { if (File.Exists(path)) _all = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path)); }
            catch (Exception ex) { DiagnosticLog.Exception("suggestions: load", ex); }
            return _all ??= [];
        }
    }

    public static string Key(Meeting m) => m.Root + "|" + m.AudioBase;

    /// <summary>Changes whenever a voice is added, improved, renamed or forgotten.</summary>
    public static string Version(IEnumerable<SavedVoice> voices) =>
        string.Join("|", voices.OrderBy(v => v.Name, StringComparer.Ordinal).Select(v => v.Name + ":" + v.Samples));

    /// <summary>The suggestions still open: that label is in the transcript, and that person is still saved.</summary>
    public List<(string Label, string Name)> Open(string key, string transcript, IReadOnlyCollection<SavedVoice> voices)
    {
        if (!All.TryGetValue(key, out var e)) return [];
        return SpeakerLabels.Others(transcript)
            .Where(l => e.Names.TryGetValue(l, out var n) && !e.Rejected.Contains(l + "|" + n) && voices.Any(v => v.Name == n))
            .Select(l => (l, e.Names[l])).ToList();
    }

    public bool IsChecked(string key, IEnumerable<SavedVoice> voices) => All.TryGetValue(key, out var e) && e.CheckedWith == Version(voices);

    /// <summary>
    /// What a comparison found. <paramref name="relabeled"/>: the meeting was processed again, so
    /// its numbers mean other people now and an earlier "no" doesn't count.
    /// </summary>
    public void Set(string key, IReadOnlyDictionary<string, string> names, IEnumerable<SavedVoice> voices, bool relabeled)
    {
        All[key] = new(new(names), Version(voices), relabeled || !All.TryGetValue(key, out var e) ? [] : e.Rejected);
        Save();
    }

    public void Reject(string key, string label, string name)
    {
        if (!All.TryGetValue(key, out var e)) return;
        e.Rejected.Add(label + "|" + name);
        Save();
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(All));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}

using System.Text.Json;

namespace MeetingNotes.Core;

/// <summary>What a named person sounds like, and how many times it was learned.</summary>
public sealed record SavedVoice(string Name, float[] Print, int Samples = 1);

/// <summary>
/// The voices the user asked to remember. A voice print can identify a person, so the file
/// stays on this PC, encrypted for this Windows user, and holds only people the user named.
/// </summary>
public sealed class VoiceStore(string path, Func<string, string> protect, Func<string, string> unprotect)
{
    public List<SavedVoice> Load()
    {
        if (!File.Exists(path)) return [];
        try { return JsonSerializer.Deserialize<List<SavedVoice>>(unprotect(File.ReadAllText(path))) ?? []; }
        // Copied from another account, or damaged: it can't be read, so there are no voices.
        catch (Exception ex) { DiagnosticLog.Exception("voices: load", ex); return []; }
    }

    /// <summary>Learn a person's voice, or improve the one known.</summary>
    public void Remember(string name, float[] print)
    {
        var voices = Load();
        var i = voices.FindIndex(v => Same(v.Name, name) && v.Print.Length == print.Length);
        // Capped, so a voice keeps following a new microphone.
        if (i >= 0)
            voices[i] = new(name, SpeakerVoices.Average([(voices[i].Print, Math.Min(voices[i].Samples, 4)), (print, 1)]) ?? print, voices[i].Samples + 1);
        else
        {
            voices.RemoveAll(v => Same(v.Name, name));
            voices.Add(new(name, print));
        }
        Save(voices);
    }

    /// <summary>Rename a person. If <paramref name="to"/> is already known, the two become one.</summary>
    public void Rename(string from, string to)
    {
        var voices = Load();
        if (voices.Find(v => Same(v.Name, from)) is not { } voice) return;
        voices.Remove(voice);
        if (voices.Find(v => Same(v.Name, to)) is { } other)
        {
            voices.Remove(other);
            voice = new(to, SpeakerVoices.Average([(voice.Print, voice.Samples), (other.Print, other.Samples)]) ?? other.Print, voice.Samples + other.Samples);
        }
        voices.Add(voice with { Name = to });
        Save(voices);
    }

    public void Forget(string name) => Save(Load().Where(v => !Same(v.Name, name)).ToList());

    public void ForgetAll() { if (File.Exists(path)) File.Delete(path); }

    private void Save(List<SavedVoice> voices)
    {
        if (voices.Count == 0) { ForgetAll(); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", protect(JsonSerializer.Serialize(voices)));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}

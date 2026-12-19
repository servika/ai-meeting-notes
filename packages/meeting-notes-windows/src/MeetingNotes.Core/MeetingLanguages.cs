namespace MeetingNotes.Core;

/// <summary>
/// Meeting languages the app names. The picker shows (and accepts) names, whisper
/// and the settings use ISO codes; anything not listed is passed through, since the
/// picker is editable and whisper knows more languages than we list.
/// </summary>
public static class MeetingLanguages
{
    public const string Auto = "auto";

    public static readonly IReadOnlyList<(string Code, string Name)> All =
    [
        ("en", "English"), ("uk", "Ukrainian"), ("pl", "Polish"), ("hr", "Croatian"),
        ("de", "German"), ("fr", "French"), ("es", "Spanish"), ("it", "Italian"),
        ("pt", "Portuguese"), ("nl", "Dutch"), ("cs", "Czech"), ("ro", "Romanian"),
        ("sv", "Swedish"), ("no", "Norwegian"), ("da", "Danish"), ("fi", "Finnish"),
        ("hu", "Hungarian"), ("tr", "Turkish"), ("ru", "Russian"), ("ja", "Japanese"),
        ("ko", "Korean"), ("zh", "Chinese"), ("ar", "Arabic"), ("hi", "Hindi"),
    ];

    /// <summary>The code for a name or code ("Ukrainian", "UK" → "uk"); "auto" when empty.</summary>
    public static string Code(string? language)
    {
        var s = (language ?? "").Trim().ToLowerInvariant();
        if (s.Length == 0) return Auto;
        foreach (var (code, name) in All)
            if (s == code || s == name.ToLowerInvariant()) return code;
        return s;
    }

    /// <summary>Display name for a code; the code itself when it isn't listed.</summary>
    public static string Name(string code)
    {
        foreach (var l in All) if (l.Code == code) return l.Name;
        return code;
    }

    /// <summary>
    /// The whisper model for a language: its override if there is one, else the
    /// default. Under "auto" no language is named, so an override would be silently
    /// skipped - when exactly one exists it's used, as it's almost always the model
    /// the user wants. Port of the macOS AppSettings.modelPath(for:).
    /// </summary>
    public static string ModelFor(
        string language, string defaultModel, IReadOnlyDictionary<string, string> overrides)
    {
        var code = Code(language);
        if (overrides.TryGetValue(code, out var own) && own.Length > 0) return own;
        if (code == Auto)
        {
            var set = overrides.Values.Where(v => v.Length > 0).ToList();
            if (set.Count == 1) return set[0];
        }
        return defaultModel;
    }
}

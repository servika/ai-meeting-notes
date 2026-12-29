namespace MeetingNotes.Core;

/// <summary>Which models suit this PC, and what each whisper model is like.</summary>
public static class ModelAdvice
{
    /// <summary>Installed memory in GB, rounded.</summary>
    public static int SystemRamGB =>
        (int)Math.Round(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1_073_741_824.0);

    /// <summary>
    /// A guess from memory alone, before this PC was tested (<see cref="SpeedTest"/>). Never
    /// suggests full large-v3, unlike macOS: on a processor it takes much longer than the meeting did.
    /// </summary>
    public static string Whisper(int ramGB) => ramGB >= 12 ? "large-v3-turbo" : "small";

    public static string Ollama(int ramGB) =>
        ramGB >= 48 ? "qwen2.5:32b" : ramGB >= 24 ? "qwen2.5:14b" : ramGB >= 12 ? "qwen2.5:7b" : "qwen2.5:3b";

    /// <summary>
    /// The summary model for a PC whose graphics memory is known. Ollama is fast only while the
    /// model and the transcript fit there; without a graphics card anything over 7b crawls.
    /// </summary>
    public static string Ollama(int ramGB, double vramGB) =>
        vramGB >= 30 ? "qwen2.5:32b" : vramGB >= 11.5 ? "qwen2.5:14b" : vramGB >= 5.5 ? "qwen2.5:7b"
        : vramGB >= PcInfo.DedicatedGB ? "qwen2.5:3b" : Ollama(Math.Min(ramGB, 12));

    /// <summary>Local summary models offered for download, the recommended one first.</summary>
    public static IReadOnlyList<string> OllamaSuggestions(int ramGB) =>
        new[] { Ollama(ramGB), "qwen2.5:3b", "qwen2.5:7b", "qwen2.5:14b", "qwen2.5:32b", "llama3.1:8b", "gpt-oss:20b" }
            .Distinct().ToList();

    public static string WhisperInfo(string model) => model switch
    {
        "tiny" => "≈75 MB · fastest, lowest accuracy. Multilingual.",
        "tiny.en" => "≈75 MB · fastest, lowest accuracy. English only.",
        "base" => "≈142 MB · fast, basic accuracy. Multilingual. Good default.",
        "base.en" => "≈142 MB · fast, basic accuracy. English only.",
        "small" => "≈466 MB · good balance of speed and accuracy. Multilingual.",
        "small.en" => "≈466 MB · good balance of speed and accuracy. English only.",
        "medium" => "≈1.5 GB · high accuracy, slower. Multilingual.",
        "medium.en" => "≈1.5 GB · high accuracy, slower. English only.",
        "large-v3" => "≈3.1 GB · best accuracy, slowest. Multilingual - best for Ukrainian.",
        "large-v3-turbo" => "≈1.6 GB · near-large accuracy, much faster. Multilingual - great Ukrainian/speed balance.",
        _ => "Whisper ggml model.",
    };
}

/// <summary>Whether a note is worth re-generating with this version.</summary>
public static class NoteQuality
{
    /// <summary>
    /// The last Windows version that changed what generated notes look like (voice
    /// detection, prompts tuned per model). Bump only when a release does so again -
    /// comparing with the running version flagged every note after every update.
    /// </summary>
    public const string Baseline = "0.11.0";

    public static bool IsOutdated(string appVersion) =>
        appVersion.Length == 0 || UpdateChecker.IsNewer(Baseline, appVersion);
}

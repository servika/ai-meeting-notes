using System.Text.Json;

namespace MeetingNotes.Core;

/// <summary>
/// The app's persisted settings (<c>%APPDATA%/MeetingNotes/settings.json</c>).
/// <para>
/// The initial values here are what a settings file written by an older version
/// means when a key is absent, so an update never changes how an existing setup
/// behaves. New installs start from <see cref="ForNewInstall"/> instead.
/// </para>
/// </summary>
public sealed record AppSettings
{
    public const int EngineNone = 0, EngineOllama = 1, EngineClaude = 2;

    public string Vault { get; init; } = "";
    /// <summary>Folder under <see cref="Vault"/> the notes go to; "" = the vault itself.</summary>
    public string MeetingsSubfolder { get; init; } = "";
    public string Model { get; init; } = "";
    public string Language { get; init; } = "auto";
    public bool Summarize { get; init; } = true;
    public int Engine { get; init; } = EngineNone;
    public string OllamaModel { get; init; } = "qwen2.5:7b";
    public string ClaudeModel { get; init; } = Summarizer.ClaudeDefaultModel;
    /// <summary>The Claude API key, encrypted for this Windows user - never the key itself.</summary>
    public string ClaudeKeyProtected { get; init; } = "";
    public string MicDeviceId { get; init; } = "";
    public int Theme { get; init; }
    /// <summary>0 = keep WAV, 1 = compress to M4A, 2 = delete.</summary>
    public int AudioRetention { get; init; }
    public bool AutoStop { get; init; } = true;
    public bool DetectMeetings { get; init; } = true;
    /// <summary>The single prompt of versions before 0.11 (now <see cref="PromptOverrides"/>).</summary>
    public string CustomPrompt { get; init; } = "";
    public bool DiagnosticLog { get; init; }
    public bool MeetingsAsFolders { get; init; }
    /// <summary>Experimental: search by meaning (<see cref="Core.SmartSearch"/>).</summary>
    public bool SmartSearch { get; init; }
    /// <summary>Experimental: transcribe on the graphics card.</summary>
    public bool UseGpu { get; init; }
    /// <summary>
    /// "Test this PC" saw this card recognize the test recording correctly. Without that it isn't
    /// used: a faulty driver can produce sensible-looking but wrong words, which nothing later catches.
    /// </summary>
    public bool GpuVerified { get; init; }
    /// <summary>Experimental: tell the other participants apart by voice.</summary>
    public bool RecognizeSpeakers { get; init; }
    /// <summary>Remember the voices of people the user names. A separate choice: it's biometric data.</summary>
    public bool RememberVoices { get; init; }
    public List<string>? CollapsedFolders { get; init; }
    public string VocabularyHint { get; init; } = "";
    public Dictionary<string, string>? ModelByLanguage { get; init; }
    public Dictionary<string, string>? PromptOverrides { get; init; }
    /// <summary>The "still running in the tray" hint has been shown.</summary>
    public bool TrayHintShown { get; init; }

    /// <summary>Defaults of a first run - the same as the macOS app's.</summary>
    public static AppSettings ForNewInstall() => new()
    {
        MeetingsSubfolder = MeetingFolder.DefaultSubfolder,
        Engine = EngineOllama,
        AudioRetention = 1,
    };

    /// <summary>
    /// Read settings; first-run defaults when there is no file. A damaged file is set
    /// aside as <c>.bad</c> rather than crashing the app on every launch.
    /// </summary>
    public static AppSettings Load(string path)
    {
        if (!File.Exists(path)) return ForNewInstall();
        try
        {
            var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path));
            if (s is not null) return Migrate(s);
        }
        catch (JsonException ex) { MeetingNotes.Core.DiagnosticLog.Exception("settings: load", ex); }
        try { File.Copy(path, path + ".bad", overwrite: true); } catch { /* best effort */ }
        return ForNewInstall();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Write aside then swap, so a crash mid-write can't leave half a file.
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this));
        File.Move(tmp, path, overwrite: true);
    }

    private static AppSettings Migrate(AppSettings s)
    {
        // "None" used to be a summary engine; it's now the Summarize switch.
        if (s.Engine == EngineNone) s = s with { Engine = EngineOllama, Summarize = false };
        // Before 0.11 there was one prompt for every model: it stays with the one in use.
        if (s.PromptOverrides is null && !string.IsNullOrWhiteSpace(s.CustomPrompt))
            s = s with
            {
                PromptOverrides = new() { [s.ActiveSummaryModel] = s.CustomPrompt },
                CustomPrompt = "",
            };
        return s;
    }

    public string ActiveSummaryModel => (Engine == EngineClaude ? ClaudeModel : OllamaModel).Trim();

    public string RetentionPolicy => AudioRetention switch { 1 => "compressed", 2 => "delete", _ => "original" };
}

/// <summary>Where notes live under the folder the user picked.</summary>
public static class MeetingFolder
{
    public const string DefaultSubfolder = "Meetings";

    /// <summary>The folder notes are written to ("" until a vault is chosen).</summary>
    public static string Resolve(string vault, string subfolder)
    {
        vault = vault.Trim();
        var sub = subfolder.Trim().Trim('/', '\\');
        if (vault.Length == 0 || sub.Length == 0) return vault;
        return Path.Combine(vault, sub);
    }

    /// <summary>
    /// The subfolder to use for a newly picked folder: none when it already holds
    /// meetings or is itself a "Meetings" folder, so existing notes stay visible.
    /// </summary>
    public static string SuggestSubfolder(string vault)
    {
        var name = Path.GetFileName(vault.TrimEnd('/', '\\'));
        if (name.Equals(DefaultSubfolder, StringComparison.OrdinalIgnoreCase)) return "";
        try
        {
            if (Directory.Exists(Path.Combine(vault, DefaultSubfolder))) return DefaultSubfolder;
            if (Directory.EnumerateFiles(vault, "*.md").Any(f =>
                    NoteFormat.FrontmatterValue("type", File.ReadAllText(f)) == "meeting")) return "";
        }
        catch { /* unreadable folder: the default is fine */ }
        return DefaultSubfolder;
    }
}

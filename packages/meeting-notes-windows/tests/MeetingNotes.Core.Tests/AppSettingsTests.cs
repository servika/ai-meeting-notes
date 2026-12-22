namespace MeetingNotes.Core.Tests;

public class AppSettingsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("settings-tests-").FullName;
    private string PathOf => Path.Combine(_dir, "sub", "settings.json");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } GC.SuppressFinalize(this); }

    private AppSettings LoadJson(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf)!);
        File.WriteAllText(PathOf, json);
        return AppSettings.Load(PathOf);
    }

    [Fact]
    public void A_new_install_gets_the_macOS_defaults()
    {
        var s = AppSettings.Load(PathOf);
        Assert.Equal("Meetings", s.MeetingsSubfolder);
        Assert.True(s.Summarize);
        Assert.Equal(AppSettings.EngineOllama, s.Engine);
        Assert.Equal("compressed", s.RetentionPolicy);
        Assert.Equal(10, s.AutoStopMinutes);
    }

    [Fact]
    public void Everything_survives_a_save_and_load()
    {
        var s = AppSettings.ForNewInstall() with
        {
            Vault = "/v", Transcribe = false, Summarize = false, ClaudeKeyProtected = "enc", TrayHintShown = true,
            ModelByLanguage = new() { ["uk"] = "/m" }, PromptOverrides = new() { ["qwen"] = "mine" },
        };
        s.Save(PathOf);
        var back = AppSettings.Load(PathOf);
        Assert.Equal("mine", back.PromptOverrides!["qwen"]);
        Assert.Equal("/m", back.ModelByLanguage!["uk"]);
        Assert.Equal(s with { ModelByLanguage = null, PromptOverrides = null },
            back with { ModelByLanguage = null, PromptOverrides = null });
    }

    [Fact]
    public void An_update_keeps_existing_notes_where_they_are_and_existing_choices()
    {
        // As written by 0.11.0: no subfolder key, summary engine None, keep WAV.
        var s = LoadJson("""{"Vault":"/v","Engine":0,"AudioRetention":0,"AutoStopMinutes":5}""");
        Assert.Equal("", s.MeetingsSubfolder);
        Assert.False(s.Summarize);
        Assert.Equal(AppSettings.EngineOllama, s.Engine);
        Assert.Equal("original", s.RetentionPolicy);
        Assert.Equal(5, s.AutoStopMinutes);
        Assert.True(s.Transcribe);
    }

    [Fact]
    public void The_single_prompt_of_old_versions_stays_with_the_model_in_use()
    {
        var s = LoadJson("""{"Engine":2,"ClaudeModel":"claude-x","CustomPrompt":"mine"}""");
        Assert.Equal("mine", s.PromptOverrides!["claude-x"]);
    }

    [Fact]
    public void A_damaged_file_is_set_aside_instead_of_crashing_the_app()
    {
        var s = LoadJson("{ not json");
        Assert.Equal("Meetings", s.MeetingsSubfolder);
        Assert.Equal("{ not json", File.ReadAllText(PathOf + ".bad"));
    }

    [Fact]
    public void The_subfolder_is_suggested_only_when_it_would_not_hide_existing_meetings()
    {
        Assert.Equal("Meetings", MeetingFolder.SuggestSubfolder(_dir));
        Assert.Equal("", MeetingFolder.SuggestSubfolder(Path.Combine(_dir, "meetings")));

        File.WriteAllText(Path.Combine(_dir, "m.md"), "---\ntype: meeting\n---\n");
        Assert.Equal("", MeetingFolder.SuggestSubfolder(_dir));

        Directory.CreateDirectory(Path.Combine(_dir, "Meetings"));   // e.g. a vault shared with a Mac
        Assert.Equal("Meetings", MeetingFolder.SuggestSubfolder(_dir));
    }

    [Theory]
    [InlineData("", "Meetings", "")]
    [InlineData("/v", "", "/v")]
    [InlineData("/v", " /Work/ ", "/v|Work")]
    public void Resolves_the_notes_folder(string vault, string sub, string expected) =>
        Assert.Equal(expected.Replace("|", Path.DirectorySeparatorChar.ToString()), MeetingFolder.Resolve(vault, sub));
}

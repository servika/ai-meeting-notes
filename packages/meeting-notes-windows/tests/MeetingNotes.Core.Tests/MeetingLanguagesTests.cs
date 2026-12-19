using MeetingNotes.Core;

namespace MeetingNotes.Core.Tests;

public class MeetingLanguagesTests
{
    private static readonly Dictionary<string, string> None = [];

    [Theory]
    [InlineData("Ukrainian", "uk")]
    [InlineData(" UK ", "uk")]
    [InlineData("auto", "auto")]
    [InlineData("", "auto")]
    [InlineData(null, "auto")]
    [InlineData("Greek", "greek")]   // not listed: whisper knows it, pass it on
    public void Code_accepts_names_and_codes(string? input, string code) =>
        Assert.Equal(code, MeetingLanguages.Code(input));

    [Fact]
    public void A_language_uses_its_own_model_and_the_rest_use_the_default()
    {
        var o = new Dictionary<string, string> { ["uk"] = "large.bin", ["pl"] = "small.bin" };
        Assert.Equal("large.bin", MeetingLanguages.ModelFor("Ukrainian", "base.bin", o));
        Assert.Equal("base.bin", MeetingLanguages.ModelFor("English", "base.bin", o));
        Assert.Equal("base.bin", MeetingLanguages.ModelFor("auto", "base.bin", o));
    }

    [Fact]
    public void Auto_uses_the_only_override()
    {
        Assert.Equal("large.bin", MeetingLanguages.ModelFor("auto", "base.bin",
            new Dictionary<string, string> { ["uk"] = "large.bin", ["pl"] = "" }));
        Assert.Equal("base.bin", MeetingLanguages.ModelFor("auto", "base.bin", None));
    }

    [Fact]
    public void The_prompt_is_the_models_own_then_the_tuned_default()
    {
        var mine = new Dictionary<string, string> { ["llama3.1:8b"] = "Mine {{transcript}}" };
        Assert.Equal("Mine {{transcript}}", SummaryPrompts.Resolve("llama3.1:8b", mine, "auto"));
        Assert.Equal(SummaryPrompts.Llama, SummaryPrompts.Resolve("llama3.2", mine, "auto"));
        Assert.Equal(SummaryPrompts.GptOss, SummaryPrompts.Resolve("gpt-oss:20b", None, "auto"));
        Assert.Equal(SummaryPrompts.Default, SummaryPrompts.Resolve("claude-opus-4-8", None, "auto"));
    }

    [Fact]
    public void The_language_slot_is_filled_in()
    {
        Assert.Contains("body text in Ukrainian.", SummaryPrompts.Resolve("qwen2.5:7b", None, "uk"));
        Assert.Contains("body text in the same language as the transcript.", SummaryPrompts.Resolve("qwen2.5:7b", None, "auto"));
        Assert.DoesNotContain("{{language}}", SummaryPrompts.Resolve("qwen2.5:7b", None, "auto"));
    }

    [Theory]
    [InlineData("GptOss")]
    [InlineData("Llama")]
    [InlineData("Qwen")]
    public void Tuned_prompts_keep_the_transcript_slot_and_the_four_sections(string name)
    {
        var p = (string)typeof(SummaryPrompts).GetField(name)!.GetValue(null)!;
        foreach (var s in new[] { "{{transcript}}", "## Short summary", "## Summary", "## Topics discussed", "## Action items" })
            Assert.Contains(s, p);
    }

    [Fact]
    public void Model_display_name_matches_macOS() =>
        Assert.Equal("large-v3-turbo", ModelDownloader.DisplayName("/m/ggml-large-v3-turbo.bin"));
}

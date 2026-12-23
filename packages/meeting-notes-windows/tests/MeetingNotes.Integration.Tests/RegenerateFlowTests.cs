using MeetingNotes.Core;

namespace MeetingNotes.Integration.Tests;

/// <summary>Re-running the pipeline over a meeting that already has a note.</summary>
public class RegenerateFlowTests : VaultFixture
{
    private StubWhisper Whisper(string text) => StubWhisper.Emitting(Dir,
        system: [(0, 2, text)], mic: [(3, 5, "Local side.")]);

    private async Task FirstRunAsync()
    {
        WriteTracks();
        using var ok = StubSummaryServer.Returning("## Short summary\nThe good summary.");
        await RunAsync(Whisper("First pass."), Options(ok));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failed_summary_keeps_the_previous_one_and_its_model(bool emptyInsteadOfError)
    {
        await FirstRunAsync();

        using var bad = emptyInsteadOfError ? StubSummaryServer.Returning("") : StubSummaryServer.Failing();
        var opts = Options(bad) with { Engine = new SummaryEngine.Ollama(bad.Url, "other-model") };
        var result = await RunAsync(Whisper("Second pass."), opts);

        var note = await File.ReadAllTextAsync(NotePath);
        Assert.Contains("The good summary.", note);
        Assert.Contains("Second pass.", note);
        Assert.Equal("ollama/stub-model", NoteFormat.FrontmatterValue("summary_model", note));
        Assert.Contains("Kept the previous summary", result.SummaryWarning);
    }

    [Fact]
    public async Task With_transcribe_off_the_note_is_unchanged()
    {
        await FirstRunAsync();
        var before = await File.ReadAllTextAsync(NotePath);

        using var ok = StubSummaryServer.Returning("unused");
        var result = await RunAsync(Whisper("unused"), Options(ok) with { Transcribe = false });

        Assert.Equal(before, await File.ReadAllTextAsync(NotePath));
        Assert.Contains("Transcribe is off", result.Kept);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task With_summarize_off_or_no_engine_the_summary_and_its_model_stay(bool switchedOff)
    {
        await FirstRunAsync();

        using var ok = StubSummaryServer.Returning("unused");
        var opts = switchedOff ? Options(ok) with { Summarize = false } : Options(ok) with { Engine = null };
        var result = await RunAsync(Whisper("Second pass."), opts);

        var note = await File.ReadAllTextAsync(NotePath);
        Assert.Contains("The good summary.", note);
        Assert.Contains("Second pass.", note);
        Assert.DoesNotContain("First pass.", note);
        Assert.Equal("ollama/stub-model", NoteFormat.FrontmatterValue("summary_model", note));
        Assert.Equal("Kept the previous summary.", result.Kept);
    }

    [Fact]
    public async Task Recognizing_no_speech_leaves_the_note_unchanged()
    {
        await FirstRunAsync();
        var before = await File.ReadAllTextAsync(NotePath);

        using var ok = StubSummaryServer.Returning("unused");
        var result = await RunAsync(StubWhisper.Emitting(Dir, system: [], mic: []), Options(ok));

        Assert.Equal(before, await File.ReadAllTextAsync(NotePath));
        Assert.Contains("No speech recognized", result.Kept);
    }

    [Fact]
    public async Task The_note_names_the_speech_model()
    {
        await FirstRunAsync();
        Assert.Equal("stub", NoteFormat.FrontmatterValue("model", await File.ReadAllTextAsync(NotePath)));
    }

    [Fact]
    public async Task A_compressed_recording_is_decoded_for_whisper_and_keeps_its_links()
    {
        await FirstRunAsync();
        File.Move(SystemTrack, SystemM4A);
        File.Move(MicTrack, MicM4A);

        var whisper = Whisper("From compressed audio.");
        using var ok = StubSummaryServer.Returning("## Short summary\nAgain.");
        var decoded = new List<string>();
        await new MeetingPipeline(
            new WhisperTranscriber(whisper.ExePath, (src, dst) => { lock (decoded) decoded.Add(src); File.Copy(src, dst); }),
            new Summarizer(new HttpClient()), new MeetingStore(Dir))
            .ProcessAsync(SystemM4A, MicM4A, Title, MeetingDate, AudioBase, 60, 0, Options(ok));

        Assert.Equal([MicM4A, SystemM4A], decoded);
        Assert.DoesNotContain(".m4a", whisper.Args);
        var note = await File.ReadAllTextAsync(NotePath);
        Assert.Contains("From compressed audio.", note);
        Assert.Contains("![[Meeting M.system.m4a]]", note);
        Assert.DoesNotContain(".wav]]", note);
    }

    [Fact]
    public async Task Audio_whisper_cannot_read_is_an_error_not_an_empty_transcript()
    {
        await FirstRunAsync();
        var before = await File.ReadAllTextAsync(NotePath);

        using var ok = StubSummaryServer.Returning("unused");
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(StubWhisper.Unreadable(Dir), Options(ok)));
        Assert.Equal(before, await File.ReadAllTextAsync(NotePath));
    }

    [Fact]
    public async Task Voice_detection_is_on_when_its_model_is_bundled()
    {
        WriteTracks();
        var whisper = Whisper("Hi.");
        await new WhisperTranscriber(whisper.ExePath).TranscribeAsync(SystemTrack, ModelPath, "Them");
        Assert.DoesNotContain("--vad", whisper.Args);
        await new WhisperTranscriber(whisper.ExePath, vadModelPath: "silero.bin").TranscribeAsync(SystemTrack, ModelPath, "Them");
        Assert.Contains("--vad --vad-model silero.bin", whisper.Args);
    }

    [Fact]
    public async Task Transcribing_leaves_nothing_behind_in_the_vault()
    {
        await FirstRunAsync();
        Assert.Equal(2, Directory.GetFiles(RecordingsDir).Length);
    }
}

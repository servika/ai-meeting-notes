using MeetingNotes.Core;

namespace MeetingNotes.Integration.Tests;

/// <summary>Transcribing on the graphics card must never cost the user their text.</summary>
public class GpuFlowTests : VaultFixture
{
    private async Task<(string Text, WhisperTranscriber Used)> TranscribeAsync(StubWhisper cpu, string gpuExe, int tracks = 1)
    {
        WriteTracks();
        var t = new WhisperTranscriber(cpu.ExePath, gpuExePath: gpuExe);
        List<TranscriptSegment> segments = [];
        for (var i = 0; i < tracks; i++) segments = await t.TranscribeAsync(SystemTrack, ModelPath, "Them");
        return (string.Join(" ", segments.Select(s => s.Text.Trim())), t);
    }

    [Fact]
    public async Task The_card_does_the_work_when_it_can()
    {
        var cpu = StubWhisper.Emitting(Dir, (0, 1, "from the processor"));
        var (text, used) = await TranscribeAsync(cpu, StubWhisper.OnGpu(Dir, "from the card").ExePath);
        Assert.Equal("from the card", text);
        Assert.Null(used.GpuProblem);
        Assert.Equal("", cpu.Args);
    }

    [Fact]
    public async Task A_crash_falls_back_and_the_card_is_not_tried_again()
    {
        var gpu = StubWhisper.Failing(Dir, "device lost");
        var (text, used) = await TranscribeAsync(StubWhisper.Emitting(Dir, (0, 1, "from the processor")), gpu.ExePath, tracks: 2);
        Assert.Equal("from the processor", text);
        Assert.Contains("device lost", used.GpuProblem);
        Assert.Single(gpu.Args.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task A_program_that_cannot_start_falls_back()
    {
        var (text, used) = await TranscribeAsync(
            StubWhisper.Emitting(Dir, (0, 1, "from the processor")), Path.Combine(Dir, "gone", "whisper-cli.exe"));
        Assert.Equal("from the processor", text);
        Assert.NotNull(used.GpuProblem);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("#######")]
    public async Task Nonsense_from_the_card_is_replaced(string? nonsense)
    {
        var (text, used) = await TranscribeAsync(
            StubWhisper.Emitting(Dir, (0, 1, "from the processor")), StubWhisper.OnGpu(Dir, nonsense).ExePath);
        Assert.Equal("from the processor", text);
        Assert.Equal("the graphics card returned no text", used.GpuProblem);
    }

    [Fact]
    public async Task A_silent_track_is_not_the_cards_fault()
    {
        var (text, used) = await TranscribeAsync(StubWhisper.Silent(Dir), StubWhisper.OnGpu(Dir, null).ExePath);
        Assert.Equal("", text);
        Assert.Null(used.GpuProblem);
    }

    [Fact]
    public async Task No_card_is_reported()
    {
        var (text, used) = await TranscribeAsync(
            StubWhisper.Silent(Dir), StubWhisper.OnGpu(Dir, "read without a card", cardFound: false).ExePath);
        Assert.Equal("read without a card", text);
        Assert.Equal("no supported graphics card was found", used.GpuProblem);
    }

    [Fact]
    public async Task The_speed_test_reports_a_broken_card_instead_of_failing()
    {
        WriteWav(SystemTrack);
        var broken = StubWhisper.Failing(Dir, "device lost");
        var (cpu, gpu, problem, _) = await new SpeedTest(broken.ExePath, broken.ExePath, ModelPath, SystemTrack).RunAsync();
        Assert.Null(cpu);
        Assert.Null(gpu);
        Assert.Contains("device lost", problem);
    }
}

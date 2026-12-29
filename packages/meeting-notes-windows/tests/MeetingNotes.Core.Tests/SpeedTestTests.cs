namespace MeetingNotes.Core.Tests;

public class SpeedTestTests
{
    private static readonly WhisperSpeed Fast = new(0.02, 0.004), Quick = new(0.2, 0.02), Slow = new(3, 0.1);

    private static PcInfo Pc(int ram = 32, double vram = 8) => new("CPU", ram, "Card", vram);
    private static SpeedAdvice Advise(PcInfo pc, WhisperSpeed? cpu, WhisperSpeed? gpu, OllamaSpeed? ollama = null) =>
        SpeedTest.Advise(new(pc, cpu, gpu, null, ollama));

    private const string Log = """
        whisper_backend_init_gpu: device 0: Vulkan0 (type: 2)
        whisper_backend_init_gpu: using Vulkan1 backend
        whisper_backend_init_gpu: gpu name = NVIDIA GeForce RTX 4060 Laptop GPU
        whisper_print_timings:     load time =    77.94 ms
        whisper_print_timings:      mel time =     5.00 ms
        whisper_print_timings:   sample time =    35.00 ms /   137 runs (     0.26 ms per run)
        whisper_print_timings:   encode time =   100.00 ms /     2 runs (    50.00 ms per run)
        whisper_print_timings:   decode time =    10.00 ms /     2 runs (     2.02 ms per run)
        whisper_print_timings:   batchd time =    50.00 ms /   133 runs (     0.54 ms per run)
        whisper_print_timings:   prompt time =     0.00 ms /     1 runs (     0.00 ms per run)
        whisper_print_timings:    total time =   256.07 ms
        """;

    [Fact]
    public void Reads_what_whisper_reports()
    {
        Assert.Equal("Vulkan1", SpeedTest.GpuBackend(Log));
        Assert.Equal("NVIDIA GeForce RTX 4060 Laptop GPU", SpeedTest.GpuName(Log));
        Assert.Equal(new(100, 2, 100), SpeedTest.Timing.Parse(Log));
        Assert.Null(SpeedTest.GpuBackend("whisper_backend_init_gpu: no GPU found"));
        Assert.Null(SpeedTest.Timing.Parse("no timings"));
    }

    [Fact]
    public void Start_up_time_does_not_count()
    {
        // Both runs spent a second preparing the card; only the four extra windows matter.
        var speed = SpeedTest.Between(new(1000 + 2 * 50, 2, 100), new(1000 + 6 * 50, 6, 900), 80);
        Assert.Equal(0.05, speed.EncodePerWindow, 6);
        Assert.Equal(0.01, speed.DecodePerSecond, 6);
        Assert.Throws<InvalidOperationException>(() => SpeedTest.Between(new(100, 2, 1), new(90, 6, 1), 80));
    }

    [Fact]
    public void A_good_card_gets_the_most_accurate_model()
    {
        var a = Advise(Pc(), Slow, Fast);
        Assert.Equal(("large-v3", true), (a.Whisper, a.UseGpu));
        Assert.InRange(a.SecondsPerHour, 60, 15 * 60);
    }

    [Fact]
    public void A_card_too_small_for_it_gets_the_next_one() =>
        Assert.Equal(("large-v3-turbo", true), (Advise(Pc(vram: 4), Slow, Fast).Whisper, Advise(Pc(vram: 4), Slow, Fast).UseGpu));

    [Fact]
    public void Without_a_card_the_processor_decides()
    {
        Assert.Equal(("large-v3-turbo", false), (Advise(Pc(), Quick, null).Whisper, Advise(Pc(), Quick, null).UseGpu));
        Assert.Equal("base", Advise(Pc(), Slow, null).Whisper);
        Assert.Equal("small", Advise(Pc(ram: 8), Quick, null).Whisper);   // no memory for large
    }

    [Fact]
    public void A_card_slower_than_the_processor_is_left_alone() =>
        Assert.False(Advise(Pc(vram: 0), Quick, Slow).UseGpu);

    [Fact]
    public void When_nothing_could_be_timed_memory_decides()
    {
        var a = Advise(Pc(ram: 16), null, null);
        Assert.Equal(("large-v3-turbo", false, 0.0), (a.Whisper, a.UseGpu, a.SecondsPerHour));
    }

    [Fact]
    public void Real_meetings_overrule_the_estimate()
    {
        var result = new SpeedTestResult(Pc(), Slow, Fast, null, null);
        var a = SpeedTest.Advise(result, key => key == "large-v3 (GPU)" ? 0.5 : null);   // half an hour per hour
        Assert.Equal("large-v3-turbo", a.Whisper);
        a = SpeedTest.Advise(result, key => key == "large-v3 (GPU)" ? 0.1 : null);
        Assert.Equal(("large-v3", 360.0, true), (a.Whisper, a.SecondsPerHour, a.Measured));
    }

    [Theory]
    [InlineData(32, 0, "qwen2.5:7b")]
    [InlineData(8, 0, "qwen2.5:3b")]
    [InlineData(16, 4, "qwen2.5:3b")]
    [InlineData(16, 8, "qwen2.5:7b")]
    [InlineData(32, 11.99, "qwen2.5:14b")]
    [InlineData(64, 24, "qwen2.5:14b")]
    [InlineData(64, 32, "qwen2.5:32b")]
    public void Summary_model_follows_graphics_memory(int ram, double vram, string model) =>
        Assert.Equal(model, ModelAdvice.Ollama(ram, vram));

    [Fact]
    public void A_summary_model_that_proved_slow_is_replaced_by_a_smaller_one()
    {
        Assert.Equal("qwen2.5:3b", Advise(Pc(), Quick, null, new("qwen2.5:7b", 3, 0)).Summary);
        Assert.Equal("qwen2.5:7b", Advise(Pc(), Quick, null, new("qwen2.5:7b", 40, 1)).Summary);
        Assert.Equal("qwen2.5:7b", Advise(Pc(), Quick, null, new("llama3.1:8b", 3, 0)).Summary);   // says nothing about it
    }

    [Fact]
    public void The_report_has_the_numbers_a_developer_needs()
    {
        var r = new SpeedTestResult(Pc(), Quick, null, "no supported graphics card was found", new("qwen2.5:7b", 41.26, 0.5));
        var text = SpeedTest.Report(r, SpeedTest.Advise(r), "0.20.0", "Windows 11");
        Assert.Contains("Graphics: Card, 8 GB", text);
        Assert.Contains("Processor: base, 200 ms per window, 20 ms per second of speech", text);
        Assert.Contains("Graphics card: no supported graphics card was found", text);
        Assert.Contains("Ollama qwen2.5:7b: 41.3 tokens/s, 50% on the graphics card", text);
    }

    [Fact]
    public void The_clip_is_repeated_as_one_recording()
    {
        // A WAV with an extra chunk before the audio, as ours has.
        byte[] wav = [.. "RIFF____WAVEfmt "u8, 16, 0, 0, 0, .. new byte[16], .. "LIST"u8, 2, 0, 0, 0, 9, 9, .. "data"u8, 4, 0, 0, 0, 1, 2, 3, 4];
        var twice = SpeedTest.Repeat(wav, 2);
        Assert.Equal(52, twice.Length);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 1, 2, 3, 4 }, twice[44..]);
        Assert.Equal(8, BitConverter.ToInt32(twice, 40));
        Assert.Equal(44, BitConverter.ToInt32(twice, 4));
    }

    [Theory]
    [InlineData("Hello", true)]
    [InlineData("Привіт", true)]
    [InlineData("!!!!!!!", false)]
    public void Nonsense_is_not_words(string text, bool words) =>
        Assert.Equal(words, WhisperTranscriber.HasWords([new TranscriptSegment(0, 1, text, "You")]));
}

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MeetingNotes.Core;

/// <summary>The hardware that decides which models are usable.</summary>
public sealed record PcInfo(string Cpu, int RamGB, string Gpu, double VramGB)
{
    /// <summary>Less than this is a graphics chip that borrows the PC's own memory.</summary>
    public const double DedicatedGB = 3.5;
    public bool HasDedicatedGpu => VramGB >= DedicatedGB;
}

/// <summary>Seconds whisper needs per 30-second window, and for the words in a second of speech.</summary>
public sealed record WhisperSpeed(double EncodePerWindow, double DecodePerSecond);

/// <summary>What the test found out.</summary>
public sealed record SpeedTestResult(PcInfo Pc, WhisperSpeed? Cpu, WhisperSpeed? Gpu, string? GpuProblem, OllamaSpeed? Ollama);

/// <summary>Models that suit this PC. <paramref name="Measured"/>: the time comes from real meetings.</summary>
public sealed record SpeedAdvice(string Whisper, bool UseGpu, double SecondsPerHour, bool Measured, string Summary);

/// <summary>
/// "Test this PC": times the bundled speech recognition on a short built-in clip, on the processor
/// and on the graphics card, and turns that into model recommendations. Only the small "base" model
/// is timed; bigger ones are worked out from it, until real meetings show their true speed.
/// </summary>
public sealed partial class SpeedTest(string cpuExe, string? gpuExe, string modelPath, string clipPath)
{
    public const string Model = "base";
    private static readonly TimeSpan RunLimit = TimeSpan.FromMinutes(2);

    // Cost next to "base": (encoder, decoder), rounded up from timings of all four on an Apple M-series
    // Mac. Bigger models lose less on a graphics card, which has to wait for the processor either way.
    private static readonly Dictionary<string, (double Encode, double Decode)>
        CpuCost = new() { ["large-v3"] = (20, 12), ["large-v3-turbo"] = (20, 2.5), ["small"] = (4, 3), ["base"] = (1, 1) },
        GpuCost = new() { ["large-v3"] = (16, 4), ["large-v3-turbo"] = (14, 1.2), ["small"] = (6, 1.5), ["base"] = (1, 1) };

    // Best quality first, each with the longest acceptable wait for an hour's meeting, in minutes.
    private static readonly (string Model, double Minutes)[] Choices =
        [("large-v3", 15), ("large-v3-turbo", 30), ("small", 45), ("base", double.MaxValue)];

    // Both tracks of a meeting are read, and hard passages are read twice.
    private const double RealMeeting = 1.3;

    /// <summary>Time both devices. A device that fails or is too slow gives null, never an exception.</summary>
    public async Task<(WhisperSpeed? Cpu, WhisperSpeed? Gpu, string? GpuProblem, string? GpuName)> RunAsync(
        IProgress<(double Fraction, string Status)>? progress = null, CancellationToken ct = default)
    {
        var work = Directory.CreateTempSubdirectory("meeting-notes-speed-").FullName;
        try
        {
            var clip = await File.ReadAllBytesAsync(clipPath, ct);
            string shortWav = Path.Combine(work, "short.wav"), longWav = Path.Combine(work, "long.wav");
            await File.WriteAllBytesAsync(shortWav, Repeat(clip, 3), ct);
            await File.WriteAllBytesAsync(longWav, Repeat(clip, 11), ct);
            var extraSeconds = 8 * ClipSeconds(clip);

            WhisperSpeed? gpu = null;
            string? problem = null, gpuName = null;
            if (gpuExe is null) problem = "this build has no graphics card support";
            else
                try
                {
                    progress?.Report((0.1, "Testing the graphics card…"));
                    // The first run prepares the card's programs, which the driver then keeps.
                    var log = (await TimeAsync(gpuExe, shortWav)).Log;
                    gpuName = GpuName(log);
                    if (GpuBackend(log) is null)
                        problem = "no supported graphics card was found";
                    else gpu = await MeasureAsync(gpuExe);
                }
                catch (InvalidOperationException ex) { problem = ex.Message; }
            if (problem is not null) DiagnosticLog.Write("speed test: GPU - " + problem);

            WhisperSpeed? cpu = null;
            try
            {
                progress?.Report((0.5, "Testing the processor…"));
                cpu = await MeasureAsync(cpuExe);
            }
            catch (InvalidOperationException ex) { DiagnosticLog.Exception("speed test: processor", ex); }
            return (cpu, gpu, problem, gpuName);

            // Two lengths: the difference is pure work, without the time it takes to start.
            async Task<WhisperSpeed> MeasureAsync(string exe) =>
                Between((await TimeAsync(exe, shortWav)).Time, (await TimeAsync(exe, longWav)).Time, extraSeconds);

            async Task<(Timing Time, string Log)> TimeAsync(string exe, string wav)
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(RunLimit);
                var output = Path.Combine(work, "out");
                File.Delete(output + ".json");
                string log;
                try
                {
                    log = await WhisperTranscriber.RunAsync(exe,
                        ["-m", modelPath, "-f", wav, "-l", "en", "-oj", "-of", output, "--suppress-nst", "-mc", "0"],
                        null, limit.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new InvalidOperationException("it took too long");
                }
                var text = File.Exists(output + ".json") ? await File.ReadAllTextAsync(output + ".json", ct) : "";
                if (!text.Contains("country", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("the test recording was recognized wrongly");
                return (Timing.Parse(log) ?? throw new InvalidOperationException("no timings were reported"), log);
            }
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { /* best effort */ }
        }
    }

    // ---- advice ----

    /// <summary>
    /// The best model that is quick enough. <paramref name="learned"/> gives the transcription seconds
    /// per second of meeting that real meetings showed for a <see cref="RateKey"/>, when there were any.
    /// </summary>
    public static SpeedAdvice Advise(SpeedTestResult r, Func<string, double?>? learned = null)
    {
        SpeedAdvice? pick = null;
        foreach (var (model, minutes) in Choices)
        {
            var options = new List<SpeedAdvice>();
            if (r.Cpu is not null && (r.Pc.RamGB >= 12 || !model.StartsWith("large"))) options.Add(Option(model, false, r.Cpu));
            if (r.Gpu is not null && FitsGpu(model, r.Pc)) options.Add(Option(model, true, r.Gpu));
            if (options.MinBy(o => o.SecondsPerHour) is not { } best) continue;
            pick = best;
            if (best.SecondsPerHour <= minutes * 60) break;
        }
        // Nothing could be timed: all that's left is the guess from memory.
        return pick ?? new(ModelAdvice.Whisper(r.Pc.RamGB), false, 0, false, Summary(r));

        SpeedAdvice Option(string model, bool gpu, WhisperSpeed speed) =>
            learned?.Invoke(RateKey(model, gpu)) is { } real
                ? new(model, gpu, real * 3600, true, Summary(r))
                : new(model, gpu, SecondsPerHour((gpu ? GpuCost : CpuCost)[model], speed), false, Summary(r));
    }

    public static string RateKey(string model, bool gpu) => gpu ? model + " (GPU)" : model;

    private static double SecondsPerHour((double Encode, double Decode) cost, WhisperSpeed s) =>
        3600 * RealMeeting * (s.EncodePerWindow * cost.Encode / 30 + s.DecodePerSecond * cost.Decode);

    private static bool FitsGpu(string model, PcInfo pc)
    {
        var needs = model switch { "large-v3" => 5, "large-v3-turbo" => 3, _ => 1 };
        return pc.HasDedicatedGpu ? pc.VramGB >= needs : pc.RamGB >= (needs > 1 ? 15 : 7);
    }

    private static string Summary(SpeedTestResult r)
    {
        var best = ModelAdvice.Ollama(r.Pc.RamGB, r.Pc.VramGB);
        // Timed and found too slow to wait for: one size down.
        if (r.Ollama is { TokensPerSecond: < 8 } slow && slow.Model == best)
            return best switch { "qwen2.5:32b" => "qwen2.5:14b", "qwen2.5:14b" => "qwen2.5:7b", _ => "qwen2.5:3b" };
        return best;
    }

    /// <summary>What a tester can send along: hardware and speeds, nothing about their meetings.</summary>
    public static string Report(SpeedTestResult r, SpeedAdvice a, string appVersion, string windows)
    {
        var sb = new StringBuilder();
        void Line(FormattableString s) => sb.AppendLine(s.ToString(CultureInfo.InvariantCulture));
        Line($"AI Meeting Notes {appVersion} - PC test");
        Line($"Windows: {windows}");
        Line($"Processor: {r.Pc.Cpu}");
        Line($"Memory: {r.Pc.RamGB} GB");
        Line($"Graphics: {(r.Pc.Gpu.Length > 0 ? r.Pc.Gpu : "unknown")}, {r.Pc.VramGB:0.#} GB");
        Speed("Processor", r.Cpu, "failed");
        Speed("Graphics card", r.Gpu, r.GpuProblem ?? "failed");
        if (r.Ollama is { } o)
            Line($"Ollama {o.Model}: {o.TokensPerSecond:0.0} tokens/s{(o.OnGpu is { } g ? FormattableString.Invariant($", {g * 100:0}% on the graphics card") : "")}");
        Line($"Advice: {a.Whisper} on the {(a.UseGpu ? "graphics card" : "processor")}, {a.SecondsPerHour / 60:0.0} min per hour{(a.Measured ? " (from real meetings)" : "")}; {a.Summary}");
        return sb.ToString();

        void Speed(string name, WhisperSpeed? s, string problem)
        {
            if (s is null) Line($"{name}: {problem}");
            else Line($"{name}: {Model}, {s.EncodePerWindow * 1000:0} ms per window, {s.DecodePerSecond * 1000:0} ms per second of speech");
        }
    }

    // ---- reading whisper-cli's output ----

    /// <summary>The graphics backend whisper-cli says it uses ("Vulkan0"), or null.</summary>
    internal static string? GpuBackend(string log) =>
        BackendLine().Match(log) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>The card's own name; the line comes from our patch to whisper.cpp.</summary>
    internal static string? GpuName(string log) =>
        NameLine().Match(log) is { Success: true } m ? m.Groups[1].Value.Trim() : null;

    [GeneratedRegex(@"gpu name = (.+)")]
    private static partial Regex NameLine();

    [GeneratedRegex(@"whisper_backend_init_gpu: using (\S+) backend")]
    private static partial Regex BackendLine();

    [GeneratedRegex(@"(encode|mel|sample|decode|batchd|prompt) time =\s*([\d.]+) ms(?: /\s*(\d+) runs)?")]
    private static partial Regex TimingLine();

    internal sealed record Timing(double EncodeMs, int Windows, double OtherMs)
    {
        public static Timing? Parse(string log)
        {
            double encode = 0, other = 0;
            var windows = 0;
            foreach (Match m in TimingLine().Matches(log))
            {
                var ms = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                if (m.Groups[1].Value != "encode") other += ms;
                else (encode, windows) = (ms, int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
            }
            return windows > 0 ? new(encode, windows, other) : null;
        }
    }

    internal static WhisperSpeed Between(Timing few, Timing many, double extraSeconds)
    {
        if (many.Windows <= few.Windows || many.EncodeMs <= few.EncodeMs)
            throw new InvalidOperationException("the timings made no sense");
        return new((many.EncodeMs - few.EncodeMs) / (many.Windows - few.Windows) / 1000,
            Math.Max(0, many.OtherMs - few.OtherMs) / extraSeconds / 1000);
    }

    // ---- the clip: 16 kHz mono 16-bit ----

    /// <summary>The same recording several times over, as one WAV.</summary>
    internal static byte[] Repeat(byte[] wav, int times)
    {
        var (start, length) = Data(wav);
        var result = new byte[44 + length * times];
        wav.AsSpan(0, 36).CopyTo(result);
        "data"u8.CopyTo(result.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), result.Length - 8);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(40), length * times);
        for (var i = 0; i < times; i++) wav.AsSpan(start, length).CopyTo(result.AsSpan(44 + i * length));
        return result;
    }

    internal static double ClipSeconds(byte[] wav) => Data(wav).Length / 32000.0;

    private static (int Start, int Length) Data(byte[] wav)
    {
        for (var at = 12; at + 8 <= wav.Length;)
        {
            var size = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(at + 4));
            if (wav.AsSpan(at, 4).SequenceEqual("data"u8)) return (at + 8, Math.Min(size, wav.Length - at - 8));
            at += 8 + size + (size & 1);
        }
        throw new InvalidDataException("not a WAV file");
    }
}

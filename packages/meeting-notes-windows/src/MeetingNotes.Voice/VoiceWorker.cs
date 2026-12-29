using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using MeetingNotes.Core;
using SherpaOnnx;

namespace MeetingNotes.Voice;

/// <summary>
/// The other end of <see cref="SpeakerRecognizer"/>: <c>speakers|prints wav segmentation-model
/// voice-model [parts]</c>. The answer is one line on stdout, progress goes to stderr.
/// </summary>
public static class VoiceWorker
{
    // How different two parts may be and still count as one voice. Loose, because
    // SpeakerVoices.Tidy joins what is left over using much longer samples.
    private const float Threshold = 0.7f;
    private const double PartSeconds = 10, VoiceSeconds = 120, ShortestPart = 1.5;

    public static int Run(string[] args)
    {
        ExitWithParent();
        try
        {
            var result = args is ["prints", _, _, _, var parts]
                ? JsonSerializer.Serialize(Prints(WavSamples.Read(args[1]), args[3], parts))
                : JsonSerializer.Serialize(Speakers(WavSamples.Read(args[1]), args[2], args[3]));
            Console.Out.WriteLine();   // the engine may have left a line open
            Console.Out.WriteLine(SpeakerRecognizer.ResultPrefix + result);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    // Leaves some of the PC to the user.
    private static int Threads => Math.Clamp(Environment.ProcessorCount / 2, 1, 6);

    public static VoiceAnalysis Speakers(float[] samples, string segmentationModel, string voiceModel)
    {
        if (samples.Length < WavSamples.Rate) return VoiceAnalysis.Empty;
        var config = new OfflineSpeakerDiarizationConfig();
        config.Segmentation.Pyannote.Model = Existing(segmentationModel);
        config.Segmentation.NumThreads = Threads;
        config.Embedding.Model = Existing(voiceModel);
        config.Embedding.NumThreads = Threads;
        config.Clustering.NumClusters = -1;
        config.Clustering.Threshold = Threshold;

        List<VoiceSpan> spans;
        using (var engine = new OfflineSpeakerDiarization(config))
        {
            OfflineSpeakerDiarizationProgressCallback report = (done, total, _) =>
            {
                Console.Error.WriteLine($"progress = {(total > 0 ? done * 95 / total : 0)}%");
                return 0;
            };
            spans = engine.ProcessWithCallback(samples, report, IntPtr.Zero)
                .Select(s => new VoiceSpan(Math.Round(s.Start, 2), Math.Round(s.End, 2), s.Speaker)).ToList();
            GC.KeepAlive(report);
        }

        using var voices = Extractor(voiceModel);
        var prints = new Dictionary<int, float[]>();
        foreach (var speaker in spans.GroupBy(s => s.Speaker))
            if (Print(voices, samples, speaker.Select(s => (s.Start, s.End))) is { } print) prints[speaker.Key] = print;
        return new(spans, prints);
    }

    /// <param name="parts">"start-end,start-end;start-end": the parts of each voice.</param>
    public static List<float[]?> Prints(float[] samples, string voiceModel, string parts)
    {
        using var voices = Extractor(voiceModel);
        return parts.Split(';').Select(voice => Print(voices, samples, voice.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('-'))
            .Select(p => (double.Parse(p[0], CultureInfo.InvariantCulture), double.Parse(p[1], CultureInfo.InvariantCulture))))).ToList();
    }

    /// <summary>One voice from its longest parts. Parts unlike the rest (someone else cut in) are left out.</summary>
    private static float[]? Print(SpeakerEmbeddingExtractor voices, float[] samples, IEnumerable<(double Start, double End)> parts)
    {
        var prints = new List<(float[] Print, double Weight)>();
        double used = 0;
        foreach (var (start, end) in parts.OrderByDescending(p => p.End - p.Start))
        {
            var seconds = Math.Min(end - start, PartSeconds);
            if (seconds < ShortestPart || used >= VoiceSeconds) break;
            var from = (int)(start * WavSamples.Rate);
            var to = Math.Min(samples.Length, from + (int)(seconds * WavSamples.Rate));
            if (to - from < ShortestPart * WavSamples.Rate) continue;
            using var stream = voices.CreateStream();
            stream.AcceptWaveform(WavSamples.Rate, samples[from..to]);
            stream.InputFinished();
            if (!voices.IsReady(stream)) continue;
            prints.Add((voices.Compute(stream), seconds));
            used += seconds;
        }
        if (SpeakerVoices.Average(prints) is not { } all) return null;
        var alike = prints.Where(p => SpeakerVoices.Similarity(p.Print, all) >= 0.5).ToList();
        return alike.Count == 0 ? all : SpeakerVoices.Average(alike);
    }

    private static SpeakerEmbeddingExtractor Extractor(string model)
    {
        var config = new SpeakerEmbeddingExtractorConfig { Model = Existing(model), NumThreads = Threads };
        return new(config);
    }

    // The engine crashes on a missing file instead of saying so.
    private static string Existing(string path) =>
        File.Exists(path) ? path : throw new FileNotFoundException("missing model: " + Path.GetFileName(path));

    /// <summary>If the app is closed or killed, this must not go on for minutes (or block an update).</summary>
    private static void ExitWithParent()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("MEETING_NOTES_PARENT"), out var id)) return;
        new Thread(() =>
        {
            try { using var parent = Process.GetProcessById(id); parent.WaitForExit(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { /* already gone */ }
            Environment.Exit(3);
        }) { IsBackground = true }.Start();
    }
}

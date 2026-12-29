using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace MeetingNotes.Core;

/// <summary>
/// Runs the voice engine (MeetingNotes.Voice) in a process of its own, like whisper: it can be
/// stopped at once, gives its memory back, and can't take the app down with it.
/// </summary>
/// <param name="command">The program and its leading arguments; the app starts itself.</param>
/// <param name="decodeToWav">Decodes (source, destination) into a 16 kHz mono WAV.</param>
public sealed class SpeakerRecognizer(
    IReadOnlyList<string> command, string segmentationModel, string voiceModel, Action<string, string>? decodeToWav = null)
{
    /// <summary>The app's argument that makes it the voice engine.</summary>
    public const string WorkerArgument = "--voice-worker";
    /// <summary>Starts the output line that holds the answer; the engine may print other lines.</summary>
    public const string ResultPrefix = "RESULT ";

    /// <summary>Who speaks when. <paramref name="people"/> below 2 = find out how many there are.</summary>
    public async Task<VoiceAnalysis> AnalyzeAsync(string track, int people = 0, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var json = await RunAsync(track, "speakers", [], progress, ct);
        return SpeakerVoices.Tidy(JsonSerializer.Deserialize<VoiceAnalysis>(json) ?? VoiceAnalysis.Empty, people);
    }

    /// <summary>
    /// What each voice sounds like, given the parts of the recording where it speaks; null for one
    /// that there's too little of.
    /// </summary>
    public async Task<List<float[]?>> PrintsAsync(
        string track, IReadOnlyList<IReadOnlyList<(double Start, double End)>> voices, CancellationToken ct = default)
    {
        if (voices.All(v => v.Count == 0)) return voices.Select(_ => (float[]?)null).ToList();
        var list = string.Join(';', voices.Select(parts =>
            string.Join(',', parts.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Start:0.##}-{p.End:0.##}")))));
        return JsonSerializer.Deserialize<List<float[]?>>(await RunAsync(track, "prints", [list], null, ct)) ?? [];
    }

    private async Task<string> RunAsync(string track, string task, string[] more, IProgress<double>? progress, CancellationToken ct)
    {
        string? decoded = null;
        try
        {
            if (decodeToWav is not null && !WavSamples.IsReady(track))
            {
                decoded = Path.Combine(Path.GetTempPath(), $"meeting-notes-voice-{Guid.NewGuid():N}.wav");
                await Task.Run(() => decodeToWav(track, decoded), ct);
                track = decoded;
            }
            return await StartAsync([task, track, segmentationModel, voiceModel, .. more], progress, ct);
        }
        finally
        {
            if (decoded is not null) try { File.Delete(decoded); } catch { /* best effort */ }
        }
    }

    private async Task<string> StartAsync(string[] args, IProgress<double>? progress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(command[0])
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in command.Skip(1).Concat(args)) psi.ArgumentList.Add(a);
        psi.Environment["MEETING_NOTES_PARENT"] = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);

        using var proc = new Process { StartInfo = psi };
        proc.Start();
        var output = proc.StandardOutput.ReadToEndAsync(ct);
        var errors = ReadErrorsAsync(proc.StandardError, progress, ct);
        try
        {
            await Task.WhenAll(output, errors);
            await proc.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw;
        }
        var result = output.Result.Split('\n').LastOrDefault(l => l.StartsWith(ResultPrefix, StringComparison.Ordinal));
        if (proc.ExitCode == 0 && result is not null) return result[ResultPrefix.Length..].Trim();
        var said = errors.Result.Trim();
        throw new InvalidOperationException($"the voice engine stopped (code {proc.ExitCode})"
            + (said.Length == 0 ? "" : ": " + (said.Length > 300 ? said[^300..] : said)));
    }

    private static async Task<string> ReadErrorsAsync(StreamReader stderr, IProgress<double>? progress, CancellationToken ct)
    {
        var said = new System.Text.StringBuilder();
        while (await stderr.ReadLineAsync(ct) is { } line)
            if (WhisperTranscriber.ProgressFraction(line) is { } p) progress?.Report(p);
            else said.AppendLine(line);
        return said.ToString();
    }
}

/// <summary>The two models of speaker recognition, downloaded when it's switched on.</summary>
public static class SpeakerModels
{
    public sealed record File(string Name, string Url, long Bytes, string Sha256);

    /// <summary>pyannote segmentation 3.0 (MIT): where a voice starts, stops and changes.</summary>
    public static readonly File Segmentation = new("pyannote-segmentation-3.0.onnx",
        "https://huggingface.co/csukuangfj/sherpa-onnx-pyannote-segmentation-3-0/resolve/main/model.onnx",
        5992913, "220ad67ca923bef2fa91f2390c786097bf305bceb5e261d4af67b38e938e1079");

    /// <summary>NVIDIA TitaNet Small (NeMo, Apache-2.0): what a voice sounds like.</summary>
    public static readonly File Voice = new("titanet-small.onnx",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/nemo_en_titanet_small.onnx",
        40_257_283, "ad4a1802485d8b34c722d2a9d04249662f2ece5d28a7a039063ca22f515a789e");

    public static string PathIn(string folder, File model) => Path.Combine(folder, "speakers", model.Name);

    public static bool Installed(string folder) =>
        new[] { Segmentation, Voice }.All(m => new FileInfo(PathIn(folder, m)) is { Exists: true } f && f.Length == m.Bytes);

    public static async Task DownloadAsync(HttpClient http, string folder, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        File[] models = [Segmentation, Voice];
        long done = 0, total = models.Sum(m => m.Bytes);
        foreach (var model in models)
        {
            var path = PathIn(folder, model);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var part = path + ".part";
            try
            {
                using var response = await http.GetAsync(model.Url, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var from = await response.Content.ReadAsStreamAsync(ct))
                await using (var to = System.IO.File.Create(part))
                {
                    var buffer = new byte[81920];
                    int n;
                    while ((n = await from.ReadAsync(buffer, ct)) > 0)
                    {
                        hash.AppendData(buffer, 0, n);
                        await to.WriteAsync(buffer.AsMemory(0, n), ct);
                        progress?.Report(Math.Min(1, (double)(done += n) / total));
                    }
                }
                if (Convert.ToHexString(hash.GetHashAndReset()) is var got && !got.Equals(model.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("the download is damaged - try again");
                System.IO.File.Move(part, path, overwrite: true);
            }
            finally { if (System.IO.File.Exists(part)) System.IO.File.Delete(part); }
        }
    }
}

/// <summary>Reads the 16 kHz mono 16-bit WAV that the recorder writes and the importer converts to.</summary>
public static class WavSamples
{
    public const int Rate = 16000;

    public static bool IsReady(string path)
    {
        try { using var f = System.IO.File.OpenRead(path); return Open(f) is not null; }
        catch (Exception ex) when (ex is IOException or EndOfStreamException) { return false; }
    }

    public static float[] Read(string path)
    {
        using var f = System.IO.File.OpenRead(path);
        var bytes = Open(f) ?? throw new InvalidDataException("not a 16 kHz mono WAV: " + Path.GetFileName(path));
        var samples = new float[bytes / 2];
        var buffer = new byte[1 << 16];
        for (var at = 0; at < samples.Length;)
        {
            var n = f.ReadAtLeast(buffer.AsSpan(0, (int)Math.Min(buffer.Length, (samples.Length - at) * 2L)), 2, throwOnEndOfStream: false) / 2;
            if (n == 0) break;
            for (var i = 0; i < n; i++) samples[at++] = BitConverter.ToInt16(buffer, i * 2) / 32768f;
            // An odd byte count would shift every later sample.
            f.Position = f.Position / 2 * 2;
        }
        return samples;
    }

    /// <summary>Goes to the samples and returns their size in bytes; null for any other format.</summary>
    private static long? Open(FileStream f)
    {
        var r = new BinaryReader(f);
        if (f.Length < 44 || new string(r.ReadChars(4)) != "RIFF") return null;
        r.ReadInt32();
        if (new string(r.ReadChars(4)) != "WAVE") return null;
        var ok = false;
        while (f.Position + 8 <= f.Length)
        {
            var id = new string(r.ReadChars(4));
            long size = r.ReadUInt32();
            // A recording cut short by a crash says 0 or more than there is.
            if (id == "data") return ok ? (size == 0 ? f.Length - f.Position : Math.Min(size, f.Length - f.Position)) : null;
            var next = f.Position + size + size % 2;
            if (id == "fmt ")
            {
                int format = r.ReadUInt16(), channels = r.ReadUInt16(), rate = r.ReadInt32();
                r.ReadInt32(); r.ReadUInt16();
                ok = format is 1 or 0xFFFE && channels == 1 && rate == Rate && r.ReadUInt16() == 16;
            }
            f.Position = next;
        }
        return null;
    }
}

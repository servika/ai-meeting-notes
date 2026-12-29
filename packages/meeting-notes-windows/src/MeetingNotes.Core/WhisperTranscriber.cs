using System.ComponentModel;
using System.Diagnostics;

namespace MeetingNotes.Core;

/// <summary>
/// Runs the bundled whisper.cpp CLI (`whisper-cli.exe`) on a 16 kHz mono WAV and
/// parses its `-oj` JSON into tagged segments. The capture step already produces
/// 16 kHz mono tracks, so no resampling is needed here. Process invocation is
/// cross-platform; only the bundled binary is Windows-specific.
/// </summary>
/// <param name="whisperExePath">The whisper-cli executable.</param>
/// <param name="decodeToWav">Decodes (source, destination) into a 16 kHz mono WAV, for
/// tracks whisper-cli can't read itself - a compressed recording's M4A.</param>
/// <param name="vadModelPath">Silero VAD model; when given, whisper skips non-speech,
/// which is faster and avoids text invented over silence.</param>
/// <param name="gpuExePath">The build of whisper-cli that uses the graphics card, when that is
/// switched on. Whatever goes wrong with it, the track is transcribed on the processor instead.</param>
public sealed class WhisperTranscriber(
    string whisperExePath, Action<string, string>? decodeToWav = null, string? vadModelPath = null,
    string? gpuExePath = null)
{
    /// <summary>Why the graphics card wasn't used although it was asked for; null when it worked.</summary>
    public string? GpuProblem { get; private set; }

    /// <summary>
    /// Transcribe one WAV, tagging every segment with <paramref name="speaker"/>.
    /// A silent track yields zero segments rather than an error.
    /// </summary>
    public async Task<List<TranscriptSegment>> TranscribeAsync(
        string wavPath, string modelPath, string speaker,
        string language = "auto", CancellationToken ct = default, string prompt = "",
        IProgress<double>? progress = null)
    {
        if (!File.Exists(modelPath))
            throw new InvalidOperationException($"whisper model not found: {modelPath}");

        // Work in a scratch folder: nothing is left behind in the vault, and a JSON
        // from an earlier run can't be mistaken for this one's output.
        var work = Path.Combine(Path.GetTempPath(), "meeting-notes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            return await TranscribeInAsync(work, wavPath, modelPath, speaker, language, ct, prompt, progress);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch { /* best effort */ }
        }
    }

    private async Task<List<TranscriptSegment>> TranscribeInAsync(
        string work, string wavPath, string modelPath, string speaker,
        string language, CancellationToken ct, string prompt, IProgress<double>? progress)
    {
        if (decodeToWav is not null && !AudioRetention.IsWav(wavPath))
        {
            var decoded = Path.Combine(work, Path.GetFileNameWithoutExtension(wavPath) + ".wav");
            await Task.Run(() => decodeToWav(wavPath, decoded), ct);
            wavPath = decoded;
        }
        if (gpuExePath is not null && GpuProblem is null)
        {
            try
            {
                var (found, log) = await RunOnceAsync(gpuExePath, "gpu");
                var usedGpu = SpeedTest.GpuBackend(log) is not null;
                if (!usedGpu) GpuProblem = "no supported graphics card was found";
                if (HasWords(found)) return found;
                // Nothing recognized: a silent track, or a card that computes nonsense. The processor tells.
                var checkedOnCpu = (await RunOnceAsync(whisperExePath, "cpu")).Segments;
                if (HasWords(checkedOnCpu)) GpuProblem ??= "the graphics card returned no text";
                if (GpuProblem is not null) DiagnosticLog.Write("whisper: GPU not used - " + GpuProblem);
                return checkedOnCpu;
            }
            catch (InvalidOperationException ex) when (GpuProblem is null)
            {
                GpuProblem = ex.Message;
                DiagnosticLog.Exception("whisper: GPU, using the processor instead", ex);
            }
        }
        return (await RunOnceAsync(whisperExePath, "transcript")).Segments;

        async Task<(List<TranscriptSegment> Segments, string Log)> RunOnceAsync(string exe, string name)
        {
            var outBase = Path.Combine(work, name);
            var jsonPath = outBase + ".json";

            var args = new List<string>
            {
                "-m", modelPath, "-f", wavPath, "-l", language,
                "-oj", "-pp", "-of", outBase, "--suppress-nst",
                // Disable context conditioning to prevent repetition loops on long
                // recordings (port of macOS 0.37.1 fix).
                "-mc", "0",
            };
            if (vadModelPath is not null) args.AddRange(["--vad", "--vad-model", vadModelPath]);
            var hint = prompt.Trim();
            if (hint.Length > 0)
                // Bias spelling/vocabulary across the whole recording, not just the start
                // (port of the macOS vocabulary hint).
                args.AddRange(["--prompt", hint, "--carry-initial-prompt"]);
            var stderr = await RunAsync(exe, args, progress, ct);

            if (!File.Exists(jsonPath))
            {
                // whisper-cli exited 0 but produced no JSON: treat the track as silent
                // (no speech) and return no segments, matching the macOS app. A genuine
                // failure is already surfaced by RunAsync throwing on a non-zero exit,
                // so one silent track never fails the whole note. Some whisper-cli builds
                // also exit 0 when they couldn't read the audio: that one is an error.
                if (stderr.Contains("failed to read audio", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"whisper-cli couldn't read {Path.GetFileName(wavPath)}");
                DiagnosticLog.Write($"whisper: no speech output for the {speaker} track");
                return ([], stderr);
            }
            return (Transcriber.ParseSegments(await File.ReadAllTextAsync(jsonPath, ct), speaker), stderr);
        }
    }

    /// <summary>False for nothing, and for the "!!!!" some graphics cards produce.</summary>
    internal static bool HasWords(IEnumerable<TranscriptSegment> segments) =>
        segments.Any(s => s.Text.Any(char.IsLetter));

    private const int FileNotFound = 2;   // ERROR_FILE_NOT_FOUND, and ENOENT
    private const int DllNotFound = unchecked((int)0xC0000135);   // STATUS_DLL_NOT_FOUND

    /// <summary>Returns what the process wrote to stderr; throws when it fails.</summary>
    internal static async Task<string> RunAsync(string exe, IReadOnlyList<string> args,
        IProgress<double>? progress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // Only the graphics card build reads this. With the KHR_coopmat shortcut, a driver gave wrong
        // but sensible-looking words (Mesa 26.3, seen in CI). NVIDIA's own coopmat2 isn't affected.
        psi.Environment["GGML_VK_DISABLE_COOPMAT"] = "1";

        using var proc = new Process { StartInfo = psi };
        try { proc.Start(); }
        catch (Win32Exception ex)
        {
            DiagnosticLog.Exception($"whisper: start {exe}", ex);
            throw new InvalidOperationException(ex.NativeErrorCode == FileNotFound
                ? "The speech recognition program (whisper-cli) is missing. Install AI Meeting Notes again. "
                    + "If it goes missing again, check whether your antivirus removed it."
                : $"The speech recognition program (whisper-cli) couldn't start: {ex.Message.TrimEnd('.')}. "
                    + "Your antivirus may be blocking it.", ex);
        }

        // Read stdout and stderr concurrently to prevent pipe-buffer deadlocks.
        // whisper-cli writes progress/logs to both streams; if either fills the
        // OS pipe buffer (~4 KB) while nobody is reading, the process blocks on
        // write and WaitForExitAsync hangs forever.
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = ReadStderrAsync(proc.StandardError, progress, ct);
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask);
            await proc.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // Stop means stop: otherwise whisper keeps the CPU busy to the end.
            try { proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw;
        }
        if (proc.ExitCode == DllNotFound)
            throw new InvalidOperationException(
                "The speech recognition program (whisper-cli) can't start because some of its files are missing. "
                + "Install AI Meeting Notes again.");
        if (proc.ExitCode != 0)
        {
            var stderr = stderrTask.Result;
            var tail = stderr.Length > 400 ? stderr[^400..] : stderr;
            throw new InvalidOperationException($"whisper-cli exited {proc.ExitCode}: {tail}");
        }
        return stderrTask.Result;
    }

    // whisper-cli reports "progress = NN%" lines on stderr (with -pp).
    private static async Task<string> ReadStderrAsync(
        StreamReader stderr, IProgress<double>? progress, CancellationToken ct)
    {
        var all = new System.Text.StringBuilder();
        while (await stderr.ReadLineAsync(ct) is { } line)
        {
            all.AppendLine(line);
            if (ProgressFraction(line) is { } p) progress?.Report(p);
        }
        return all.ToString();
    }

    internal static double? ProgressFraction(string line)
    {
        const string key = "progress =";
        var i = line.LastIndexOf(key, StringComparison.Ordinal);
        if (i < 0) return null;
        var digits = new string(line[(i + key.Length)..].TrimStart().TakeWhile(char.IsAsciiDigit).ToArray());
        return int.TryParse(digits, out var n) ? Math.Clamp(n / 100.0, 0, 1) : null;
    }
}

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
public sealed class WhisperTranscriber(
    string whisperExePath, Action<string, string>? decodeToWav = null, string? vadModelPath = null)
{
    /// <summary>
    /// Transcribe one WAV, tagging every segment with <paramref name="speaker"/>.
    /// A silent track yields zero segments rather than an error.
    /// </summary>
    public async Task<List<TranscriptSegment>> TranscribeAsync(
        string wavPath, string modelPath, string speaker,
        string language = "auto", CancellationToken ct = default, string prompt = "")
    {
        if (!File.Exists(modelPath))
            throw new InvalidOperationException($"whisper model not found: {modelPath}");

        // Work in a scratch folder: nothing is left behind in the vault, and a JSON
        // from an earlier run can't be mistaken for this one's output.
        var work = Path.Combine(Path.GetTempPath(), "meeting-notes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            return await TranscribeInAsync(work, wavPath, modelPath, speaker, language, ct, prompt);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch { /* best effort */ }
        }
    }

    private async Task<List<TranscriptSegment>> TranscribeInAsync(
        string work, string wavPath, string modelPath, string speaker,
        string language, CancellationToken ct, string prompt)
    {
        if (decodeToWav is not null && !AudioRetention.IsWav(wavPath))
        {
            var decoded = Path.Combine(work, Path.GetFileNameWithoutExtension(wavPath) + ".wav");
            await Task.Run(() => decodeToWav(wavPath, decoded), ct);
            wavPath = decoded;
        }
        var outBase = Path.Combine(work, "transcript");
        var jsonPath = outBase + ".json";

        var args = new List<string>
        {
            "-m", modelPath, "-f", wavPath, "-l", language,
            "-oj", "-of", outBase, "--suppress-nst",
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
        var stderr = await RunAsync(whisperExePath, args, ct);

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
            return [];
        }
        return Transcriber.ParseSegments(await File.ReadAllTextAsync(jsonPath, ct), speaker);
    }

    /// <summary>Returns what the process wrote to stderr; throws when it fails.</summary>
    private static async Task<string> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi };
        proc.Start();

        // Read stdout and stderr concurrently to prevent pipe-buffer deadlocks.
        // whisper-cli writes progress/logs to both streams; if either fills the
        // OS pipe buffer (~4 KB) while nobody is reading, the process blocks on
        // write and WaitForExitAsync hangs forever.
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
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
        if (proc.ExitCode != 0)
        {
            var stderr = stderrTask.Result;
            var tail = stderr.Length > 400 ? stderr[^400..] : stderr;
            throw new InvalidOperationException($"whisper-cli exited {proc.ExitCode}: {tail}");
        }
        return stderrTask.Result;
    }
}
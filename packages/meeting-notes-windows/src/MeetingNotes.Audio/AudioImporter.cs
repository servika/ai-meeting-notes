using NAudio.MediaFoundation;
using NAudio.Wave;

namespace MeetingNotes.Audio;

/// <summary>
/// Decodes an existing audio file (MP3, M4A, WAV, AAC, FLAC - whatever Media
/// Foundation reads) into the 16 kHz mono 16-bit WAV whisper uses, as the
/// imported meeting's single track. See <see cref="MeetingNotes.Core.AudioImport"/>.
/// </summary>
public static class AudioImporter
{
    private static readonly WaveFormat WhisperFormat = new(16000, 16, 1);

    /// <summary>
    /// Convert <paramref name="source"/> into <paramref name="destination"/> and
    /// return its length in seconds. Throws when the file can't be decoded or holds
    /// no audio; a partial output is removed. The source file is only read.
    /// </summary>
    public static int ConvertToWhisperWav(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        try
        {
            MediaFoundationApi.Startup();
            using (var reader = new MediaFoundationReader(source))
            using (var resampler = new MediaFoundationResampler(reader, WhisperFormat) { ResamplerQuality = 60 })
                WaveFileWriter.CreateWaveFile(destination, resampler);

            using var check = new WaveFileReader(destination);
            var seconds = (int)Math.Round(check.TotalTime.TotalSeconds);
            if (seconds <= 0) throw new InvalidDataException("the file contains no audio");
            return seconds;
        }
        catch
        {
            try { if (File.Exists(destination)) File.Delete(destination); } catch { }
            throw;
        }
    }
}

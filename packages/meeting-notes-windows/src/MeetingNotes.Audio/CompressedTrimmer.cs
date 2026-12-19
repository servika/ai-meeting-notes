using MeetingNotes.Core;

namespace MeetingNotes.Audio;

/// <summary>
/// Trims a track whatever it's stored as. WAV goes straight to
/// <see cref="AudioTrimmer"/>; a compressed M4A is decoded, cut and encoded again
/// next to the original, which is only replaced once the new file is complete.
/// </summary>
public static class CompressedTrimmer
{
    /// <summary>Keep only the given range. False on failure, with the track untouched.</summary>
    public static bool Trim(string track, double startSeconds, double endSeconds)
    {
        if (AudioRetention.IsWav(track)) return AudioTrimmer.TrimWav(track, startSeconds, endSeconds);
        if (!File.Exists(track)) return false;

        var wav = Path.Combine(Path.GetTempPath(), "trim-" + Guid.NewGuid().ToString("N") + ".wav");
        var encoded = track + ".trim.m4a";
        try
        {
            AudioImporter.ConvertToWhisperWav(track, wav);
            if (!AudioTrimmer.TrimWav(wav, startSeconds, endSeconds)) return false;
            if (!AudioCompressor.CompressToM4A(wav, encoded)) return false;
            File.Move(encoded, track, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("trim: compressed track", ex);
            return false;
        }
        finally
        {
            try { File.Delete(wav); } catch { }
            try { File.Delete(encoded); } catch { }
        }
    }
}

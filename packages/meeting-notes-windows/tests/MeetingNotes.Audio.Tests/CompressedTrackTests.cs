using MeetingNotes.Audio;
using NAudio.Wave;

namespace MeetingNotes.Audio.Tests;

/// <summary>A compressed (M4A) recording can still be re-transcribed and trimmed.</summary>
public class CompressedTrackTests : WavFixture
{
    private string Compressed(double seconds)
    {
        var m4a = Path_("M.system.m4a");
        Assert.True(AudioCompressor.CompressToM4A(WriteWav("M.system.wav", seconds), m4a));
        return m4a;
    }

    [Fact]
    public void Decodes_to_the_format_whisper_reads()
    {
        var wav = Path_("decoded.wav");
        AudioImporter.ConvertToWhisperWav(Compressed(3), wav);

        using var r = new WaveFileReader(wav);
        Assert.Equal(16000, r.WaveFormat.SampleRate);
        Assert.Equal(1, r.WaveFormat.Channels);
        Assert.InRange(r.TotalTime.TotalSeconds, 2.8, 3.3);
    }

    [Fact]
    public void Trims_in_place_and_stays_compressed()
    {
        var m4a = Compressed(6);
        Assert.True(CompressedTrimmer.Trim(m4a, 1, 4));

        using (var r = new MediaFoundationReader(m4a))
            Assert.InRange(r.TotalTime.TotalSeconds, 2.8, 3.4);
        Assert.Equal(["M.system.m4a", "M.system.wav"],
            Directory.GetFiles(Dir).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void A_failed_trim_leaves_the_track_alone()
    {
        var junk = Path_("junk.m4a");
        File.WriteAllText(junk, "not audio");
        Assert.False(CompressedTrimmer.Trim(junk, 0, 1));
        Assert.Equal("not audio", File.ReadAllText(junk));
    }
}

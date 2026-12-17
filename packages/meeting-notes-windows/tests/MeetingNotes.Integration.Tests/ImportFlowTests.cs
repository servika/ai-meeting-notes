using MeetingNotes.Core;

namespace MeetingNotes.Integration.Tests;

/// <summary>
/// An imported audio file runs through the real pipeline as one "Speaker" track:
/// the import placeholder is written first (as the app does), the converted audio
/// sits where the system track goes, and retention rewrites a single embed.
/// The Media Foundation decode itself is Windows-only and isn't exercised here.
/// </summary>
public class ImportFlowTests : VaultFixture
{
    private void WriteImportPlaceholder(params string[] people) =>
        File.WriteAllText(NotePath, NoteFormat.BuildNote(Title, "2026-06-24 10-00-00", AudioBase, 0, 0, "",
            "_Importing call.mp3…_", "0.10.0", people: people, source: NoteFormat.ImportSource));

    [Fact]
    public async Task An_import_is_transcribed_as_Speaker_and_keeps_its_source()
    {
        WriteTracks(mic: false);
        WriteImportPlaceholder("Alice");
        var whisper = StubWhisper.Emitting(Dir, (0, 2, "Everyone is on this one track."));
        using var summary = StubSummaryServer.Returning("## Short summary\nImported fine.");

        var note = await File.ReadAllTextAsync((await RunAsync(whisper, Options(summary))).NotePath);

        Assert.Contains("[0:00] **Speaker:** Everyone is on this one track.", note);
        Assert.DoesNotContain("**Them:**", note);
        Assert.Contains("audio: recordings/Meeting M\nsource: import\n", note);
        Assert.Contains("people:\n  - Alice\n", note);
        Assert.Contains("## Audio\n\n**Recording**\n\n![[Meeting M.system.wav]]\n", note);
        Assert.DoesNotContain(".mic.", note);
        var prompt = Assert.Single(summary.Requests);
        Assert.Contains("This is an imported recording with everyone on one track", prompt);
    }

    [Fact]
    public async Task Compressing_an_import_rewrites_its_single_embed()
    {
        WriteTracks(mic: false);
        WriteImportPlaceholder();
        var whisper = StubWhisper.Emitting(Dir, (0, 2, "Hi."));
        using var summary = StubSummaryServer.Returning("## Short summary\nOk.");
        var result = await RunAsync(whisper, Options(summary));

        // What the app does after the pipeline (encoder injected: no Media Foundation here).
        var ext = AudioRetention.Apply(SystemTrack, MicTrack, "compressed", (wav, m4a) => { File.Copy(wav, m4a); return true; });
        AudioRetention.RewriteNote(result.NotePath, AudioBase, ext);

        var note = await File.ReadAllTextAsync(result.NotePath);
        Assert.EndsWith("## Audio\n\n**Recording**\n\n![[Meeting M.system.m4a]]\n", note);
    }

    [Fact]
    public async Task A_recording_is_still_You_and_Them()
    {
        WriteTracks();
        var whisper = StubWhisper.Emitting(Dir, system: [(0, 2, "Remote.")], mic: [(3, 4, "Local.")]);
        using var summary = StubSummaryServer.Returning("## Short summary\nOk.");
        var note = await File.ReadAllTextAsync((await RunAsync(whisper, Options(summary))).NotePath);
        Assert.Contains("**Them:** Remote.", note);
        Assert.DoesNotContain("source:", note);
        Assert.DoesNotContain("imported recording", Assert.Single(summary.Requests));
    }
}

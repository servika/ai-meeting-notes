using System.Runtime.InteropServices;
using System.Text.Json;
using MeetingNotes.Core;
using MeetingNotes.Voice;

namespace MeetingNotes.Integration.Tests;

/// <summary>Telling the participants apart: the pipeline with a stand-in voice engine, and the real engine on real voices.</summary>
public class SpeakerFlowTests : VaultFixture
{
    private static readonly VoiceAnalysis TwoPeople = new(
        [new(0, 10, 0), new(10, 20, 1), new(20, 30, 0)], new() { [0] = [1, 0], [1] = [0, 1] });

    private static readonly (double, double, string)[] Remote = [(0, 9, "Let us begin with the plan."), (11, 19, "The report is ready."), (21, 29, "Then we are done.")];

    /// <summary>A program that answers like the voice engine; it also keeps its arguments.</summary>
    private SpeakerRecognizer Engine(VoiceAnalysis? answer, int exitCode = 0, int sleep = 0)
    {
        var windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        var path = Path.Combine(Dir, "stub-voice" + (windows ? ".cmd" : ".sh"));
        var json = Path.Combine(Dir, "voice.txt");
        File.WriteAllText(json, "engine chatter\nRESULT " + JsonSerializer.Serialize(answer) + "\n");
        File.WriteAllText(path, windows
            ? $"@echo off\r\necho %* > \"{path}.args\"\r\necho progress = 50%% 1>&2\r\n{(exitCode != 0 ? "echo model is broken 1>&2\r\n" : "")}{(sleep > 0 ? $"ping -n {sleep} 127.0.0.1 >nul\r\n" : "")}type \"{json}\"\r\nexit /b {exitCode}\r\n"
            : $"#!/bin/sh\necho \"$*\" > '{path}.args'\necho 'progress = 50%' >&2\n{(exitCode != 0 ? "echo 'model is broken' >&2\n" : "")}{(sleep > 0 ? $"sleep {sleep}\n" : "")}cat '{json}'\nexit {exitCode}\n");
        if (!windows) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new([path], "seg.onnx", "voice.onnx");
    }

    private async Task<(string Note, PipelineResult Result, StubSummaryServer Summary)> ProcessAsync(
        SpeakerRecognizer? engine, params SavedVoice[] voices)
    {
        if (!File.Exists(SystemTrack)) WriteTracks();
        var whisper = StubWhisper.Emitting(Dir, system: Remote, mic: [(31, 33, "Thank you all.")]);
        using var summary = StubSummaryServer.Returning("## Short summary\nThem 1 leads.");
        var result = await RunAsync(whisper, Options(summary) with { Speakers = engine, Voices = voices });
        return (await File.ReadAllTextAsync(result.NotePath), result, summary);
    }

    [Fact]
    public async Task Voices_become_numbered_speakers_before_the_summary_is_written()
    {
        var (note, result, summary) = await ProcessAsync(Engine(TwoPeople));
        Assert.Contains("[0:00] **Them 1:** Let us begin", note);
        Assert.Contains("[0:11] **Them 2:** The report", note);
        Assert.Contains("[0:21] **Them 1:** Then we", note);
        Assert.Contains("**You:** Thank you all.", note);
        Assert.Contains("**Them 2:** The report", Assert.Single(summary.Requests));
        Assert.Null(result.SpeakerProblem);
        Assert.Empty(NoteFormat.People(note));
    }

    [Fact]
    public async Task A_remembered_voice_is_suggested_and_named_only_after_a_yes()
    {
        var (note, result, _) = await ProcessAsync(Engine(TwoPeople), new SavedVoice("Olena", [0.1f, 1]));
        Assert.DoesNotContain("Olena", note);
        Assert.Equal([new("Them 2", "Olena")], result.Suggested!);

        MeetingStore.SaveSpeakers(NotePath, result.Suggested!, 0);
        note = await File.ReadAllTextAsync(NotePath);
        Assert.Contains("[0:11] **Olena:** The report", note);
        Assert.Contains("[0:00] **Them 1:** Let us begin", note);
        Assert.Equal(["Olena"], NoteFormat.People(note));
    }

    [Fact]
    public async Task Names_the_user_gave_survive_a_regenerate_with_and_without_recognition()
    {
        await ProcessAsync(Engine(TwoPeople));
        Assert.True(MeetingStore.SaveSpeakers(NotePath, new Dictionary<string, string> { ["Them 1"] = "Marta" }, 2));

        var (with, _, _) = await ProcessAsync(Engine(TwoPeople));
        Assert.Contains("[0:00] **Marta:** Let us begin", with);
        Assert.Contains("[0:11] **Them 1:** The report", with);
        Assert.Contains("speakers: 2", with);

        var (without, _, _) = await ProcessAsync(null);
        Assert.Contains("[0:00] **Marta:** Let us begin", without);
        Assert.Contains("speakers: 2", without);
    }

    [Fact]
    public async Task A_broken_engine_costs_only_the_speaker_labels()
    {
        var (note, result, _) = await ProcessAsync(Engine(null, exitCode: 1));
        Assert.Contains("[0:00] **Them:** Let us begin", note);
        Assert.Contains("## Short summary", note);
        Assert.Contains("model is broken", result.SpeakerProblem);
    }

    [Fact]
    public async Task Stop_ends_the_engine_and_keeps_the_text()
    {
        WriteTracks();
        using var stop = new CancellationTokenSource();
        var whisper = StubWhisper.Emitting(Dir, system: Remote, mic: []);
        using var summary = StubSummaryServer.Returning("## Short summary\nx");
        var progress = new OnReport(p => { if (p.Status.StartsWith("Recognizing speakers") && p.Fraction > 0.87) stop.Cancel(); });
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            RunAsync(whisper, Options(summary) with { Speakers = Engine(TwoPeople, sleep: 30) }, stop.Token, progress));
        Assert.True(watch.Elapsed.TotalSeconds < 20);
        Assert.Contains("**Them:** Let us begin", await File.ReadAllTextAsync(NotePath));
    }

    private sealed class OnReport(Action<PipelineProgress> on) : IProgress<PipelineProgress> { public void Report(PipelineProgress p) => on(p); }

    /// <summary>
    /// The real engine and models on a conversation of two people. Needs MN_SPEAKERS: a folder with the
    /// two models and two-speakers.wav (CI downloads them), and does nothing without it.
    /// </summary>
    [Fact]
    public void The_real_engine_tells_two_people_apart_and_knows_them_again()
    {
        if (Environment.GetEnvironmentVariable("MN_SPEAKERS") is not { Length: > 0 } dir) return;
        string seg = SpeakerModels.PathIn(dir, SpeakerModels.Segmentation), voice = SpeakerModels.PathIn(dir, SpeakerModels.Voice);
        Assert.True(SpeakerModels.Installed(dir));
        var samples = WavSamples.Read(Path.Combine(dir, "two-speakers.wav"));

        var found = SpeakerVoices.Tidy(VoiceWorker.Speakers(samples, seg, voice));
        Assert.Equal(2, found.Prints.Count);

        // Learned from a few stretches of the first person, as when the user names somebody.
        var first = found.Spans[0].Speaker;
        var parts = string.Join(',', found.Spans.Where(s => s.Speaker == first)
            .Select(s => FormattableString.Invariant($"{s.Start}-{s.End}")));
        var saved = new SavedVoice("Olena", VoiceWorker.Prints(samples, voice, parts + ";0-0.5")[0]!);
        Assert.Equal("Olena", SpeakerVoices.Match(found.Prints[first], [saved]));
        Assert.Null(SpeakerVoices.Match(found.Prints.Single(p => p.Key != first).Value, [saved]));
    }
}

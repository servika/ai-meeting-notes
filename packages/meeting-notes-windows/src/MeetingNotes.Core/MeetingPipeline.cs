namespace MeetingNotes.Core;

/// <summary>What to run after a recording stops, plus the inputs each stage needs.</summary>
public sealed record PipelineOptions
{
    public bool Transcribe { get; init; } = true;
    public bool Summarize { get; init; } = true;
    public string Language { get; init; } = "auto";
    public string WhisperModelPath { get; init; } = "";
    public string SummaryPrompt { get; init; } = "";
    /// <summary>Names, products, jargon: passed to whisper as a prompt and to the summary as correct spellings.</summary>
    public string VocabularyHint { get; init; } = "";
    public SummaryEngine? Engine { get; init; }
    public string AppVersion { get; init; } = "0.1.0";
    /// <summary>"original" keeps WAV, "compressed" → M4A, "delete" removes audio after transcription.</summary>
    public string AudioRetention { get; init; } = "original";
    /// <summary>Tells the voices of the system track apart; null = everyone there is "Them".</summary>
    public SpeakerRecognizer? Speakers { get; init; }
    /// <summary>People to suggest when a voice sounds like theirs.</summary>
    public IReadOnlyList<SavedVoice> Voices { get; init; } = [];
}

/// <summary>Live progress from the pipeline, passed to the UI via IProgress.</summary>
public sealed record PipelineProgress(double Fraction, string Status);

/// <summary>
/// Result of pipeline processing. <paramref name="Kept"/> says which text from an earlier
/// run the note keeps because this run had none to replace it, and why.
/// <paramref name="SpeakerProblem"/> says why voices weren't told apart although that was asked for;
/// <paramref name="Suggested"/> is who the unnamed ones sound like (label → saved person).
/// </summary>
public sealed record PipelineResult(
    string NotePath, string? SummaryWarning = null, string? Kept = null, string? SpeakerProblem = null,
    IReadOnlyDictionary<string, string>? Suggested = null);

/// <summary>
/// Headless processing pipeline: takes the two captured tracks and produces the
/// Obsidian note. Mirrors the macOS RecordingController stages - transcribe each
/// track (You = mic, Them = system), merge into a labeled transcript, summarize,
/// then write the note.
/// </summary>
public sealed class MeetingPipeline(
    WhisperTranscriber transcriber, Summarizer summarizer, MeetingStore store)
{
    /// <summary>Process a finished recording into a note; returns the note's path.</summary>
    public async Task<PipelineResult> ProcessAsync(
        string systemWav, string micWav, string title, DateTime date, string audioBase,
        int durationSeconds, int speakerCount, PipelineOptions opts,
        CancellationToken ct = default, IProgress<PipelineProgress>? progress = null)
    {
        var transcript = "";
        var summary = "";
        var summaryModel = "";
        string? summaryWarning = null, speakerProblem = null;
        Dictionary<string, string>? suggested = null;

        // Stop before doing any work if the user already hit Stop; the stages that
        // shell out check the token themselves, but the cheap ones would otherwise
        // run to completion and write a note after a cancellation.
        ct.ThrowIfCancellationRequested();

        // Asked again before every read and write below: the note may be renamed or moved
        // while this runs.
        string NotePath() => store.CurrentPath(audioBase, title);
        var startPath = NotePath();

        // Participants listed on the note: their names go into whisper's prompt
        // (spelling) and to the summary model (who took part).
        var people = MeetingStore.ReadPeople(startPath);
        var hint = NoteFormat.WhisperHint(opts.VocabularyHint, people);
        // An imported file is the whole meeting on one track: nobody on it is
        // "You" or "Them", so its lines are "Speaker".
        var imported = MeetingStore.ReadSource(startPath) == NoteFormat.ImportSource;
        // What a previous run wrote. If this run's summary fails, it stays - along with
        // the model credited for it - instead of being replaced with nothing.
        var previous = MeetingStore.ReadSummary(startPath);
        var previousTranscript = MeetingStore.ReadTranscript(startPath).Transcript;
        if (speakerCount == 0) speakerCount = MeetingStore.ReadSpeakerCount(startPath);
        // Link the tracks that exist: re-generating a compressed meeting must not
        // point its note back at .wav files that are gone.
        var audioExt = AudioRetention.LinkExtension(systemWav, micWav);
        var model = opts.Transcribe ? ModelDownloader.DisplayName(opts.WhisperModelPath) : "";
        var otherLabel = imported ? NoteFormat.ImportedSpeakerLabel : "Them";

        if (opts.Transcribe)
        {
            progress?.Report(new(0.05, "Transcribing microphone…"));
            var segments = new List<TranscriptSegment>();
            if (File.Exists(micWav))
                segments.AddRange(await transcriber.TranscribeAsync(micWav, opts.WhisperModelPath, "You", opts.Language, ct, hint,
                    Part(progress, 0.05, 0.45, "Transcribing microphone…")));

            progress?.Report(new(0.45, "Transcribing system audio…"));
            if (File.Exists(systemWav))
                segments.AddRange(await transcriber.TranscribeAsync(systemWav, opts.WhisperModelPath, otherLabel, opts.Language, ct, hint,
                    Part(progress, 0.45, 0.85, "Transcribing system audio…")));

            progress?.Report(new(0.85, "Merging tracks…"));
            segments = Transcriber.RemoveCrossTrackEchoes(segments);
            // Names the user gave stay even if the voices can't be told apart this time.
            transcript = Transcriber.DiarizedMarkdown(SpeakerVoices.KeepNames(segments, otherLabel, previousTranscript));

            // Save the note with transcript before attempting summarization so
            // data is never lost if the LLM call fails or times out.
            if (transcript.Length > 0)
            {
                progress?.Report(new(0.87, "Saving transcript…"));
                store.WriteNoteAt(NotePath(), date, audioBase, durationSeconds, speakerCount,
                    previous.Summary, transcript, opts.AppVersion, audioExt, previous.Model, model);
            }

            // After the save: this takes minutes, and the text is already worth keeping.
            if (opts.Speakers is not null && segments.Any(s => s.Speaker == otherLabel) && File.Exists(systemWav))
            {
                const string status = "Recognizing speakers…";
                progress?.Report(new(0.87, status));
                try
                {
                    var voices = await opts.Speakers.AnalyzeAsync(systemWav, speakerCount, Part(progress, 0.87, 0.90, status), ct);
                    if (voices.Spans.Count > 0)
                    {
                        var labels = SpeakerVoices.Labels(voices, otherLabel, previousTranscript);
                        suggested = SpeakerVoices.Suggest(labels.Select(l => (l.Value, voices.Prints.GetValueOrDefault(l.Key))), opts.Voices);
                        transcript = Transcriber.DiarizedMarkdown(SpeakerVoices.Relabel(segments, otherLabel, voices.Spans, labels));
                        store.WriteNoteAt(NotePath(), date, audioBase, durationSeconds, speakerCount,
                            previous.Summary, transcript, opts.AppVersion, audioExt, previous.Model, model);
                        MeetingStore.AddPeople(NotePath(), labels.Values.Where(SpeakerLabels.IsName));
                        people = MeetingStore.ReadPeople(NotePath());
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    DiagnosticLog.Exception("speakers", ex);
                    speakerProblem = ex.Message;
                }
            }

            if (opts.Summarize && opts.Engine is not null && transcript.Length > 0)
            {
                progress?.Report(new(0.90, "Summarizing…"));
                try
                {
                    var sumProgress = progress is not null
                        ? new Progress<string>(s => progress.Report(new(0.90, s)))
                        : null;
                    // What the user jotted during the meeting - read from the note on
                    // disk, handed to the model as their own emphasis.
                    summary = await summarizer.SummarizeAsync(
                        transcript, opts.SummaryPrompt, opts.Engine, ct, sumProgress,
                        notes: MeetingStore.ReadPersonalNotes(NotePath()), vocabulary: opts.VocabularyHint,
                        people: people, singleTrack: imported);
                    // Only credit a model that actually produced text.
                    if (summary.Length > 0) summaryModel = opts.Engine.Label;
                    else summaryWarning = "Summarization failed: the model returned an empty summary. Transcript was saved.";
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    summaryWarning = $"Summarization failed: {ex.Message}. Transcript was saved.";
                }
                if (summaryWarning is not null && previous.Summary.Length > 0)
                {
                    (summary, summaryModel) = previous;
                    summaryWarning += " Kept the previous summary.";
                }
            }
        }

        ct.ThrowIfCancellationRequested();
        progress?.Report(new(0.98, "Saving note…"));
        // Never replace text with nothing: what this run didn't produce (a stage is switched
        // off, no speech was recognized) stays, along with the model credited for it.
        string? kept = null;
        if (summary.Length == 0)
        {
            (summary, summaryModel) = MeetingStore.ReadSummary(NotePath());
            if (summary.Length > 0) kept = "Kept the previous summary.";
        }
        if (transcript.Length == 0 && MeetingStore.ReadTranscript(NotePath()) is { Transcript.Length: > 0 } old)
        {
            (transcript, model) = old;
            kept = opts.Transcribe
                ? "No speech recognized - kept the previous text."
                : "Transcribe is off in Settings - the note keeps its text.";
        }
        var path = store.WriteNoteAt(
            NotePath(), date, audioBase, durationSeconds, speakerCount,
            summary, transcript, opts.AppVersion, audioExt, summaryModel, model);
        return new PipelineResult(path, summaryWarning, kept, speakerProblem, suggested);
    }

    /// <summary>One track's 0…1 progress as its share of the whole run.</summary>
    private static IProgress<double>? Part(
        IProgress<PipelineProgress>? progress, double from, double to, string status) =>
        progress is null ? null : new Relay(p => progress.Report(new(from + p * (to - from), status)));

    // Unlike Progress<T> this forwards on the calling thread, so reports stay in order.
    private sealed class Relay(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}

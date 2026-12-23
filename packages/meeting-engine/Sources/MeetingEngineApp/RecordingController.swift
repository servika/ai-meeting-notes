import Foundation
import AppKit
import AVFoundation
import MeetingEngineCore

/// Drives record → stop → transcribe → summarize → save-to-vault (and
/// re-generate for existing meetings), exposing observable state for the UI.
final class RecordingController: ObservableObject {
	@Published var isRecording = false
	@Published var busy = false
	@Published var status = "Ready." {
		didSet { if status != oldValue { DiagnosticLog.write("status: \(status)") } }
	}
	/// Set when the mic dropped out during the current recording (banner text).
	@Published var captureWarning: String?
	@Published var systemLevel: Float = 0
	@Published var micLevel: Float = 0
	@Published var progress: Double = 0
	@Published var elapsed: String = ""
	/// Estimated time remaining for the current processing (live, from progress).
	@Published var remaining: String = ""
	/// The meeting currently being recorded or processed (for selection + row icon).
	@Published var activeID: String?
	/// How many personal notes you've jotted into the current recording (UI feedback).
	@Published private(set) var personalNoteCount = 0
	/// The record panel's participants field. Lives here rather than in the view so
	/// stopping from anywhere (menu bar, auto-stop) still saves what was typed.
	@Published var recordingPeopleDraft = ""
	/// The participants in the recorded meeting's note, as last read or written.
	@Published private(set) var recordingPeople: [String] = []

	private var recorder: MeetingRecorder?
	/// Timestamp naming the current recording. Internal so the tests can stand in
	/// for a live recording.
	var stamp = ""
	private var procTimer: Timer?
	// Auto-stop watchdog (for a recording the user forgot to stop).
	private var watchdog: Timer?
	private var recordStart: Date?
	private var lastSound: Date?
	private var sleepObserver: NSObjectProtocol?
	private var lockObserver: NSObjectProtocol?
	/// Below this peak level (0…1) on both tracks counts as "silent".
	private static let silenceLevel: Float = 0.02
	/// Hard safety cap: never let a forgotten recording run past this.
	private static let maxRecordingSeconds: TimeInterval = 4 * 3600
	var procStart: Date?
	/// First reliable (elapsed, progress) sample once processing is underway, used
	/// to extrapolate "time left" from the live rate - accurate even on the first
	/// run, before the per-model estimate has calibrated.
	private var progressAnchor: (t: TimeInterval, p: Double)?
	/// Estimated total processing time for the current run (seconds); the UI shows
	/// it counting down. 0 = unknown.
	private var estimatedTotal: TimeInterval = 0
	var cancelToken: CancelToken?
	// Internal (not private) so the RecordingController+… extension files can use it.
	let settings: AppSettings
	let store: MeetingStore

	init(settings: AppSettings, store: MeetingStore) {
		self.settings = settings
		self.store = store
	}

	func toggle() { isRecording ? stop() : start() }

	/// Stop an in-progress transcription/summarization. The recording's audio is
	/// kept, so the meeting can be re-generated later.
	func cancelProcessing() {
		cancelToken?.cancel()
		status = "Stopping…"
	}

	func start() {
		guard let meetingsDir = settings.meetingsDirURL else {
			status = "Choose a notes folder in Settings (⌘,) before recording."
			return
		}
		let recordingsDir = meetingsDir.appendingPathComponent("recordings", isDirectory: true)
		try? FileManager.default.createDirectory(at: recordingsDir, withIntermediateDirectories: true)

		stamp = Self.timestamp()
		let outBase = recordingsDir.appendingPathComponent("Meeting \(stamp)").path
		let r = MeetingRecorder(log: { [weak self] msg in DiagnosticLog.write("capture: \(msg)"); DispatchQueue.main.async { self?.status = msg } })
		r.onLevel = { [weak self] s, m in DispatchQueue.main.async { self?.systemLevel = s; self?.micLevel = m } }
		do {
			r.onCaptureLost = { [weak self] loss in
				DispatchQueue.main.async {
					guard let self, self.isRecording else { return }
					self.captureWarning = loss.message
					Task { @MainActor in NotificationManager.shared.notifyCaptureLost(loss) }
				}
			}
			captureWarning = nil
			try r.start(outBase: outBase, appName: nil, micDeviceID: settings.micDeviceID)
			recorder = r
			isRecording = true
			personalNoteCount = 0
			recordingPeopleDraft = ""
			recordingPeople = []
			startWatchdog()
			status = "Recording… click Stop when the meeting ends."
			// Show the new meeting in the list immediately (and select it), so it's
			// not confused with whatever was previously highlighted.
			let title = "Meeting \(stamp)"
			let noteURL = meetingsDir.appendingPathComponent("\(title).md")
			let placeholder = Self.buildNote(title: title, date: stamp, audioBase: "recordings/Meeting \(stamp)",
				durationSeconds: 0, speakerCount: settings.speakerRecognitionEnabled ? settings.speakerCount : 0, summary: "", transcript: "_Recording in progress…_")
			try? placeholder.write(to: noteURL, atomically: true, encoding: .utf8)
			store.reload(folder: meetingsDir)
			activeID = noteURL.path
		} catch {
			status = "Couldn't start: \(error)"
		}
	}

	func stop() {
		guard let r = recorder else { return }
		saveRecordingPeople()   // typed but never confirmed with Return
		stopWatchdog()
		isRecording = false
		captureWarning = nil
		busy = true
		progress = 0
		status = "Finishing recording…"
		startElapsedTimer()
		let stamp = self.stamp
		let token = CancelToken()
		cancelToken = token
		guard let meetingsDir = settings.meetingsDirURL else { busy = false; stopElapsedTimer(); return }

		DispatchQueue.global(qos: .userInitiated).async { [weak self] in
			guard let self = self else { return }
			let result = r.stop()
			DiagnosticLog.write("capture: stopped, system \(result.systemFrames) frames, mic \(result.micFrames) frames")
			DispatchQueue.main.async { self.systemLevel = 0; self.micLevel = 0 }

			let estModel = self.settings.transcriptionModelPath(for: self.settings.language.isEmpty ? "auto" : self.settings.language)
			self.beginEstimate(audioSeconds: result.duration, model: estModel)
			let audioBase = "recordings/Meeting \(stamp)"
			// Follow a rename made during recording *or* while this transcription runs,
			// so we update the placeholder note instead of creating a duplicate. The
			// destination is resolved right before each write (see `currentNoteURL`),
			// never up front: transcription takes minutes and the note can move under us.
			let fallbackURL = meetingsDir.appendingPathComponent("Meeting \(stamp).md")
			// New recordings seed their speaker count from the current setting; it's
			// then persisted per meeting and can be corrected before re-generating.
			let speakers = self.settings.speakerRecognitionEnabled ? self.settings.speakerCount : 0
			// What you jotted during the meeting - fed to the summarizer as your own
			// emphasis (the notes were never spoken, so they aren't in the transcript).
			let liveURL = self.currentNoteURL(audioBase: audioBase, in: meetingsDir, fallback: fallbackURL)
			let jotted = self.personalNotes(at: liveURL)
			let attendees = self.people(at: liveURL)
			do {
				let (transcript, summary, model, summaryModel, summaryError) = try self.transcribeAndSummarize(systemWav: result.systemURL.path, micWav: result.micURL.path, speakerCount: speakers, people: attendees, personalNotes: jotted, cancel: token)
				// Apply the audio-retention policy - but only when transcription ran,
				// so an audio-only recording is never compressed/deleted out from under
				// the user (the audio is the content in that case).
				let policy = self.settings.transcribeMeetings ? self.settings.audioRetention : "original"
				if policy != "original" { DispatchQueue.main.async { self.status = "Optimizing audio…" } }
				let audioExt = Self.finalizeAudio(systemWav: result.systemURL.path, micWav: result.micURL.path, policy: policy)
				let noteURL = self.currentNoteURL(audioBase: audioBase, in: meetingsDir, fallback: fallbackURL)
				let title = noteURL.deletingPathExtension().lastPathComponent
				let note = Self.buildNote(title: title, date: stamp, audioBase: audioBase, durationSeconds: Int(result.duration.rounded()), speakerCount: speakers, people: self.people(at: noteURL), tags: self.ownTags(at: noteURL), personalNotes: self.personalNotes(at: noteURL), summary: summary, transcript: transcript, audioExt: audioExt, model: model, summaryModel: summaryModel)
				try note.write(to: noteURL, atomically: true, encoding: .utf8)
				Self.recordRate(audioSeconds: result.duration, model: estModel, processingSeconds: Date().timeIntervalSince(self.procStart ?? Date()))
				let saved = "Saved \(noteURL.lastPathComponent)" + Self.audioStatusSuffix(policy)
				self.finish(status: summaryError == nil ? "✅ " + saved
					: "⚠️ \(saved) - summary failed (\(summaryError!)). Re-generate to retry.")
			} catch is CancelledError {
				// Keep the recording as a re-generatable note.
				let noteURL = self.currentNoteURL(audioBase: audioBase, in: meetingsDir, fallback: fallbackURL)
				let title = noteURL.deletingPathExtension().lastPathComponent
				let note = Self.buildNote(title: title, date: stamp, audioBase: audioBase, durationSeconds: Int(result.duration.rounded()), speakerCount: speakers, people: self.people(at: noteURL), tags: self.ownTags(at: noteURL), personalNotes: self.personalNotes(at: noteURL), summary: "",
					transcript: "_Transcription stopped. Open this meeting and click Re-generate to process it._")
				try? note.write(to: noteURL, atomically: true, encoding: .utf8)
				self.finish(status: "Stopped - re-generate when ready")
			} catch {
				self.finish(status: "Failed: \(error)")
			}
			DispatchQueue.main.async { self.recorder = nil }
		}
	}

	/// Re-transcribe + re-summarize an existing meeting from its saved audio.
	/// `speakerCount` overrides the note's stored count (nil keeps it as-is).
	func regenerate(_ meeting: Meeting, speakerCount: Int? = nil) {
		guard !busy, !isRecording else { return }
		busy = true
		progress = 0
		status = "Re-generating…"
		activeID = meeting.url.path
		startElapsedTimer()
		let token = CancelToken()
		cancelToken = token
		guard let meetingsDir = settings.meetingsDirURL else { busy = false; stopElapsedTimer(); return }
		let noteURL = meeting.url
		let title = meeting.title

		DispatchQueue.global(qos: .userInitiated).async { [weak self] in
			guard let self = self else { return }
			let content = (try? String(contentsOf: noteURL, encoding: .utf8)) ?? ""
			let date = Self.frontmatterValue("date", in: content) ?? title
			let audioBase = Self.frontmatterValue("audio", in: content) ?? "recordings/\(title)"
			let source = Self.frontmatterValue("source", in: content) ?? ""
			let imported = source == Self.importSource
			// Audio may be the original WAV or a compressed M4A - use whichever exists.
			let audioExt = ["wav", "m4a"].first { e in
				FileManager.default.fileExists(atPath: meetingsDir.appendingPathComponent(audioBase + ".system." + e).path)
					|| FileManager.default.fileExists(atPath: meetingsDir.appendingPathComponent(audioBase + ".mic." + e).path)
			} ?? "wav"
			let systemWav = meetingsDir.appendingPathComponent(audioBase + ".system." + audioExt).path
			let micWav = meetingsDir.appendingPathComponent(audioBase + ".mic." + audioExt).path
			let dur = Int(Self.frontmatterValue("duration", in: content) ?? "") ?? Self.audioDurationSeconds(systemWav: systemWav, micWav: micWav)
			// An explicit override wins; otherwise keep whatever the note recorded.
			let speakers = self.settings.speakerRecognitionEnabled
				? (speakerCount ?? Int(Self.frontmatterValue("speakers", in: content) ?? "") ?? 0)
				: 0

			guard FileManager.default.fileExists(atPath: systemWav) || FileManager.default.fileExists(atPath: micWav) else {
				self.finish(status: "No saved audio found (it may have been removed after transcription).")
				return
			}
			let estModel = self.settings.transcriptionModelPath(for: self.settings.language.isEmpty ? "auto" : self.settings.language)
			self.beginEstimate(audioSeconds: Double(dur), model: estModel)
			do {
				let (transcript, summary, model, summaryModel, summaryError) = try self.transcribeAndSummarize(systemWav: systemWav, micWav: micWav, speakerCount: speakers, people: Self.people(in: content), personalNotes: Self.existingPersonalNotes(in: content), imported: imported, cancel: token)
				// Re-generate only re-transcribes; it never changes the audio. Use the
				// "Compress audio" action to shrink a recording without re-transcribing.
				// Re-resolve the note here, not up front: a rename during the (minutes-long)
				// re-generation would otherwise recreate the old filename as a duplicate.
				let outURL = self.currentNoteURL(audioBase: audioBase, in: meetingsDir, fallback: noteURL)
				let outTitle = outURL.deletingPathExtension().lastPathComponent
				// Never replace text with nothing: what this run didn't produce (a stage is
				// switched off, the summary failed, no speech was recognized) stays, along
				// with the model credited for it.
				let current = ((try? String(contentsOf: outURL, encoding: .utf8)) ?? content).replacingOccurrences(of: "\r\n", with: "\n")
				let oldTranscript = Self.existingTranscript(in: current), oldSummary = Self.existingSummaryBlock(in: current)
				let keptTranscript = transcript.isEmpty && !oldTranscript.isEmpty
				let keptSummary = summary.isEmpty && !oldSummary.isEmpty
				let finalModel = keptTranscript ? Self.frontmatterValue("model", in: current) ?? "" : model
				let finalSummaryModel = keptSummary ? Self.frontmatterValue("summary_model", in: current) ?? "" : summaryModel
				// Your own notes are carried across untouched - a re-generate replaces
				// what the model wrote, never what you wrote.
				let note = Self.buildNote(title: outTitle, date: date, audioBase: audioBase, durationSeconds: dur, speakerCount: speakers, people: self.people(at: outURL), tags: self.ownTags(at: outURL), source: source, personalNotes: self.personalNotes(at: outURL), summary: keptSummary ? oldSummary : summary, transcript: keptTranscript ? oldTranscript : transcript, audioExt: audioExt, model: finalModel, summaryModel: finalSummaryModel)
				try note.write(to: outURL, atomically: true, encoding: .utf8)
				// Without a transcription the time says nothing about the model's speed.
				if !model.isEmpty {
					Self.recordRate(audioSeconds: Double(dur), model: estModel, processingSeconds: Date().timeIntervalSince(self.procStart ?? Date()))
				}
				if model.isEmpty {
					self.finish(status: "Transcribe is off in Settings - the note keeps its text")
				} else if keptTranscript {
					self.finish(status: "⚠️ No speech recognized - kept the previous text")
				} else if let summaryError {
					let kept = keptSummary ? " (kept the previous one)" : ""
					self.finish(status: "⚠️ Re-generated transcript - summary failed\(kept): \(summaryError)")
				} else if keptSummary {
					self.finish(status: "✅ Re-generated transcript, kept the previous summary")
				} else {
					self.finish(status: "✅ Re-generated \(outTitle)")
				}
			} catch is CancelledError {
				self.finish(status: "Stopped. The existing note is unchanged.")
			} catch {
				self.finish(status: "Failed: \(error)")
			}
		}
	}

	/// Compress a meeting's WAV tracks to AAC `.m4a` in place - no re-transcription -
	/// and rewrite the note's audio embeds. For shrinking older, high-quality
	/// recordings without paying the cost of re-transcribing.
	func compressAudio(_ meeting: Meeting) {
		guard !busy, !isRecording, let meetingsDir = settings.meetingsDirURL else { return }
		let noteURL = meeting.url
		busy = true
		progress = 0
		status = "Compressing audio…"
		startElapsedTimer()
		DispatchQueue.global(qos: .userInitiated).async { [weak self] in
			guard let self = self else { return }
			let content = (try? String(contentsOf: noteURL, encoding: .utf8)) ?? ""
			let audioBase = Self.frontmatterValue("audio", in: content) ?? "recordings/\(meeting.title)"
			let systemWav = meetingsDir.appendingPathComponent(audioBase + ".system.wav").path
			let micWav = meetingsDir.appendingPathComponent(audioBase + ".mic.wav").path
			guard FileManager.default.fileExists(atPath: systemWav) || FileManager.default.fileExists(atPath: micWav) else {
				self.finish(status: "Nothing to compress (audio is already optimized).")
				return
			}
			let ext = Self.finalizeAudio(systemWav: systemWav, micWav: micWav, policy: "compressed")
			if ext == "m4a" {
				// Re-resolve (and re-read) the note at write time - it may have been
				// renamed while compressing, and writing the stale path back would
				// resurrect the old filename as a duplicate.
				let outURL = self.currentNoteURL(audioBase: audioBase, in: meetingsDir, fallback: noteURL)
				let current = (try? String(contentsOf: outURL, encoding: .utf8)) ?? content
				let audioName = (audioBase as NSString).lastPathComponent
				let updated = current
					.replacingOccurrences(of: "\(audioName).mic.wav", with: "\(audioName).mic.m4a")
					.replacingOccurrences(of: "\(audioName).system.wav", with: "\(audioName).system.m4a")
				try? updated.write(to: outURL, atomically: true, encoding: .utf8)
				self.finish(status: "✅ Audio compressed")
			} else {
				self.finish(status: "Couldn't compress audio (kept the original).")
			}
		}
	}

	// MARK: pipeline

	/// Transcribe both tracks (with weighted progress) and summarize. Runs on a
	/// background queue; updates `progress`/`status` on the main queue.
	func transcribeAndSummarize(systemWav: String, micWav: String, speakerCount: Int, people: [String] = [], personalNotes: String = "", imported: Bool = false, cancel: CancelToken) throws -> (transcript: String, summary: String, model: String, summaryModel: String, summaryError: String?) {
		let lang = settings.language.isEmpty ? "auto" : settings.language
		// Experimental Parakeet engine when it's on and can read this language;
		// whisper otherwise. Both return the same segments, so everything after
		// (diarization, echo removal, merge) is engine-agnostic.
		let useParakeet = settings.parakeetActive(for: lang)
		let model = (settings.transcriptionModelPath(for: lang) as NSString).expandingTildeInPath
		let vocabulary = settings.transcriptionPrompt
		// Participants' names ride along in whisper's prompt so they're spelled right.
		let hint = Self.whisperHint(vocabulary: vocabulary, people: people)
		let setProgress: (Double) -> Void = { p in DispatchQueue.main.async { self.progress = p } }

		// Stage 1: transcription (opt-out). When off, we keep just the audio note.
		var transcript = ""
		var usedModel = ""
		if settings.transcribeMeetings {
			usedModel = Self.modelDisplayName(model)
			DispatchQueue.main.async { self.status = "Transcribing…"; self.progress = 0.05 }
			// Parakeet hands chunks it reads unsurely (another language, a sound) to
			// the regular whisper model; the note's `model` then names both.
			let whisperModel = (settings.modelPath(for: lang) as NSString).expandingTildeInPath
			var whisperHelped = false
			func transcribeTrack(_ wav: String, _ speaker: String, _ progress: @escaping (Double) -> Void) throws -> [TranscriptSegment] {
				guard useParakeet else {
					return try Transcriber.transcribe(wavPath: wav, model: model, language: lang, prompt: hint, speaker: speaker,
						progress: progress, cancel: cancel, log: { _ in })
				}
				let r = try ParakeetTranscriber.transcribe(wavPath: wav, model: model, speaker: speaker,
					fallback: .init(model: whisperModel, language: lang, prompt: hint),
					progress: progress, cancel: cancel, log: { _ in })
				if r.usedWhisper { whisperHelped = true }
				return r.segments
			}
			// An imported file is the whole meeting on one track: nobody on it is
			// "You" or "Them", so its lines are "Speaker" (Speaker 1, 2… when voices
			// are told apart).
			let otherLabel = imported ? Self.importedSpeakerLabel : "Them"
			var them = try transcribeTrack(systemWav, otherLabel) { setProgress(0.05 + $0 * 0.45) }
			let you = try transcribeTrack(micWav, "You") { setProgress(0.50 + $0 * 0.38) }
			if whisperHelped { usedModel += " + " + Self.modelDisplayName(whisperModel) }

			// Experimental: split the single "Them" into per-speaker labels by running
			// diarization on the system track and relabeling its segments by overlap.
			// Best-effort - on any failure we keep the plain "Them" transcript.
			if settings.speakerRecognitionEnabled, Diarizer.isAvailable() {
				DispatchQueue.main.async { self.status = "Identifying speakers…"; self.progress = 0.90 }
				do {
					let spans = try Diarizer.diarize(wavPath: systemWav, speakerCount: speakerCount, cancel: cancel, log: { _ in })
					them = Diarizer.relabel(them, using: spans, prefix: otherLabel)
				} catch is CancelledError {
					throw CancelledError()
				} catch {
					DispatchQueue.main.async { self.status = "Speaker recognition skipped: \(error)" }
				}
			}
			// Drop cross-track echo (in-person/speakerphone meetings capture the same
			// room on both tracks) before merging, so the transcript isn't doubled.
			transcript = Transcriber.diarizedMarkdown(Transcriber.removeCrossTalkEchoes(them + you))
		}

		if cancel.isCancelled { throw CancelledError() }

		// Stage 2: summary (opt-out). Needs a transcript and a configured engine.
		// `summaryError` is non-nil when a summary was expected but didn't come through
		// (engine threw - e.g. an overloaded local model timing out - or returned empty).
		// Callers use it to avoid clobbering a good existing summary with nothing and to
		// report the failure honestly instead of a false "done".
		var summary = ""
		var summaryModel = ""
		var summaryError: String?
		if settings.summarizeMeetings, !transcript.isEmpty, let engine = Self.engine(from: settings) {
			DispatchQueue.main.async { self.status = "Summarizing…"; self.progress = 0.92 }
			let prompt = settings.currentPrompt().replacingOccurrences(of: "{{language}}", with: Self.languageName(lang))
			do {
				summary = try Summarizer.summarize(transcript: transcript, notes: personalNotes, vocabulary: vocabulary, people: people, singleTrack: imported,
					transliterated: useParakeet, prompt: prompt, engine: engine)
				if summary.isEmpty { summaryError = "the model returned an empty summary" }
				// Only claim a model when it actually produced a summary - an empty or
				// failed run must not label the note with a model that wrote nothing.
				if !summary.isEmpty { summaryModel = engine.label }
			} catch {
				summaryError = "\(error)"
				DispatchQueue.main.async { self.status = "Summary failed: \(error)" }
			}
		}
		return (transcript, summary, usedModel, summaryModel, summaryError)
	}

	/// The summary markdown block (the `## …` sections before Transcript/Audio) from
	/// an existing note, so a failed re-summary can keep it instead of erasing it.
	/// Empty when the note has no recognizable summary sections.
	static func existingSummaryBlock(in content: String) -> String {
		var body = content
		if body.hasPrefix("---"),
			let end = body.range(of: "\n---", range: body.index(body.startIndex, offsetBy: 3)..<body.endIndex) {
			body = String(body[end.upperBound...])
		}
		// Cut off the Transcript/Audio sections - everything after the summary.
		for marker in ["\n## Transcript", "\n## Audio"] {
			if let r = body.range(of: marker) { body = String(body[..<r.lowerBound]); break }
		}
		// The user's own notes sit above the summary but aren't part of it - they're
		// carried separately (see `existingPersonalNotes`) and must not be duplicated
		// into a kept summary.
		body = noteWithPersonalNotes(body, "")
		// Start at the first "## " heading (skips the leading "# Title" line).
		guard let start = body.range(of: "## ") else { return "" }
		return String(body[start.lowerBound...]).trimmingCharacters(in: .whitespacesAndNewlines)
	}

	/// The transcript in an existing note, or "" when there's only a stand-in the app
	/// wrote ("Recording in progress…", "no speech detected"), so nothing to keep.
	static func existingTranscript(in content: String) -> String {
		guard let start = content.range(of: "\n## Transcript\n") else { return "" }
		var text = String(content[start.upperBound...])
		if let audio = text.range(of: "\n## Audio") { text = String(text[..<audio.lowerBound]) }
		text = text.trimmingCharacters(in: .whitespacesAndNewlines)
		let standIns = ["_(no speech detected)_", "_Recording in progress", "_Importing ", "_Import stopped", "_Transcription stopped", "_Processing failed"]
		return standIns.contains(where: text.hasPrefix) ? "" : text
	}

	// MARK: personal notes

	/// Heading of the note section holding what *you* wrote during the meeting, as
	/// opposed to what the model wrote. It sits directly under the title, above the
	/// summary, and is never generated - the app only ever carries it across.
	static let personalNotesHeading = "## My notes"

	/// The body of the `## My notes` section of an existing note ("" when absent).
	static func existingPersonalNotes(in content: String) -> String {
		let lines = content.components(separatedBy: "\n")
		guard let start = personalNotesIndex(in: lines) else { return "" }
		var end = start + 1
		while end < lines.count, !lines[end].hasPrefix("## ") { end += 1 }
		return lines[(start + 1)..<end].joined(separator: "\n")
			.trimmingCharacters(in: .whitespacesAndNewlines)
	}

	/// A copy of `content` whose `## My notes` section holds `notes` - adding the
	/// section (under the title, above the summary) when it's missing, and removing
	/// it when `notes` is empty. Everything else in the note is left byte-for-byte
	/// alone: editing your own notes must never rewrite the generated part, and
	/// re-generating must never rewrite yours.
	static func noteWithPersonalNotes(_ content: String, _ notes: String) -> String {
		let body = notes.trimmingCharacters(in: .whitespacesAndNewlines)
		let block = body.isEmpty ? [] : [personalNotesHeading, ""] + body.components(separatedBy: "\n") + [""]
		var lines = content.components(separatedBy: "\n")

		if let start = personalNotesIndex(in: lines) {
			var end = start + 1
			while end < lines.count, !lines[end].hasPrefix("## ") { end += 1 }
			lines.replaceSubrange(start..<end, with: block)
			return lines.joined(separator: "\n")
		}
		guard !block.isEmpty else { return content }

		// No section yet: right below the "# Title" (and the blank line under it),
		// falling back to just above the first "## " section, then to the end.
		if let h1 = lines.firstIndex(where: { $0.hasPrefix("# ") }) {
			var at = h1 + 1
			while at < lines.count, lines[at].trimmingCharacters(in: .whitespaces).isEmpty { at += 1 }
			lines.insert(contentsOf: block, at: at)
		} else if let firstSection = lines.firstIndex(where: { $0.hasPrefix("## ") }) {
			lines.insert(contentsOf: block, at: firstSection)
		} else {
			while let last = lines.last, last.trimmingCharacters(in: .whitespaces).isEmpty { lines.removeLast() }
			if !lines.isEmpty { lines.append("") }
			lines.append(contentsOf: block)
		}
		return lines.joined(separator: "\n")
	}

	/// Index of the `## My notes` heading line, matched as a whole line so a
	/// summary heading that merely starts the same way isn't mistaken for it.
	private static func personalNotesIndex(in lines: [String]) -> Int? {
		lines.firstIndex { $0.trimmingCharacters(in: .whitespaces) == personalNotesHeading }
	}

	/// Append a timestamped personal note to the meeting being recorded. Written
	/// straight into the note file (not buffered in memory), so a crash or a forced
	/// quit mid-meeting can't lose what you jotted.
	func addPersonalNote(_ text: String) {
		let line = text.trimmingCharacters(in: .whitespacesAndNewlines)
		guard !line.isEmpty, isRecording, let dir = settings.meetingsDirURL else { return }
		let audioBase = "recordings/Meeting \(stamp)"
		let url = currentNoteURL(audioBase: audioBase, in: dir,
			fallback: dir.appendingPathComponent("Meeting \(stamp).md"))
		Self.appendPersonalNote(line, to: url, at: Date().timeIntervalSince(recordStart ?? Date()))
		personalNoteCount += 1
		store.reload(folder: dir)
	}

	/// The note of the meeting being recorded (nil when not recording).
	private var recordingNoteURL: URL? {
		guard isRecording, let dir = settings.meetingsDirURL else { return nil }
		return currentNoteURL(audioBase: "recordings/Meeting \(stamp)", in: dir,
			fallback: dir.appendingPathComponent("Meeting \(stamp).md"))
	}

	/// The record panel's participants field differs from what's in the note.
	var recordingPeopleChanged: Bool {
		Self.parsePeopleInput(recordingPeopleDraft) != recordingPeople
	}

	/// Write the participants typed in the record panel into the live note's
	/// `people:`, where the pipeline reads them once the recording stops. Does
	/// nothing when the field is unedited, so it can't undo a change made elsewhere.
	func saveRecordingPeople() {
		guard recordingPeopleChanged, let url = recordingNoteURL,
			let content = try? String(contentsOf: url, encoding: .utf8) else { return }
		let people = Self.parsePeopleInput(recordingPeopleDraft)
		do {
			try Self.noteWithPeople(content, people).write(to: url, atomically: true, encoding: .utf8)
		} catch {
			status = "Couldn't save participants: \(error.localizedDescription)"
			return
		}
		recordingPeople = people
		recordingPeopleDraft = people.joined(separator: ", ")
		store.reload(folder: settings.meetingsDirURL)
	}

	/// Pick up participants edited elsewhere (under the meeting's title, or in
	/// Obsidian) - unless the field holds edits that aren't saved yet.
	func syncRecordingPeople() {
		guard !recordingPeopleChanged, let url = recordingNoteURL else { return }
		let onDisk = people(at: url)
		guard onDisk != recordingPeople else { return }
		recordingPeople = onDisk
		recordingPeopleDraft = onDisk.joined(separator: ", ")
	}

	/// Append `- [m:ss] text` to a note's `## My notes`, keeping what's already
	/// there (in the note or added from Obsidian) and leaving the rest untouched.
	/// Internal rather than private so the tests can drive it without a live
	/// recording.
	static func appendPersonalNote(_ text: String, to url: URL, at seconds: TimeInterval) {
		let content = (try? String(contentsOf: url, encoding: .utf8)) ?? ""
		let existing = existingPersonalNotes(in: content)
		let entry = "- [\(Transcriber.timestamp(seconds))] \(text)"
		let merged = existing.isEmpty ? entry : existing + "\n" + entry
		try? noteWithPersonalNotes(content, merged).write(to: url, atomically: true, encoding: .utf8)
	}

	/// The `## My notes` currently on disk for a meeting - re-read at write time
	/// rather than captured up front, so notes added (in the app or in Obsidian)
	/// while a minutes-long run is going aren't overwritten by the finished note.
	func personalNotes(at url: URL) -> String {
		Self.existingPersonalNotes(in: (try? String(contentsOf: url, encoding: .utf8)) ?? "")
	}

	/// Friendly whisper-model name from its file path, for the note's `model:`
	/// frontmatter - e.g. "…/ggml-large-v3-turbo.bin" -> "large-v3-turbo".
	private static func modelDisplayName(_ path: String) -> String {
		var name = (path as NSString).lastPathComponent
		if name.hasSuffix(".bin") { name = String(name.dropLast(4)) }
		if name.hasPrefix("ggml-") { name = String(name.dropFirst(5)) }
		return name
	}

	func finish(status: String) {
		DispatchQueue.main.async {
			self.busy = false
			self.progress = 1
			self.cancelToken = nil
			self.activeID = nil
			self.stopElapsedTimer()
			self.status = status
			self.store.reload(folder: self.settings.meetingsDirURL)
		}
	}

	// MARK: helpers

	/// Human-readable language for the `{{language}}` prompt slot. "auto" (or
	/// anything unknown) tells the model to match the transcript's language.
	private static func languageName(_ code: String) -> String {
		switch code {
		case "uk": return "Ukrainian"
		case "en": return "English"
		default: return "the same language as the transcript"
		}
	}

	private static func engine(from s: AppSettings) -> SummaryEngine? {
		switch s.summaryEngine {
		case "ollama": return .ollama(url: s.ollamaURL, model: s.ollamaModel)
		case "claude": return .claude(apiKey: s.claudeAPIKey, model: s.claudeModel)
		default: return nil
		}
	}

	/// `audioExt` is the extension of the kept tracks ("wav" or "m4a"), or nil when
	/// the audio was deleted after transcription.
	/// Internal rather than private so the tests can pin the note format (it has to
	/// stay byte-compatible with the Windows app - see NOTE-FORMAT.md).
	static func buildNote(title: String, date: String, audioBase: String, durationSeconds: Int, speakerCount: Int = 0, people: [String] = [], tags: [String] = [], source: String = "", personalNotes: String = "", summary: String, transcript: String, audioExt: String? = "wav", model: String = "", summaryModel: String = "") -> String {
		let audioName = (audioBase as NSString).lastPathComponent
		var s = "---\ntype: meeting\n\(tagsFrontmatter(people: people, own: tags))date: \(date)\naudio: \(audioBase)\n"
		// Where the audio came from when it wasn't recorded here (`import`).
		if !source.isEmpty { s += "source: \(source)\n" }
		if durationSeconds > 0 { s += "duration: \(durationSeconds)\n" }
		if speakerCount >= 2 { s += "speakers: \(speakerCount)\n" }
		// Who took part, as the user listed them (never generated).
		s += peopleFrontmatter(people)
		// Which whisper model produced this transcript - so a garbled note is
		// traceable to the model used (e.g. a weak default vs. large-v3-turbo).
		if !model.isEmpty { s += "model: \(model)\n" }
		// Which engine + model wrote the summary (`provider/model`), so summary
		// quality is comparable across engines on a real archive. Absent when the
		// note has no summary.
		if !summaryModel.isEmpty { s += "summary_model: \(summaryModel)\n" }
		s += "app_version: \(appVersion)\n"
		s += "---\n\n# \(title)\n\n"
		// Your own notes come first: they're what you wrote, and they stay above the
		// model's summary so re-generating never buries them.
		let mine = personalNotes.trimmingCharacters(in: .whitespacesAndNewlines)
		if !mine.isEmpty { s += "\(personalNotesHeading)\n\n" + mine + "\n\n" }
		if !summary.isEmpty { s += summary + "\n\n" }
		s += "## Transcript\n\n" + (transcript.isEmpty ? "_(no speech detected)_" : transcript) + "\n"
		// Embed the audio so Obsidian shows inline players. The app hides this
		// section (it has its own access to the recordings).
		s += "\n## Audio\n\n"
		if let ext = audioExt, source == importSource {
			// An imported file is one mixed track, stored as the system track.
			s += "**Recording**\n\n![[\(audioName).system.\(ext)]]\n"
		} else if let ext = audioExt {
			s += "**You (microphone)**\n\n![[\(audioName).mic.\(ext)]]\n\n"
			s += "**Them (system audio)**\n\n![[\(audioName).system.\(ext)]]\n"
		} else {
			s += "_Audio removed after transcription to save space._\n"
		}
		return s
	}


	/// Find an existing note that links the given audio base - matches even if the
	/// note file was renamed or moved to a folder during recording.
	static func existingNoteURL(audioBase: String, in dir: URL) -> URL? {
		for (url, _) in MeetingFolders.scan(dir).notes {
			let content = (try? String(contentsOf: url, encoding: .utf8)) ?? ""
			if frontmatterValue("audio", in: content) == audioBase { return url }
		}
		return nil
	}

	/// The note to write a finalized recording into. Prefers `preferredPath` (the
	/// note the controller has tracked for this recording since `start()`) when it
	/// still exists and links this recording, otherwise falls back to scanning for
	/// any note that links the recording. Returns nil only when no note links it,
	/// so the caller can create a fresh one. Trusting the tracked note first avoids
	/// spawning a duplicate when a frontmatter re-scan transiently misses the
	/// (possibly just-renamed) placeholder.
	static func targetNoteURL(preferredPath: String?, audioBase: String, in dir: URL) -> URL? {
		if let preferredPath, FileManager.default.fileExists(atPath: preferredPath) {
			let url = URL(fileURLWithPath: preferredPath)
			let content = (try? String(contentsOf: url, encoding: .utf8)) ?? ""
			if frontmatterValue("audio", in: content) == audioBase { return url }
		}
		return existingNoteURL(audioBase: audioBase, in: dir)
	}

	/// `activeID` read from a background queue without racing the main thread.
	private var trackedNotePath: String? {
		Thread.isMainThread ? activeID : DispatchQueue.main.sync { self.activeID }
	}

	/// The note to write into *right now*. Processing takes minutes, and the user
	/// can rename the note while it runs - so the destination has to be re-resolved
	/// at write time. A URL captured before the run would recreate the pre-rename
	/// filename and leave the vault with two notes for one meeting.
	func currentNoteURL(audioBase: String, in dir: URL, fallback: URL) -> URL {
		Self.targetNoteURL(preferredPath: trackedNotePath, audioBase: audioBase, in: dir) ?? fallback
	}

	/// Read a `key: value` line from a note's YAML frontmatter block.
	static func frontmatterValue(_ key: String, in content: String) -> String? {
		guard content.hasPrefix("---") else { return nil }
		var inBlock = false
		for (i, line) in content.components(separatedBy: "\n").enumerated() {
			if i == 0, line == "---" { inBlock = true; continue }
			if inBlock, line == "---" { break }
			if inBlock, line.hasPrefix("\(key):") {
				return line.dropFirst(key.count + 1).trimmingCharacters(in: .whitespaces)
			}
		}
		return nil
	}

	// MARK: auto-stop watchdog

	/// Start watching a live recording so one the user forgot to stop doesn't run
	/// forever: stop when the call goes silent, when the Mac sleeps / the screen
	/// locks, or at the safety cap. All gated by `settings.autoStopForgotten`,
	/// re-checked live so toggling the setting mid-recording takes effect.
	private func startWatchdog() {
		recordStart = Date()
		lastSound = Date()
		watchdog?.invalidate()
		watchdog = Timer.scheduledTimer(withTimeInterval: 5, repeats: true) { [weak self] _ in
			self?.watchdogTick()
		}
		let ws = NSWorkspace.shared.notificationCenter
		sleepObserver = ws.addObserver(forName: NSWorkspace.willSleepNotification, object: nil, queue: .main) { [weak self] _ in
			self?.autoStop(reason: "your Mac went to sleep")
		}
		lockObserver = DistributedNotificationCenter.default().addObserver(
			forName: Notification.Name("com.apple.screenIsLocked"), object: nil, queue: .main
		) { [weak self] _ in
			self?.autoStop(reason: "the screen locked")
		}
	}

	private func stopWatchdog() {
		watchdog?.invalidate(); watchdog = nil
		if let o = sleepObserver { NSWorkspace.shared.notificationCenter.removeObserver(o); sleepObserver = nil }
		if let o = lockObserver { DistributedNotificationCenter.default().removeObserver(o); lockObserver = nil }
		recordStart = nil; lastSound = nil
	}

	private func watchdogTick() {
		guard isRecording, settings.autoStopForgotten else { return }
		let now = Date()
		// Any sound on either track means the meeting is still live - reset the clock.
		if max(systemLevel, micLevel) > Self.silenceLevel { lastSound = now }

		if let start = recordStart, now.timeIntervalSince(start) >= Self.maxRecordingSeconds {
			autoStop(reason: "the \(Int(Self.maxRecordingSeconds / 3600))-hour limit was reached"); return
		}
		let silenceLimit = Double(max(1, settings.autoStopSilenceMinutes)) * 60
		if let last = lastSound, now.timeIntervalSince(last) >= silenceLimit {
			autoStop(reason: "the call was silent for \(settings.autoStopSilenceMinutes) min"); return
		}
	}

	/// Stop the current recording automatically and let the user know why. Honors
	/// the setting (sleep/lock can fire after it's toggled off) and no-ops if we're
	/// no longer recording.
	private func autoStop(reason: String) {
		guard isRecording, settings.autoStopForgotten else { return }
		status = "Auto-stopped recording (\(reason)). Processing…"
		Task { @MainActor in NotificationManager.shared.notifyAutoStopped(reason: reason) }
		stop()
	}

	func startElapsedTimer() {
		procStart = Date()
		progressAnchor = nil
		elapsed = "0s"
		remaining = ""
		procTimer?.invalidate()
		procTimer = Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { [weak self] _ in
			guard let self = self, let start = self.procStart else { return }
			let e = Date().timeIntervalSince(start)
			self.elapsed = Self.shortTime(e)
			self.remaining = self.estimateRemaining(elapsed: e)
		}
	}

	/// "Time left" string. Once real progress is flowing we extrapolate from the
	/// observed rate (works on the very first run, no learned estimate needed);
	/// before that we fall back to the up-front per-model estimate.
	private func estimateRemaining(elapsed e: TimeInterval) -> String {
		let p = progress
		// Anchor on the first meaningful progress sample (past the initial jump to
		// 5%), then extrapolate the remaining work from the rate since the anchor.
		if p > 0.07, p < 0.99 {
			if let a = progressAnchor, p > a.p + 0.01, e > a.t {
				let rate = (p - a.p) / (e - a.t)        // progress per second
				let rem = (1 - p) / max(rate, 0.0001)
				return rem > 2 ? "~\(Self.shortTime(rem)) left" : "finishing…"
			}
			if progressAnchor == nil { progressAnchor = (e, p) }
		}
		// Fallback: up-front estimate (seeded by model size, calibrated over runs).
		if estimatedTotal > 0 {
			let rem = estimatedTotal - e
			return rem > 2 ? "~\(Self.shortTime(rem)) left" : "finishing…"
		}
		return ""
	}

	// MARK: processing-time estimate (learned per transcription model)

	/// Set the up-front estimate from the audio length and the model's learned
	/// (or seeded) end-to-end processing rate.
	func beginEstimate(audioSeconds: Double, model: String) {
		let est = audioSeconds * Self.processingRate(forModel: model)
		DispatchQueue.main.async { self.estimatedTotal = est }
	}


	private func stopElapsedTimer() {
		procTimer?.invalidate()
		procTimer = nil
		remaining = ""
		estimatedTotal = 0
	}

	private static func timestamp() -> String {
		let f = DateFormatter()
		f.dateFormat = "yyyy-MM-dd HH-mm-ss"
		return f.string(from: Date())
	}
}
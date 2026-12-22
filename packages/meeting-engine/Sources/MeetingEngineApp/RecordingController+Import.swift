import Foundation
import UniformTypeIdentifiers
import MeetingEngineCore

// MARK: importing an existing audio file
//
// An imported file becomes an ordinary meeting: the audio is copied (converted)
// into the vault's recordings/ folder, a note appears in the list at once, and
// the usual pipeline runs. Afterwards everything works as for a recording -
// re-generate, trim, the player, My notes, participants.
//
// The file is one mixed track with no You/Them split, so it is stored as the
// *system* track (the player, trim and speaker recognition need no special
// case), its transcript lines are "Speaker", and the note says `source: import`.
// The original file is never touched.
extension RecordingController {
	/// `source:` frontmatter value of an imported meeting.
	static let importSource = "import"
	/// Transcript label for an imported (single-track) recording.
	static let importedSpeakerLabel = "Speaker"

	/// Audio formats the importer accepts (decoded by Core Audio's afconvert).
	static let importableTypes: [UTType] = [
		.mp3, .mpeg4Audio, .wav, UTType("public.aac-audio"), UTType("org.xiph.flac"),
	].compactMap { $0 }

	/// What the import form collected.
	struct ImportRequest: Identifiable {
		let id = UUID()
		let fileURL: URL
		var title: String
		var date: Date
		var people: [String] = []
	}

	/// A request pre-filled from the file: its name as the title, its creation
	/// time (else modification time) as the meeting's date.
	static func importRequest(for url: URL) -> ImportRequest {
		let values = try? url.resourceValues(forKeys: [.creationDateKey, .contentModificationDateKey])
		let date = values?.creationDate ?? values?.contentModificationDate ?? Date()
		return ImportRequest(fileURL: url, title: url.deletingPathExtension().lastPathComponent, date: date)
	}

	func importAudio(_ request: ImportRequest) {
		guard !busy, !isRecording else { return }
		guard let meetingsDir = settings.meetingsDirURL else {
			status = "Choose a notes folder in Settings (⌘,) before importing."
			return
		}
		let fm = FileManager.default
		let recordingsDir = meetingsDir.appendingPathComponent("recordings", isDirectory: true)
		try? fm.createDirectory(at: recordingsDir, withIntermediateDirectories: true)

		let stamp = Self.stampFormatter.string(from: request.date)
		let audioName = Self.uniqueName("Meeting \(stamp)") { name in
			["system.wav", "system.m4a", "mic.wav", "mic.m4a"].contains {
				fm.fileExists(atPath: recordingsDir.appendingPathComponent("\(name).\($0)").path)
			}
		}
		let audioBase = "recordings/\(audioName)"
		let wanted = Self.sanitizedTitle(request.title).isEmpty ? audioName : Self.sanitizedTitle(request.title)
		let title = Self.uniqueName(wanted) { fm.fileExists(atPath: meetingsDir.appendingPathComponent("\($0).md").path) }
		let noteURL = meetingsDir.appendingPathComponent("\(title).md")
		let people = Self.normalizedPeople(request.people)
		let source = request.fileURL

		// The meeting shows up in the list straight away, like a recording does.
		let placeholder = Self.buildNote(title: title, date: stamp, audioBase: audioBase, durationSeconds: 0,
			people: people, source: Self.importSource, summary: "", transcript: "_Importing \(source.lastPathComponent)…_")
		do { try placeholder.write(to: noteURL, atomically: true, encoding: .utf8) } catch {
			status = "Couldn't create the note: \(error.localizedDescription)"
			return
		}
		busy = true
		progress = 0
		status = "Importing \(source.lastPathComponent)…"
		activeID = noteURL.path
		store.reload(folder: meetingsDir)
		startElapsedTimer()
		let token = CancelToken()
		cancelToken = token
		let speakers = settings.speakerRecognitionEnabled ? settings.speakerCount : 0

		DispatchQueue.global(qos: .userInitiated).async { [weak self] in
			guard let self = self else { return }
			// Copy-convert into the vault as 16 kHz mono WAV - what whisper reads,
			// and ~115 MB an hour. The retention setting applies afterwards.
			let systemWav = recordingsDir.appendingPathComponent("\(audioName).system.wav").path
			let micWav = recordingsDir.appendingPathComponent("\(audioName).mic.wav").path   // never created
			let accessing = source.startAccessingSecurityScopedResource()
			let converted = Self.convertForImport(source.path, to: systemWav)
			if accessing { source.stopAccessingSecurityScopedResource() }
			guard converted else {
				try? fm.removeItem(atPath: systemWav)
				try? fm.removeItem(at: noteURL)
				self.finish(status: "Couldn't read \(source.lastPathComponent) - is it an MP3, M4A, WAV, AAC or FLAC audio file?")
				return
			}
			let dur = Self.audioDurationSeconds(systemWav: systemWav, micWav: micWav)
			let lang = self.settings.language.isEmpty ? "auto" : self.settings.language
			let estModel = self.settings.transcriptionModelPath(for: lang)
			self.beginEstimate(audioSeconds: Double(dur), model: estModel)

			func write(summary: String, transcript: String, audioExt: String?, model: String = "", summaryModel: String = "") throws -> URL {
				// Re-resolved at write time: the note may have been renamed meanwhile.
				let outURL = self.currentNoteURL(audioBase: audioBase, in: meetingsDir, fallback: noteURL)
				let note = Self.buildNote(title: outURL.deletingPathExtension().lastPathComponent, date: stamp,
					audioBase: audioBase, durationSeconds: dur, speakerCount: speakers, people: self.people(at: outURL), tags: self.ownTags(at: outURL),
					source: Self.importSource, personalNotes: self.personalNotes(at: outURL), summary: summary,
					transcript: transcript, audioExt: audioExt, model: model, summaryModel: summaryModel)
				try note.write(to: outURL, atomically: true, encoding: .utf8)
				return outURL
			}

			do {
				let liveURL = self.currentNoteURL(audioBase: audioBase, in: meetingsDir, fallback: noteURL)
				let (transcript, summary, model, summaryModel, summaryError) = try self.transcribeAndSummarize(
					systemWav: systemWav, micWav: micWav, speakerCount: speakers, people: self.people(at: liveURL),
					personalNotes: self.personalNotes(at: liveURL), imported: true, cancel: token)
				let policy = self.settings.transcribeMeetings ? self.settings.audioRetention : "original"
				if policy != "original" { DispatchQueue.main.async { self.status = "Optimizing audio…" } }
				let audioExt = Self.finalizeAudio(systemWav: systemWav, micWav: micWav, policy: policy)
				let outURL = try write(summary: summary, transcript: transcript, audioExt: audioExt, model: model, summaryModel: summaryModel)
				Self.recordRate(audioSeconds: Double(dur), model: estModel, processingSeconds: Date().timeIntervalSince(self.procStart ?? Date()))
				let name = outURL.deletingPathExtension().lastPathComponent
				if let summaryError {
					self.finish(status: "⚠️ Imported \(name) - summary failed: \(summaryError)")
				} else {
					self.finish(status: "✅ Imported \(name)" + Self.audioStatusSuffix(policy))
				}
			} catch is CancelledError {
				_ = try? write(summary: "", transcript: "_Import stopped. Open this meeting and click Re-generate to process it._", audioExt: "wav")
				self.finish(status: "Stopped - re-generate the imported meeting when ready")
			} catch {
				_ = try? write(summary: "", transcript: "_Processing failed: \(error). Click Re-generate to try again._", audioExt: "wav")
				self.finish(status: "Failed: \(error)")
			}
		}
	}

	/// Decode any Core Audio-readable file into a 16 kHz mono 16-bit WAV.
	static func convertForImport(_ input: String, to output: String) -> Bool {
		let p = Process()
		p.executableURL = URL(fileURLWithPath: "/usr/bin/afconvert")
		p.arguments = ["-f", "WAVE", "-d", "LEI16@16000", "-c", "1", input, output]
		p.standardOutput = Pipe(); p.standardError = Pipe()
		do { try p.run() } catch { return false }
		p.waitUntilExit()
		return p.terminationStatus == 0 && audioDurationSeconds(systemWav: output, micWav: "") > 0
	}

	/// `base`, or `base (2)`, `base (3)`, … - the first that isn't taken.
	static func uniqueName(_ base: String, taken: (String) -> Bool) -> String {
		guard taken(base) else { return base }
		var n = 2
		while taken("\(base) (\(n))") { n += 1 }
		return "\(base) (\(n))"
	}

	/// A title made safe as a file name (no path separators or colons).
	static func sanitizedTitle(_ title: String) -> String {
		title.components(separatedBy: CharacterSet(charactersIn: "/\\:")).joined(separator: "-")
			.trimmingCharacters(in: .whitespacesAndNewlines)
	}

	static let stampFormatter: DateFormatter = {
		let f = DateFormatter()
		f.locale = Locale(identifier: "en_US_POSIX")
		f.dateFormat = "yyyy-MM-dd HH-mm-ss"
		return f
	}()
}

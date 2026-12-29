import SwiftUI
import AppKit

struct MeetingDetail: View {
	let meeting: Meeting
	let content: String
	let busy: Bool
	let progress: Double
	let status: String
	let eta: String
	/// Folders it can be moved to, and whether it can be moved right now.
	let folders: [String]
	let canMove: Bool
	let onMove: (String) -> Void
	let onMoveToNewFolder: () -> Void
	let onRename: (String) -> Void
	let onRegenerate: (Int?) -> Void
	let onCompress: () -> Void
	let onDelete: () -> Void
	let onCancel: () -> Void
	/// Persist the meeting's `## My notes` section (the user's own notes).
	let onSaveNotes: (String) -> Void
	/// Everyone from all meetings, to choose participants from.
	let peopleChoices: [String]
	/// Persist the meeting's participants (`people:` frontmatter).
	let onSavePeople: ([String]) -> Void
	/// List the meetings a participant took part in.
	let onShowPerson: (String) -> Void
	@EnvironmentObject var settings: AppSettings
	@Environment(\.openWindow) private var openWindow

	/// True when this meeting still has uncompressed WAV tracks on disk.
	private var hasUncompressedAudio: Bool {
		guard let dir = settings.meetingsDirURL else { return false }
		let base = RecordingController.frontmatterValue("audio", in: content) ?? "recordings/\(meeting.title)"
		return ["mic.wav", "system.wav"].contains {
			FileManager.default.fileExists(atPath: dir.appendingPathComponent(base + "." + $0).path)
		}
	}
	@State private var titleField = ""
	@State private var confirmingDelete = false
	@State private var copied = false
	@State private var tab = 0
	/// Per-meeting remote-speaker count (experimental); seeded from the note.
	@State private var speakerCount = 0
	/// The `## My notes` section being edited, and what's currently on disk - the
	/// two differ exactly while there are unsaved edits.
	@State private var notesDraft = ""
	@State private var savedNotes = ""
	/// Participants as typed (comma-separated), and what's on disk.
	@State private var peopleDraft = ""
	@State private var savedPeople: [String] = []
	@StateObject private var player = MeetingAudioPlayer()

	/// The meeting's playable tracks (mic + system), preferring the uncompressed
	/// WAVs but falling back to the compressed m4a after the audio was shrunk.
	private var audioURLs: [URL] {
		guard let dir = settings.meetingsDirURL else { return [] }
		let base = RecordingController.frontmatterValue("audio", in: content) ?? "recordings/\(meeting.title)"
		return ["mic", "system"].compactMap { part -> URL? in
			for ext in ["wav", "m4a"] {
				let u = dir.appendingPathComponent("\(base).\(part).\(ext)")
				if FileManager.default.fileExists(atPath: u.path) { return u }
			}
			return nil
		}
	}

	var body: some View {
		VStack(alignment: .leading, spacing: 0) {
			HStack(spacing: 12) {
				TextField("Title", text: $titleField)
					.textFieldStyle(.plain)
					.font(.title2.weight(.semibold))
					.lineLimit(1)
					.frame(minWidth: 140, maxWidth: .infinity, alignment: .leading)
					.layoutPriority(1)
					.onSubmit { onRename(titleField) }
				// Icon-only, borderless actions with a fixed size: bordered buttons are
				// wide enough on macOS 26 that a row of them squeezed the title field
				// down to an invisible sliver in a normal-width window.
				HStack(spacing: 10) {
					Button {
						NSPasteboard.general.clearContents()
						NSPasteboard.general.setString(copyText(for: tab), forType: .string)
						copied = true
						DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { copied = false }
					} label: { Image(systemName: copied ? "checkmark" : "doc.on.doc") }
						.help(tab == 0 ? "Copy summary" : tab == 1 ? "Copy transcript"
							: tab == 2 ? "Copy your notes" : "Copy full note as Markdown")
					Button { onRename(titleField) } label: { Image(systemName: "pencil") }
						.help("Rename")
						.disabled(titleField.trimmingCharacters(in: .whitespaces).isEmpty || titleField == meeting.title)
					Button { onRegenerate(settings.speakerRecognitionEnabled ? speakerCount : nil) } label: { Image(systemName: "arrow.clockwise") }
						.help("Re-transcribe & summarize")
						.disabled(busy)
					// Cut the tail off a recording the user forgot to stop; opens a
					// dedicated trim window. Needs playable audio to trim.
					if !audioURLs.isEmpty && !busy {
						Button { openWindow(id: "audio-trim", value: meeting.id) } label: { Image(systemName: "scissors") }
							.help("Trim recording (cut off the start or the end)")
					}
					// Only offer Compress when the meeting is idle and still has WAVs -
					// i.e. an interrupted/failed recording. During normal processing the
					// pipeline compresses at the end, so showing it then just looks like
					// auto-compression didn't happen (the busy bar already reports it).
					if hasUncompressedAudio && !busy {
						Button { onCompress() } label: { Image(systemName: "arrow.down.right.and.arrow.up.left") }
							.help("Compress audio to save space (no re-transcribing)")
					}
					Button(role: .destructive) { confirmingDelete = true } label: { Image(systemName: "trash") }
						.help("Delete meeting")
						.disabled(busy)
				}
				.buttonStyle(.borderless)
				.imageScale(.large)
				.fixedSize()
			}
			.padding(.horizontal, 20).padding(.top, 18).padding(.bottom, 10)
			.confirmationDialog("Delete “\(meeting.title)”?", isPresented: $confirmingDelete) {
				Button("Delete meeting & recording", role: .destructive, action: onDelete)
				Button("Cancel", role: .cancel) {}
			} message: {
				Text("This removes the note and its audio recordings. This can't be undone.")
			}

			HStack(spacing: 14) {
				if meeting.durationSeconds > 0 {
					Label("Duration \(durationLabel(meeting.durationSeconds))", systemImage: "clock")
				}
				Menu {
					MoveMenuItems(folders: folders, current: meeting.folder, onMove: onMove, onNewFolder: onMoveToNewFolder)
				} label: {
					Label(meeting.folder.isEmpty ? "No folder" : meeting.folder, systemImage: "folder")
				}
				.menuStyle(.borderlessButton).fixedSize()
				.disabled(!canMove)
				.help(canMove ? "Move to a folder" : "Can be moved once recording and processing are done")
			}
			.font(.caption).foregroundStyle(.secondary)
			.padding(.horizontal, 20).padding(.bottom, 8)

			participantsRow
				.padding(.horizontal, 20).padding(.bottom, 8)

			// Listen to the meeting: both tracks mixed into one transport.
			if !audioURLs.isEmpty {
				AudioPlayerView(player: player)
			}

			if settings.speakerRecognitionEnabled && !busy {
				HStack(spacing: 6) {
					Image(systemName: "person.2").foregroundStyle(.secondary)
					Picker("Speakers", selection: $speakerCount) {
						Text("Auto-detect").tag(0)
						ForEach(2...8, id: \.self) { Text("\($0)").tag($0) }
					}
					.labelsHidden().fixedSize()
					Text("remote speakers · Re-generate to apply")
						.font(.caption).foregroundStyle(.secondary)
				}
				.font(.caption)
				.padding(.horizontal, 20).padding(.bottom, 8)
			}

			if noteIsOutdated(meeting.appVersion) && !busy {
				HStack(spacing: 10) {
					Image(systemName: "sparkles").foregroundStyle(.orange)
					VStack(alignment: .leading, spacing: 2) {
						Text("Generated with an older version" + (meeting.appVersion.isEmpty ? "" : " (\(meeting.appVersion))"))
							.font(.caption.weight(.semibold))
						Text("This app (\(appVersion)) improves the summary structure & quality. Re-generate to refresh this note.")
							.font(.caption).foregroundStyle(.secondary)
					}
					Spacer(minLength: 8)
					Button("Re-generate") { onRegenerate(settings.speakerRecognitionEnabled ? speakerCount : nil) }
						.controlSize(.small)
				}
				.padding(12)
				.background(RoundedRectangle(cornerRadius: 10).fill(Color.orange.opacity(0.12)))
				.padding(.horizontal, 20).padding(.bottom, 8)
			}

			if busy {
				HStack(spacing: 12) {
					VStack(alignment: .leading, spacing: 4) {
						ProgressView(value: progress).progressViewStyle(.linear)
						Text(eta.isEmpty ? status : "\(status)  ·  \(eta)")
							.font(.caption).foregroundStyle(.secondary)
					}
					Button("Stop", role: .destructive) { onCancel() }
						.controlSize(.small)
				}
				.padding(.horizontal, 20).padding(.bottom, 10)
			}

			Divider()

			TabView(selection: $tab) {
				ScrollView {
					NoteView(markdown: content, only: .summary)
						.frame(maxWidth: .infinity, alignment: .leading).padding(20)
				}
				.tabItem { Label("Summary", systemImage: "text.alignleft") }
				.tag(0)

				ScrollView {
					NoteView(markdown: content, only: .transcript)
						.frame(maxWidth: .infinity, alignment: .leading).padding(20)
				}
				.tabItem { Label("Transcript", systemImage: "waveform") }
				.tag(1)

				notesEditor
					.tabItem { Label("My notes", systemImage: "square.and.pencil") }
					.tag(2)

				ScrollView {
					Text(content)
						.font(.system(.body, design: .monospaced))
						.textSelection(.enabled)
						.frame(maxWidth: .infinity, alignment: .leading).padding(20)
				}
				.tabItem { Label("Markdown", systemImage: "curlybraces") }
				.tag(3)
			}
			.padding(8)
		}
		.onChange(of: content) {
			// Keep the editor in step with the file (a note added from the record
			// panel, a re-generate) - but never overwrite edits you haven't saved.
			if notesDraft.trimmingCharacters(in: .whitespacesAndNewlines) == savedNotes { seedNotes() }
			if !peopleChanged { seedPeople() }
		}
		.onAppear {
			titleField = meeting.title; speakerCount = meeting.speakerCount; seedNotes(); seedPeople()
			let urls = audioURLs
			Task { await player.load(urls: urls) }
		}
		.onChange(of: meeting.id) {
			titleField = meeting.title; speakerCount = meeting.speakerCount; seedNotes(); seedPeople()
			let urls = audioURLs
			Task { await player.load(urls: urls) }
		}
		// After a trim the meeting keeps its id but the audio got shorter - force
		// the player to reload so its timeline matches the trimmed recording.
		.onChange(of: meeting.durationSeconds) {
			let urls = audioURLs
			player.teardown()
			Task { await player.load(urls: urls) }
		}
		.onDisappear { player.teardown() }
	}

	/// Your own notes for this meeting: free-form Markdown, saved into the note's
	/// `## My notes` section. Nothing here is ever rewritten by a re-generate, so
	/// it's safe to keep the things the transcript can't know.
	@ViewBuilder private var notesEditor: some View {
		VStack(alignment: .leading, spacing: 8) {
			Text("Your own notes. Kept above the summary in the note, and never overwritten when the meeting is re-generated - the next summary takes them into account.")
				.font(.caption).foregroundStyle(.secondary)
			TextEditor(text: $notesDraft)
				.font(.body)
				.scrollContentBackground(.hidden)
				.padding(8)
				.background(RoundedRectangle(cornerRadius: 8).fill(Color.secondary.opacity(0.07)))
				.frame(minHeight: 160)
			HStack(spacing: 10) {
				Button("Save notes") { saveNotes() }
					.buttonStyle(.borderedProminent)
					.disabled(!notesChanged)
				if notesChanged {
					Text("Unsaved changes").font(.caption).foregroundStyle(.secondary)
				} else if !savedNotes.isEmpty {
					Label("Saved in the note", systemImage: "checkmark")
						.font(.caption).foregroundStyle(.secondary)
				}
			}
		}
		.padding(20)
	}

	/// Who took part: a comma-separated field saved into the note's `people:`
	/// frontmatter. Return or Save writes it; nothing generated ever overwrites it.
	@ViewBuilder private var participantsRow: some View {
		VStack(alignment: .leading, spacing: 6) {
		HStack(spacing: 6) {
			Image(systemName: "person.2").foregroundStyle(.secondary)
				.help("Participants - saved as people: in the note's properties, given to transcription and the summary")
			TextField("Participants (comma-separated)", text: $peopleDraft)
				.textFieldStyle(.roundedBorder)
				.onSubmit { savePeople() }
			PeoplePicker(text: $peopleDraft, choices: peopleChoices, onPick: savePeople)
			if peopleChanged {
				Button("Save") { savePeople() }.controlSize(.small)
			}
		}
		if !savedPeople.isEmpty {
			ScrollView(.horizontal, showsIndicators: false) {
				HStack(spacing: 6) {
					ForEach(savedPeople, id: \.self) { name in
						Button { onShowPerson(name) } label: {
							Text(name)
								.padding(.horizontal, 8).padding(.vertical, 2)
								.background(Capsule().fill(brand.opacity(0.15)))
						}
						.buttonStyle(.plain)
						.help("Show meetings with \(name)")
					}
				}
			}
		}
		}
		.font(.callout)
	}

	private var peopleChanged: Bool {
		RecordingController.parsePeopleInput(peopleDraft) != savedPeople
	}

	private func seedPeople() {
		savedPeople = RecordingController.people(in: content)
		peopleDraft = savedPeople.joined(separator: ", ")
	}

	private func savePeople() {
		let people = RecordingController.parsePeopleInput(peopleDraft)
		onSavePeople(people)
		savedPeople = people
		peopleDraft = people.joined(separator: ", ")
	}

	private var notesChanged: Bool {
		notesDraft.trimmingCharacters(in: .whitespacesAndNewlines) != savedNotes
	}

	/// Re-read the meeting's own notes from the note on disk.
	private func seedNotes() {
		savedNotes = RecordingController.existingPersonalNotes(in: content)
		notesDraft = savedNotes
	}

	private func saveNotes() {
		let trimmed = notesDraft.trimmingCharacters(in: .whitespacesAndNewlines)
		onSaveNotes(trimmed)
		savedNotes = trimmed
		notesDraft = trimmed
	}

	/// Markdown to copy for the active tab: summary, transcript, your notes, or
	/// the full note.
	private func copyText(for tab: Int) -> String {
		switch tab {
		case 0: return Self.summaryMarkdown(content)
		case 1: return Self.transcriptMarkdown(content)
		case 2: return savedNotes
		default: return content
		}
	}

	private static func stripFrontmatter(_ content: String) -> String {
		guard content.hasPrefix("---"),
			let end = content.range(of: "\n---", range: content.index(content.startIndex, offsetBy: 3)..<content.endIndex)
		else { return content }
		return String(content[end.upperBound...])
	}

	/// Title + summary sections (everything before the Transcript), no frontmatter.
	private static func summaryMarkdown(_ content: String) -> String {
		var s = stripFrontmatter(content)
		if let r = s.range(of: "\n## Transcript") { s = String(s[..<r.lowerBound]) }
		// Your own notes have their own tab (and their own Copy) - copying "the
		// summary" should hand over the model's part of the note, not yours.
		s = RecordingController.noteWithPersonalNotes(s, "")
		return s.trimmingCharacters(in: .whitespacesAndNewlines)
	}

	/// Just the Transcript section body (between `## Transcript` and `## Audio`).
	private static func transcriptMarkdown(_ content: String) -> String {
		let s = stripFrontmatter(content)
		guard let start = s.range(of: "## Transcript") else { return "" }
		var t = String(s[start.upperBound...])
		if let audio = t.range(of: "\n## Audio") { t = String(t[..<audio.lowerBound]) }
		return t.trimmingCharacters(in: .whitespacesAndNewlines)
	}
}

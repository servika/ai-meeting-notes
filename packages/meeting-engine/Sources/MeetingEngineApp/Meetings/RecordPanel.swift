import SwiftUI
import AppKit

struct RecordPanel: View {
	@EnvironmentObject var controller: RecordingController
	@EnvironmentObject var settings: AppSettings
	@EnvironmentObject var store: MeetingStore
	@EnvironmentObject var detector: MeetingDetector
	/// The personal note being typed during a live recording (sent on ⏎).
	@State private var noteDraft = ""
	@FocusState private var noteFieldFocused: Bool
	@FocusState private var peopleFieldFocused: Bool
	/// The import form, once a file has been picked.
	@State private var importRequest: RecordingController.ImportRequest?

	/// Title of the meeting currently being processed (derived from its note path).
	private var activeTitle: String? {
		guard let id = controller.activeID else { return nil }
		return ((id as NSString).lastPathComponent as NSString).deletingPathExtension
	}

	var body: some View {
		VStack(alignment: .leading, spacing: 10) {
			// "Meeting detected" is surfaced as a desktop floating card (see
			// MeetingPromptController), not an in-app banner, so it reaches you while
			// you're in your meeting app rather than only inside this window.
			// No notes folder yet: recording can't save anywhere, so make the fix
			// obvious instead of silently doing nothing when Record is clicked.
			if settings.meetingsDirURL == nil && !controller.isRecording && !controller.busy {
				HStack(spacing: 8) {
					Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.orange)
					VStack(alignment: .leading, spacing: 1) {
						Text("Choose a notes folder to start").font(.caption.weight(.semibold))
						Text("Meetings are saved as Markdown in a folder you pick.")
							.font(.caption2).foregroundStyle(.secondary)
					}
					Spacer(minLength: 4)
					SettingsLink { Text("Open Settings") }
						.controlSize(.small).buttonStyle(.borderedProminent)
				}
				.padding(10)
				.background(RoundedRectangle(cornerRadius: 10).fill(Color.orange.opacity(0.12)))
				.transition(.opacity)
			}

			if let warning = controller.captureWarning {
				HStack(alignment: .top, spacing: 8) {
					Image(systemName: "mic.slash.fill").foregroundStyle(.red)
					Text(warning).font(.caption).fixedSize(horizontal: false, vertical: true)
					Spacer(minLength: 4)
					Button { controller.captureWarning = nil } label: { Image(systemName: "xmark") }
						.buttonStyle(.borderless).help("Dismiss")
				}
				.padding(10)
				.background(RoundedRectangle(cornerRadius: 10).fill(Color.red.opacity(0.12)))
			}

			HStack(spacing: 6) {
				Image(systemName: "globe").foregroundStyle(.secondary)
				Picker("Language", selection: $settings.language) {
					ForEach(meetingLanguages, id: \.code) { Text($0.name).tag($0.code) }
				}
				.labelsHidden()
			}
			.help("Pick the meeting's language for better accuracy")
			.disabled(controller.isRecording || controller.busy)

			if settings.speakerRecognitionEnabled {
				HStack(spacing: 6) {
					Image(systemName: "person.2").foregroundStyle(.secondary)
					Picker("Speakers", selection: $settings.speakerCount) {
						Text("Auto-detect").tag(0)
						ForEach(2...8, id: \.self) { Text("\($0) speakers").tag($0) }
					}
					.labelsHidden()
				}
				.help("How many people are on the other side of the call (improves speaker recognition)")
				.disabled(controller.isRecording || controller.busy)
			}

			Button(action: { controller.toggle() }) {
				Label(controller.isRecording ? "Stop & Transcribe" : "Record",
					systemImage: controller.isRecording ? "stop.fill" : "record.circle")
					.frame(maxWidth: .infinity)
			}
			.buttonStyle(.borderedProminent)
			.controlSize(.large)
			.tint(controller.isRecording ? .red : brand)
			.disabled(controller.busy || (settings.meetingsDirURL == nil && !controller.isRecording))
			.help(settings.meetingsDirURL == nil ? "Choose a notes folder in Settings first" : "")

			// Add a meeting from an existing audio file instead of recording one.
			if !controller.isRecording {
				Button(action: pickImport) {
					Label("Import Audio…", systemImage: "square.and.arrow.down")
						.frame(maxWidth: .infinity)
				}
				.controlSize(.regular)
				.disabled(controller.busy || settings.meetingsDirURL == nil)
				.help("Transcribe and summarize an existing recording (MP3, M4A, WAV, AAC, FLAC) - ⌘O")
			}

			// Who's on the call: saved into the note's `people:` on ⏎ or when leaving
			// the field, so transcription and the summary get the names.
			if controller.isRecording {
				HStack(spacing: 6) {
					Image(systemName: "person.2").foregroundStyle(.secondary)
					TextField("Participants (comma-separated)", text: $controller.recordingPeopleDraft)
						.textFieldStyle(.roundedBorder)
						.focused($peopleFieldFocused)
						.onSubmit { controller.saveRecordingPeople() }
					PeoplePicker(text: $controller.recordingPeopleDraft,
						choices: MeetingPeople.choices(in: store.meetings)) { controller.saveRecordingPeople() }
					if controller.recordingPeopleChanged {
						Button("Save") { controller.saveRecordingPeople() }.controlSize(.small)
					}
				}
				.help("Who takes part - saved in the note, given to transcription and the summary (⏎)")
			}

			// Jot something down mid-meeting: it lands in the note under "My notes",
			// stamped with the time it was written, and the summary takes it into
			// account. Only while recording - afterwards the meeting's Notes tab is
			// the place to edit them.
			if controller.isRecording {
				HStack(spacing: 6) {
					Image(systemName: "square.and.pencil").foregroundStyle(.secondary)
					TextField("Add a personal note…", text: $noteDraft)
						.textFieldStyle(.roundedBorder)
						.focused($noteFieldFocused)
						.onSubmit(addNote)
					Button(action: addNote) { Image(systemName: "plus.circle.fill") }
						.buttonStyle(.borderless)
						.disabled(noteDraft.trimmingCharacters(in: .whitespaces).isEmpty)
						.help("Add this note to the meeting (⏎)")
				}
				if controller.personalNoteCount > 0 {
					Text("\(controller.personalNoteCount) note\(controller.personalNoteCount == 1 ? "" : "s") added to this meeting")
						.font(.caption2).foregroundStyle(.secondary)
				}
			}

			if controller.busy {
				if let title = activeTitle {
					Text(title)
						.font(.caption.weight(.semibold))
						.lineLimit(2).fixedSize(horizontal: false, vertical: true)
				}
				ProgressView(value: controller.progress).progressViewStyle(.linear)
				HStack {
					Text("\(Int(controller.progress * 100))%")
					if !controller.remaining.isEmpty {
						Spacer()
						Text(controller.remaining)
					}
					Spacer()
					Text(controller.elapsed)
				}
				.font(.caption).foregroundStyle(.secondary)
				Button("Stop processing", role: .destructive) { controller.cancelProcessing() }
					.controlSize(.small)
			} else {
				LevelBar(label: "System", level: controller.systemLevel)
				LevelBar(label: "Mic", level: controller.micLevel)
			}

			Text(controller.status)
				.font(.caption).foregroundStyle(.secondary)
				.lineLimit(3).fixedSize(horizontal: false, vertical: true)
		}
		.animation(.default, value: detector.suggestRecording)
		.onChange(of: controller.isRecording) {
			// Once recording, drop the nudge for this call so it doesn't reappear
			// after the recording stops while the meeting is still going.
			if controller.isRecording { detector.dismiss() }
			noteDraft = ""
		}
		.onChange(of: peopleFieldFocused) {
			if !peopleFieldFocused { controller.saveRecordingPeople() }
		}
		// The same list can be edited under the meeting's title - keep in step.
		.onChange(of: store.meetings) { controller.syncRecordingPeople() }
		// "Add a Note…" in the menu bar brings the window up with the cursor already
		// in the field - you're in your meeting app, not in ours, when you need it.
		.onReceive(NotificationCenter.default.publisher(for: .focusPersonalNote)) { _ in
			if controller.isRecording { noteFieldFocused = true }
		}
		.onReceive(NotificationCenter.default.publisher(for: .importAudio)) { _ in pickImport() }
		.sheet(item: $importRequest) { request in
			ImportAudioSheet(request: request, peopleChoices: MeetingPeople.choices(in: store.meetings)) { controller.importAudio($0) }
				.environmentObject(settings)
		}
	}

	private func pickImport() {
		guard !controller.isRecording, !controller.busy, settings.meetingsDirURL != nil else { return }
		if let url = chooseAudioFileToImport() {
			importRequest = RecordingController.importRequest(for: url)
		}
	}

	private func addNote() {
		let text = noteDraft.trimmingCharacters(in: .whitespacesAndNewlines)
		guard !text.isEmpty else { return }
		controller.addPersonalNote(text)
		noteDraft = ""
		noteFieldFocused = true
	}
}

extension Notification.Name {
	/// Posted from the menu bar to put the cursor in the personal-note field.
	static let focusPersonalNote = Notification.Name("focusPersonalNote")
}

struct LevelBar: View {
	let label: String
	let level: Float
	var body: some View {
		HStack(spacing: 8) {
			Text(label).font(.caption).foregroundStyle(.secondary).frame(width: 48, alignment: .leading)
			GeometryReader { geo in
				ZStack(alignment: .leading) {
					Capsule().fill(Color.secondary.opacity(0.15))
					Capsule().fill(brand.opacity(0.8))
						.frame(width: max(2, geo.size.width * CGFloat(min(max(level, 0), 1))))
				}
			}
			.frame(height: 6)
		}
	}
}

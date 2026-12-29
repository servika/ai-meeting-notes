import SwiftUI
import AppKit

/// The short form shown before an audio file is imported: everything is
/// pre-filled from the file and can be changed. Imports become ordinary
/// meetings - see RecordingController+Import.
struct ImportAudioSheet: View {
	@EnvironmentObject var settings: AppSettings
	@State var request: RecordingController.ImportRequest
	let peopleChoices: [String]
	let onImport: (RecordingController.ImportRequest) -> Void
	@Environment(\.dismiss) private var dismiss
	@State private var peopleText = ""

	var body: some View {
		VStack(alignment: .leading, spacing: 14) {
			Label(request.fileURL.lastPathComponent, systemImage: "waveform")
				.font(.headline).lineLimit(1).truncationMode(.middle)
			Form {
				TextField("Title", text: $request.title)
				DatePicker("Date", selection: $request.date)
				Picker("Language", selection: $settings.language) {
					ForEach(meetingLanguages, id: \.code) { Text($0.name).tag($0.code) }
				}
				LabeledContent("Participants") {
					HStack(spacing: 6) {
						TextField("Participants", text: $peopleText, prompt: Text("Comma-separated (optional)"))
							.labelsHidden()
						PeoplePicker(text: $peopleText, choices: peopleChoices)
					}
				}
			}
			.formStyle(.grouped)
			Text("The file is copied into your notes folder and processed like a recording; the original stays where it is. One mixed track has no You / Them split, so lines are labeled Speaker.")
				.font(.caption).foregroundStyle(.secondary)
				.fixedSize(horizontal: false, vertical: true)
			HStack {
				Spacer()
				Button("Cancel", role: .cancel) { dismiss() }
					.keyboardShortcut(.cancelAction)
				Button("Import") {
					var r = request
					r.people = RecordingController.parsePeopleInput(peopleText)
					onImport(r)
					dismiss()
				}
				.keyboardShortcut(.defaultAction)
				.buttonStyle(.borderedProminent)
				.disabled(request.title.trimmingCharacters(in: .whitespaces).isEmpty)
			}
		}
		.padding(20)
		.frame(width: 460)
	}
}

/// Pick an audio file to import (MP3, M4A, WAV, AAC, FLAC).
@MainActor func chooseAudioFileToImport() -> URL? {
	let panel = NSOpenPanel()
	panel.title = "Import Audio"
	panel.prompt = "Choose"
	panel.allowedContentTypes = RecordingController.importableTypes
	panel.allowsMultipleSelection = false
	panel.canChooseDirectories = false
	return panel.runModal() == .OK ? panel.url : nil
}

extension Notification.Name {
	/// Posted by File → Import Audio… (⌘O) to start an import from the main window.
	static let importAudio = Notification.Name("importAudio")
}

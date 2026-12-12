import SwiftUI
import MeetingEngineCore

/// Settings → Transcription → Parakeet (experimental): model status + download.
/// Only shown when the experiment is on and its helpers are installed.
struct ParakeetSection: View {
	@EnvironmentObject var settings: AppSettings
	@StateObject private var downloader = ModelDownloader()

	private var modelExists: Bool { modelFileExists(settings.parakeetModelPath) }
	private var lang: String { settings.language.isEmpty ? "auto" : settings.language }

	var body: some View {
		if settings.isEnabled(.parakeetEngine), ParakeetTranscriber.toolsUnavailableReason() == nil {
			Section("Parakeet engine (experimental)") {
				HStack {
					Text("Model")
					Spacer()
					Text((settings.parakeetModelPath as NSString).lastPathComponent)
						.foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
					Image(systemName: modelExists ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
						.foregroundStyle(modelExists ? .green : .orange)
				}
				if !modelExists {
					HStack {
						Text("Parakeet TDT 0.6B v3 (≈670 MB, NVIDIA, CC BY 4.0).")
							.font(.caption).foregroundStyle(.secondary)
						Spacer()
						Button("Download") {
							downloader.download(url: ParakeetTranscriber.modelDownloadURL,
								fileName: ParakeetTranscriber.defaultModelFileName) { url in
								if let url = url { settings.parakeetModelPath = url.path }
							}
						}
						.disabled(downloader.isDownloading)
					}
					stageNote("Until the model is downloaded, meetings are transcribed with whisper.")
				}
				if !ParakeetTranscriber.covers(lang) {
					stageNote("Parakeet doesn't cover \"\(lang)\" - meetings in that language use whisper.")
				}
				Text("Used instead of whisper for every new recording and re-generate. Covers 25 European languages (incl. Ukrainian, Russian, English). Parakeet takes no vocabulary hint, but the summary still gets it as the correct spellings (and is told English terms may come out in Cyrillic). Parts it reads unsurely are re-read by the whisper model below. Turn it off under General → Experimental features.")
					.font(.caption).foregroundStyle(.secondary)
					.fixedSize(horizontal: false, vertical: true)
				if downloader.isDownloading {
					ProgressView(value: downloader.progress).progressViewStyle(.linear)
					Text("\(downloader.message)  \(Int(downloader.progress * 100))%")
						.font(.caption).foregroundStyle(.secondary)
				} else if !downloader.message.isEmpty {
					Text(downloader.message).font(.caption).foregroundStyle(.secondary)
				}
			}
		}
	}
}

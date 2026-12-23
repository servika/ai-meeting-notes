import MeetingEngineCore
import SwiftUI

/// Settings → General → Experimental → Smart search: is its model there, and download it.
struct SmartSearchControls: View {
	@EnvironmentObject var settings: AppSettings
	@EnvironmentObject var smart: SmartSearchController
	@EnvironmentObject var store: MeetingStore
	@State private var state: OllamaState?
	@State private var pulling = false
	@State private var pullProgress = -1.0
	@State private var failure = ""

	var body: some View {
		Group {
			switch state {
			case nil:
				Text("Checking Ollama…").font(.caption).foregroundStyle(.secondary)
			case .notInstalled:
				HStack {
					stageNote("Needs Ollama, a free local model runner.")
					Spacer()
					Link("Get Ollama", destination: URL(string: "https://ollama.com/download")!)
					Button("Re-check", action: check)
				}
			case .installedNotRunning:
				HStack {
					stageNote("Ollama isn't running. Start it, then re-check.")
					Spacer()
					Button("Re-check", action: check)
				}
			case .running(let models) where models.contains(SmartSearch.model):
				Label(smart.progress.isEmpty ? "Ready" : smart.progress, systemImage: smart.progress.isEmpty ? "checkmark.circle.fill" : "hourglass")
					.font(.caption).foregroundStyle(smart.progress.isEmpty ? .green : .secondary)
			case .running where pulling:
				ProgressView(value: pullProgress >= 0 ? pullProgress : nil) { Text("Downloading the search model…").font(.caption) }
			case .running:
				HStack {
					stageNote("Its model isn't downloaded yet (\(SmartSearch.modelSize)).")
					Spacer()
					Button("Download", action: download)
				}
			}
			if !failure.isEmpty { stageNote(failure) }
		}
		.onAppear(perform: check)
	}

	private func check() {
		let url = settings.ollamaURL
		Task {
			state = await Task.detached { Ollama.status(url: url) }.value
			smart.update(enabled: settings.isEnabled(.smartSearch), url: url, meetings: store.meetings)
		}
	}

	private func download() {
		pulling = true; pullProgress = -1; failure = ""
		let url = settings.ollamaURL
		Task {
			do {
				try await Ollama.pull(model: SmartSearch.model, url: url) { fraction, _ in
					Task { @MainActor in pullProgress = fraction }
				}
			} catch { failure = "Download failed: \(error)" }
			pulling = false
			check()
		}
	}
}

import SwiftUI
import AppKit
import MeetingEngineCore

/// Settings → General → Troubleshooting: the opt-in diagnostic log.
struct DiagnosticsSection: View {
	@EnvironmentObject var settings: AppSettings

	var body: some View {
		Section("Troubleshooting") {
			Toggle("Write diagnostic log", isOn: $settings.diagnosticLog)
			Text("Off by default. Records what the app does with your audio devices and the processing steps, including meeting titles and errors - no audio, transcripts or note contents - so a problem can be diagnosed.")
				.font(.caption).foregroundStyle(.secondary)
				.fixedSize(horizontal: false, vertical: true)
			HStack {
				Button("Open log folder") {
					try? FileManager.default.createDirectory(at: DiagnosticLog.folder, withIntermediateDirectories: true)
					NSWorkspace.shared.open(DiagnosticLog.folder)
				}
				Button("Clear log") { DiagnosticLog.clear() }
			}
			.controlSize(.small)
		}
	}
}

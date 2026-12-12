import SwiftUI

/// Separate window for cutting the head and/or tail off a meeting's recording -
/// small talk before the meeting began, or a recording the user forgot to stop.
/// Listen with the player to find where the meeting really began and ended, place
/// the start and end points (markers, sliders or "Set to playhead"), then trim:
/// both tracks are shortened and the note is re-transcribed and re-summarized
/// from the shorter audio.
struct TrimAudioWindow: View {
	let meetingID: String
	@EnvironmentObject var settings: AppSettings
	@EnvironmentObject var store: MeetingStore
	@EnvironmentObject var controller: RecordingController
	@Environment(\.dismiss) private var dismiss
	// `dismiss` called from inside the confirmation dialog only closes the dialog,
	// so the confirm action closes the whole window via `dismissWindow` instead.
	// This is a value-based WindowGroup (`for: String.self`), so the dismiss must
	// carry the same value the window was opened with - `dismissWindow(id:)` alone
	// doesn't match it, which left the window open (with only Cancel live once
	// `trimAudio` flipped `controller.busy`).
	@Environment(\.dismissWindow) private var dismissWindow
	@StateObject private var player = MeetingAudioPlayer()
	@State private var startTime: Double = 0
	@State private var cutTime: Double = 0
	@State private var confirming = false
	@State private var waveform: [Float] = []

	private var meeting: Meeting? { store.meetings.first { $0.id == meetingID } }

	/// The meeting's playable tracks (same resolution as MeetingDetail: prefer the
	/// WAV, fall back to the compressed m4a).
	private var audioURLs: [URL] {
		guard let meeting, let dir = settings.meetingsDirURL else { return [] }
		let content = store.content(of: meeting)
		let base = RecordingController.frontmatterValue("audio", in: content) ?? "recordings/\(meeting.title)"
		return ["mic", "system"].compactMap { part -> URL? in
			for ext in ["wav", "m4a"] {
				let u = dir.appendingPathComponent("\(base).\(part).\(ext)")
				if FileManager.default.fileExists(atPath: u.path) { return u }
			}
			return nil
		}
	}

	private var removedAtEnd: Double { max(player.duration - cutTime, 0) }
	private var removedAtStart: Double { max(startTime, 0) }
	private var keptSeconds: Double { max(cutTime - startTime, 0) }
	/// Anything meaningful to cut (a little margin, so markers at the very edges
	/// don't offer a no-op trim).
	private var cutsSomething: Bool { removedAtStart > 0.5 || removedAtEnd > 0.5 }

	/// More than a second must remain, something must be cut, and nothing else
	/// may be running.
	private var canTrim: Bool {
		player.ready && keptSeconds > 1 && cutsSomething
			&& !controller.busy && !controller.isRecording
	}

	/// "removes the first 0:42 and the last 3:10" - whichever ends are cut.
	private var removalSummary: String {
		var parts: [String] = []
		if removedAtStart > 0.5 { parts.append("the first \(timeLabel(removedAtStart))") }
		if removedAtEnd > 0.5 { parts.append("the last \(timeLabel(removedAtEnd))") }
		return parts.joined(separator: " and ")
	}

	var body: some View {
		Group {
			if let meeting {
				trimContent(meeting)
			} else {
				ContentUnavailableView("Meeting not found", systemImage: "waveform",
					description: Text("This meeting is no longer in the list."))
					.frame(width: 460, height: 220)
			}
		}
		.onAppear {
			let urls = audioURLs
			Task {
				await player.load(urls: urls)
				cutTime = player.duration
				waveform = await TrimWaveform.levels(for: urls, buckets: 240)
			}
		}
		.onDisappear { player.teardown() }
	}

	private func trimContent(_ meeting: Meeting) -> some View {
		VStack(alignment: .leading, spacing: 14) {
			VStack(alignment: .leading, spacing: 4) {
				Text("Trim “\(meeting.title)”")
					.font(.title3.weight(.semibold))
					.lineLimit(1)
				Text("Cut off what came before the meeting really began and after it ended (e.g. you forgot to stop recording). Both tracks are shortened, then the note is re-transcribed and summarized.")
					.font(.callout).foregroundStyle(.secondary)
					.fixedSize(horizontal: false, vertical: true)
			}

			AudioPlayerView(player: player)
				.padding(.horizontal, -20) // undo the player's built-in inset to align with this window

			if !waveform.isEmpty {
				VStack(alignment: .leading, spacing: 4) {
					TrimWaveformView(levels: waveform, duration: player.duration, startTime: $startTime, cutTime: $cutTime,
						currentTime: player.currentTime, onSeek: { player.seek(to: $0) })
					Text("Loudness over time - dim bars are quiet, so the meeting likely ended where the sound dies down. The line follows playback; click to listen from a spot, then drag the green marker to where the meeting starts and the red one to where it ends.")
						.font(.caption).foregroundStyle(.secondary)
						.fixedSize(horizontal: false, vertical: true)
				}
			}

			VStack(alignment: .leading, spacing: 6) {
				HStack {
					Text("Start at \(timeLabel(startTime))")
						.font(.callout.weight(.medium).monospacedDigit())
					Spacer()
					Button("Set to playhead") { startTime = min(player.currentTime, max(cutTime - TrimWaveformView.minKeptSeconds, 0)) }
						.controlSize(.small)
						.disabled(!player.ready)
						.help("Start the kept part where playback currently is")
				}
				Slider(value: Binding(get: { startTime },
						set: { startTime = min($0, max(cutTime - TrimWaveformView.minKeptSeconds, 0)) }),
					in: 0...max(player.duration, 0.1))
					.tint(.green)
				HStack {
					Text("End at \(timeLabel(cutTime))")
						.font(.callout.weight(.medium).monospacedDigit())
					Spacer()
					Button("Set to playhead") { cutTime = max(player.currentTime, min(startTime + TrimWaveformView.minKeptSeconds, player.duration)) }
						.controlSize(.small)
						.disabled(!player.ready)
						.help("End the kept part where playback currently is")
				}
				Slider(value: Binding(get: { cutTime },
						set: { cutTime = max($0, min(startTime + TrimWaveformView.minKeptSeconds, player.duration)) }),
					in: 0...max(player.duration, 0.1))
					.tint(.red)
				Text(cutsSomething
					? "Keeps \(timeLabel(startTime))–\(timeLabel(cutTime)) (\(timeLabel(keptSeconds))) · removes \(removalSummary)"
					: "Move the green marker right or the red one left to choose what to remove.")
					.font(.caption).foregroundStyle(.secondary)
			}
			.disabled(!player.ready)

			HStack {
				if controller.busy {
					Text(controller.status).font(.caption).foregroundStyle(.secondary).lineLimit(1)
				}
				Spacer()
				Button("Cancel") { dismiss() }
				Button("Trim & Re-generate", role: .destructive) { confirming = true }
					.disabled(!canTrim)
			}
		}
		.padding(20)
		.frame(width: 540)
		.confirmationDialog("Keep only \(timeLabel(startTime))–\(timeLabel(cutTime)) of this recording?", isPresented: $confirming) {
			Button("Trim & Re-generate", role: .destructive) {
				player.teardown()
				dismissWindow(id: "audio-trim", value: meetingID)
				controller.trimAudio(meeting, startSeconds: startTime, endSeconds: cutTime)
			}
			Button("Cancel", role: .cancel) {}
		} message: {
			Text("This permanently removes \(removalSummary) of audio from both tracks and re-generates the note. This can't be undone."
				+ (removedAtStart > 0.5 ? " Transcript times will count from the new start; the times on your own notes stay as you wrote them." : ""))
		}
	}

	private func timeLabel(_ seconds: Double) -> String {
		let s = max(0, Int(seconds.rounded()))
		let h = s / 3600, m = (s % 3600) / 60, sec = s % 60
		return h > 0 ? String(format: "%d:%02d:%02d", h, m, sec) : String(format: "%d:%02d", m, sec)
	}
}
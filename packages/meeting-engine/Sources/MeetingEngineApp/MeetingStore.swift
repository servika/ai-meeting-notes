import Foundation

struct Meeting: Identifiable, Hashable {
	let id: String
	let url: URL
	let title: String
	let modified: Date
	/// The meeting's own date/time (from frontmatter), used for stable ordering.
	let date: Date
	let durationSeconds: Int
	/// The app version that generated this note (empty for pre-versioning notes).
	let appVersion: String
	/// Fixed remote-speaker count for diarization (`speakers:` frontmatter);
	/// 0 means Auto-estimate.
	let speakerCount: Int
	/// Lowercased text the search box looks in (see `MeetingSearch`).
	let searchHay: String
	/// Folder inside the meetings folder ("Clients/Acme"); "" at the top level.
	var folder = ""
	/// Participants (`people:` frontmatter).
	var people: [String] = []
}

/// Lists meeting notes (`*.md`) in the configured vault folder and its subfolders.
final class MeetingStore: ObservableObject {
	@Published var meetings: [Meeting] = []
	/// Folders to show, relative to the meetings folder (see `MeetingFolders`).
	@Published var folders: [String] = []
	/// The meetings folder itself: what audio paths in notes are relative to.
	private(set) var root: URL?

	/// Recording-timestamp format used in note frontmatter (`date:`).
	private static let dateFormatter: DateFormatter = {
		let f = DateFormatter()
		f.dateFormat = "yyyy-MM-dd HH-mm-ss"
		return f
	}()

	func reload(folder: URL?) {
		root = folder
		guard let folder = folder else { meetings = []; folders = []; return }
		let found = MeetingFolders.scan(folder)
		folders = found.folders
		meetings = found.notes
			.map { url, folder in
				let mod = (try? url.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate) ?? .distantPast
				let content = (try? String(contentsOf: url, encoding: .utf8)) ?? ""
				let dur = Int(RecordingController.frontmatterValue("duration", in: content) ?? "") ?? 0
				let ver = RecordingController.frontmatterValue("app_version", in: content) ?? ""
				let speakers = Int(RecordingController.frontmatterValue("speakers", in: content) ?? "") ?? 0
				let title = url.deletingPathExtension().lastPathComponent
				// Order by the meeting's own timestamp so re-transcribing (which
				// touches the file's mtime) never reorders the list.
				let dateStr = RecordingController.frontmatterValue("date", in: content) ?? ""
				let date = Self.dateFormatter.date(from: dateStr) ?? mod
				let people = RecordingController.people(in: content)
				let hay = MeetingSearch.text(title: title, folder: folder, people: people, content: content)
				return Meeting(id: url.path, url: url, title: title, modified: mod, date: date, durationSeconds: dur, appVersion: ver, speakerCount: speakers, searchHay: hay, folder: folder, people: people)
			}
			.sorted { $0.date > $1.date }
	}

	func content(of meeting: Meeting) -> String {
		(try? String(contentsOf: meeting.url, encoding: .utf8)) ?? ""
	}

	/// Replace the first top-level Markdown heading (`# …`) with `# title`, leaving
	/// the rest of the note untouched. Returns the input unchanged if there's no
	/// such heading (e.g. a note the user stripped it from).
	static func replacingFirstHeading(in content: String, with title: String) -> String {
		var lines = content.components(separatedBy: "\n")
		for i in lines.indices where lines[i].hasPrefix("# ") {
			lines[i] = "# \(title)"
			return lines.joined(separator: "\n")
		}
		return content
	}

	/// Write the user's own notes into a meeting's `## My notes` section, leaving
	/// the rest of the note (frontmatter, summary, transcript, audio) untouched.
	func savePersonalNotes(_ notes: String, for meeting: Meeting) {
		guard let content = try? String(contentsOf: meeting.url, encoding: .utf8) else { return }
		let updated = RecordingController.noteWithPersonalNotes(content, notes)
		guard updated != content else { return }
		try? updated.write(to: meeting.url, atomically: true, encoding: .utf8)
		reload(folder: root ?? meeting.url.deletingLastPathComponent())
	}

	/// Write the meeting's participants into its `people:` frontmatter, leaving
	/// the rest of the note untouched.
	func savePeople(_ people: [String], for meeting: Meeting) {
		guard let content = try? String(contentsOf: meeting.url, encoding: .utf8) else { return }
		let updated = RecordingController.noteWithPeople(content, people)
		guard updated != content else { return }
		try? updated.write(to: meeting.url, atomically: true, encoding: .utf8)
		reload(folder: root ?? meeting.url.deletingLastPathComponent())
	}

	/// Rename a meeting note's file. Audio stays linked via the note's frontmatter.
	/// Returns the renamed Meeting (for reselection), or nil on no-op/failure.
	@discardableResult
	func rename(_ meeting: Meeting, to newName: String) -> Meeting? {
		let safe = newName
			.replacingOccurrences(of: "/", with: "-")
			.replacingOccurrences(of: ":", with: "-")
			.trimmingCharacters(in: .whitespacesAndNewlines)
		guard !safe.isEmpty, safe != meeting.title else { return nil }
		let dir = meeting.url.deletingLastPathComponent()
		let newURL = dir.appendingPathComponent(safe + ".md")
		guard !FileManager.default.fileExists(atPath: newURL.path) else { return nil }
		do { try FileManager.default.moveItem(at: meeting.url, to: newURL) } catch { return nil }
		// Keep the note's `# H1` heading in step with the filename. Without this the
		// body keeps the old title (e.g. "Meeting <stamp>"), which then leaks back
		// into a re-generated note's title and makes duplicates hard to tell apart.
		if let content = try? String(contentsOf: newURL, encoding: .utf8) {
			let updated = Self.replacingFirstHeading(in: content, with: safe)
			if updated != content { try? updated.write(to: newURL, atomically: true, encoding: .utf8) }
		}
		reload(folder: root ?? dir)
		return meetings.first { $0.url.path == newURL.path }
	}

	/// Delete a meeting: the note and its linked audio tracks. Audio is kept if
	/// another note still references the same recording (guards against wiping
	/// shared audio, e.g. from an older duplicate note).
	func delete(_ meeting: Meeting) {
		let dir = root ?? meeting.url.deletingLastPathComponent()
		let content = (try? String(contentsOf: meeting.url, encoding: .utf8)) ?? ""
		let audioBase = RecordingController.frontmatterValue("audio", in: content) ?? "recordings/\(meeting.title)"
		try? FileManager.default.removeItem(at: meeting.url)
		if RecordingController.existingNoteURL(audioBase: audioBase, in: dir) == nil {
			for ext in ["system.wav", "mic.wav", "system.m4a", "mic.m4a"] {
				try? FileManager.default.removeItem(at: dir.appendingPathComponent(audioBase + "." + ext))
			}
		}
		reload(folder: dir)
	}
}
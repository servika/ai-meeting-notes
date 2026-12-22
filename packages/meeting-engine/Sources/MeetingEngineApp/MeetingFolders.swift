import Foundation

/// Meetings grouped by topic: real folders inside the meetings folder, so Obsidian
/// and Finder show the same structure. Only notes move - audio stays in
/// `recordings/`, which notes refer to by file name and relative to the root.
///
/// Folders are identified by their path relative to the root ("Clients/Acme");
/// "" is the root itself.
enum MeetingFolders {
	static let recordings = "recordings"

	struct Contents {
		var notes: [(url: URL, folder: String)] = []
		var folders: [String] = []
	}

	/// Every meeting note under `root`, and the folders worth showing. The meetings
	/// folder can be a whole vault, so below the top level only notes marked
	/// `type: meeting` count, and only folders that hold meetings or nothing at all
	/// (just created) are listed.
	static func scan(_ root: URL) -> Contents {
		var out = Contents()
		_ = walk(root, "", &out)
		out.folders.sort { $0.localizedStandardCompare($1) == .orderedAscending }
		return out
	}

	private static func walk(_ dir: URL, _ folder: String, _ out: inout Contents) -> (meetings: Bool, empty: Bool) {
		let fm = FileManager.default
		var meetings = false, empty = true
		for name in ((try? fm.contentsOfDirectory(atPath: dir.path)) ?? []).sorted() where !name.hasPrefix(".") {
			let url = dir.appendingPathComponent(name)
			let kind = try? url.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey])
			if kind?.isDirectory == true, kind?.isSymbolicLink != true {
				if folder.isEmpty, name.lowercased() == recordings { continue }
				let path = folder.isEmpty ? name : folder + "/" + name
				let inside = walk(url, path, &out)
				if inside.meetings || inside.empty { out.folders.append(path) }
				meetings = meetings || inside.meetings
				empty = empty && inside.empty
			} else {
				empty = false
				guard url.pathExtension.lowercased() == "md", folder.isEmpty || isMeeting(url) else { continue }
				out.notes.append((url, folder))
				meetings = true
			}
		}
		return (meetings, empty)
	}

	/// Reads just the start of the file: a vault can hold thousands of other notes.
	static func isMeeting(_ url: URL) -> Bool {
		guard let file = try? FileHandle(forReadingFrom: url) else { return false }
		defer { try? file.close() }
		let head = String(decoding: (try? file.read(upToCount: 2048)) ?? Data(), as: UTF8.self)
		return RecordingController.frontmatterValue("type", in: head) == "meeting"
	}

	/// A usable folder name, or nil: characters no file system (or Obsidian) takes are
	/// replaced, as in note titles.
	static func validName(_ raw: String, in parent: String) -> String? {
		var name = raw
		for c in ["/", "\\", ":", "*", "?", "\"", "<", ">", "|"] { name = name.replacingOccurrences(of: c, with: "-") }
		name = name.trimmingCharacters(in: .whitespacesAndNewlines)
		while name.hasSuffix(".") || name.hasPrefix(".") { name = name.trimmingCharacters(in: CharacterSet(charactersIn: ". ")) }
		if name.isEmpty || (parent.isEmpty && name.lowercased() == recordings) { return nil }
		return name
	}

	static func parent(of folder: String) -> String { (folder as NSString).deletingLastPathComponent }
	static func name(of folder: String) -> String { (folder as NSString).lastPathComponent }
}

/// One level of the folder tree.
struct FolderNode: Identifiable {
	let path: String
	var folders: [FolderNode] = []
	var meetings: [Meeting] = []

	var id: String { path }
	var name: String { MeetingFolders.name(of: path) }
	/// Meetings here and in every folder below.
	var count: Int { folders.reduce(meetings.count) { $0 + $1.count } }

	/// `meetings` keep the order they come in.
	static func tree(folders: [String], meetings: [Meeting]) -> FolderNode {
		var all = Set<String>()
		for var f in folders + meetings.map(\.folder) {
			while !f.isEmpty, all.insert(f).inserted { f = MeetingFolders.parent(of: f) }
		}
		let children = Dictionary(grouping: all, by: MeetingFolders.parent(of:))
		let byFolder = Dictionary(grouping: meetings, by: \.folder)
		func node(_ path: String) -> FolderNode {
			FolderNode(path: path,
				folders: (children[path] ?? [])
					.sorted { $0.localizedStandardCompare($1) == .orderedAscending }.map(node),
				meetings: byFolder[path] ?? [])
		}
		return node("")
	}
}

extension MeetingStore {
	private func url(ofFolder folder: String) -> URL? {
		folder.isEmpty ? root : root?.appendingPathComponent(folder, isDirectory: true)
	}

	/// Create a folder. Returns its path, or nil when the name is unusable or taken.
	@discardableResult
	func createFolder(_ name: String, in parent: String = "") -> String? {
		guard let name = MeetingFolders.validName(name, in: parent), let dir = url(ofFolder: parent) else { return nil }
		let new = dir.appendingPathComponent(name, isDirectory: true)
		guard !FileManager.default.fileExists(atPath: new.path),
			(try? FileManager.default.createDirectory(at: new, withIntermediateDirectories: true)) != nil else { return nil }
		reload(folder: root)
		return parent.isEmpty ? name : parent + "/" + name
	}

	/// Rename a folder in place. Returns its new path, or nil when that's not possible.
	@discardableResult
	func renameFolder(_ folder: String, to name: String) -> String? {
		let parent = MeetingFolders.parent(of: folder)
		guard !folder.isEmpty, let name = MeetingFolders.validName(name, in: parent),
			name != MeetingFolders.name(of: folder),
			let from = url(ofFolder: folder), let dir = url(ofFolder: parent) else { return nil }
		let to = dir.appendingPathComponent(name, isDirectory: true)
		// "acme" -> "Acme" is the same folder on a case-insensitive disk, not a clash.
		let sameFolder = name.lowercased() == MeetingFolders.name(of: folder).lowercased()
		guard sameFolder || !FileManager.default.fileExists(atPath: to.path),
			(try? FileManager.default.moveItem(at: from, to: to)) != nil else { return nil }
		reload(folder: root)
		return parent.isEmpty ? name : parent + "/" + name
	}

	/// Delete a folder nothing is in. Never deletes notes.
	@discardableResult
	func deleteEmptyFolder(_ folder: String) -> Bool {
		guard !folder.isEmpty, let dir = url(ofFolder: folder), Self.isEmpty(dir),
			(try? FileManager.default.removeItem(at: dir)) != nil else { return false }
		reload(folder: root)
		return true
	}

	/// No files at any depth, other than what Finder leaves behind.
	private static func isEmpty(_ dir: URL) -> Bool {
		guard let all = FileManager.default.enumerator(at: dir, includingPropertiesForKeys: [.isDirectoryKey]) else { return false }
		for case let url as URL in all where url.lastPathComponent != ".DS_Store" {
			if (try? url.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) != true { return false }
		}
		return true
	}

	/// Move a meeting's note into `folder`. If the name is taken there, the note becomes
	/// "name (2)". Returns the moved meeting, or nil when nothing moved.
	@discardableResult
	func move(_ meeting: Meeting, to folder: String) -> Meeting? {
		guard folder != meeting.folder, let dir = url(ofFolder: folder) else { return nil }
		// Any other note would drop out of the list down there.
		guard folder.isEmpty || MeetingFolders.isMeeting(meeting.url) else { return nil }
		let fm = FileManager.default
		let title = RecordingController.uniqueName(meeting.title) {
			fm.fileExists(atPath: dir.appendingPathComponent("\($0).md").path)
		}
		let to = dir.appendingPathComponent("\(title).md")
		guard (try? fm.moveItem(at: meeting.url, to: to)) != nil else { return nil }
		if title != meeting.title, let content = try? String(contentsOf: to, encoding: .utf8) {
			try? Self.replacingFirstHeading(in: content, with: title).write(to: to, atomically: true, encoding: .utf8)
		}
		reload(folder: root)
		return meetings.first { $0.url.path == to.path }
	}
}

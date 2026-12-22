// Grouping meetings into folders: what is listed, and that moving notes around never
// loses a note or its audio.

import XCTest
@testable import MeetingEngineApp

final class MeetingFoldersTests: XCTestCase {
	private var dir: URL!
	private let store = MeetingStore()

	override func setUpWithError() throws {
		dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("folders-tests-\(UUID().uuidString)")
		try FileManager.default.createDirectory(at: dir.appendingPathComponent("recordings"), withIntermediateDirectories: true)
	}

	override func tearDownWithError() throws { try? FileManager.default.removeItem(at: dir) }

	private func write(_ path: String, _ content: String? = nil) {
		let url = dir.appendingPathComponent(path)
		try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
		let title = url.deletingPathExtension().lastPathComponent
		let note = content ?? RecordingController.buildNote(title: title, date: "2026-06-24 10-00-00",
			audioBase: "recordings/\(title)", durationSeconds: 60, speakerCount: 0, summary: "", transcript: "hi")
		try? note.write(to: url, atomically: true, encoding: .utf8)
	}

	private func exists(_ path: String) -> Bool { FileManager.default.fileExists(atPath: dir.appendingPathComponent(path).path) }
	private func meeting(_ title: String) -> Meeting { store.meetings.first { $0.title == title }! }

	func testListsMeetingsInFoldersButNotOtherNotes() {
		write("Top.md"); write("Clients/Acme/Call.md")
		write("Diary/Monday.md", "# just a note"); write("recordings/stray.md"); write(".trash/Old.md")
		store.reload(folder: dir)
		XCTAssertEqual(Set(store.meetings.map { $0.folder + "|" + $0.title }), ["|Top", "Clients/Acme|Call"])
		XCTAssertEqual(store.folders, ["Clients", "Clients/Acme"])
	}

	func testMovingKeepsAudioDeletableAndFindable() {
		write("Call.md"); write("recordings/Call.system.wav", "x")
		store.reload(folder: dir)
		XCTAssertEqual(store.createFolder("Acme"), "Acme")
		XCTAssertEqual(store.folders, ["Acme"], "an empty folder is shown")

		let moved = store.move(meeting("Call"), to: "Acme")
		XCTAssertEqual(moved?.folder, "Acme")
		XCTAssertFalse(exists("Call.md"))
		XCTAssertTrue(exists("recordings/Call.system.wav"))
		XCTAssertEqual(RecordingController.existingNoteURL(audioBase: "recordings/Call", in: dir)?.path, moved?.url.path)

		store.savePersonalNotes("mine", for: moved!)
		let renamed = store.rename(moved!, to: "Kickoff")
		XCTAssertEqual(renamed?.folder, "Acme")
		XCTAssertEqual(store.root, dir)

		store.delete(renamed!)
		XCTAssertFalse(exists("recordings/Call.system.wav"))
	}

	func testMovingNeverOverwritesANoteWithTheSameName() {
		write("Sync.md"); write("Acme/Sync.md")
		store.reload(folder: dir)
		let moved = store.move(store.meetings.first { $0.folder.isEmpty }!, to: "Acme")
		XCTAssertEqual(moved?.title, "Sync (2)")
		XCTAssertTrue(store.content(of: moved!).contains("# Sync (2)"))
		XCTAssertEqual(store.meetings.count, 2)
	}

	func testANoteThatWouldVanishFromTheListStaysPut() {
		write("Ideas.md", "# not a meeting"); write("Acme/Call.md")
		store.reload(folder: dir)
		XCTAssertNil(store.move(meeting("Ideas"), to: "Acme"))
		XCTAssertTrue(exists("Ideas.md"))
	}

	func testRenamingAndDeletingFolders() {
		write("Acme/Call.md"); write("Other/Call.md")
		store.reload(folder: dir)
		XCTAssertNil(store.renameFolder("Acme", to: "Other"))
		XCTAssertEqual(store.renameFolder("Acme", to: "acme"), "acme")
		XCTAssertEqual(store.renameFolder("acme", to: "Acme: 2026"), "Acme- 2026")
		XCTAssertFalse(store.deleteEmptyFolder("Acme- 2026"))
		XCTAssertTrue(exists("Acme- 2026/Call.md"))
		store.move(store.meetings.first { $0.folder.hasPrefix("Acme") }!, to: "")
		XCTAssertTrue(store.deleteEmptyFolder("Acme- 2026"))
		XCTAssertFalse(exists("Acme- 2026"))
	}

	func testRejectsUnusableNames() {
		store.reload(folder: dir)
		for bad in ["", "  ", "..", "Recordings"] { XCTAssertNil(store.createFolder(bad), bad) }
		XCTAssertNotNil(store.createFolder("Team"))
		XCTAssertNil(store.createFolder("Team"))
		XCTAssertEqual(store.createFolder("../x", in: "Team"), "Team/-x")
	}

	func testTree() {
		write("Top.md"); write("Clients/Acme/Call.md"); write("Clients/Intro.md")
		store.reload(folder: dir)
		let tree = FolderNode.tree(folders: store.folders + ["Empty"], meetings: store.meetings)
		XCTAssertEqual(tree.count, 3)
		XCTAssertEqual(tree.folders.map(\.name), ["Clients", "Empty"])
		XCTAssertEqual(tree.folders[0].count, 2)
		XCTAssertEqual(tree.folders[0].folders.map(\.path), ["Clients/Acme"])
		XCTAssertEqual(tree.meetings.map(\.title), ["Top"])
	}
}

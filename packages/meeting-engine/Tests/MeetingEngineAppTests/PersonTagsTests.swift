// Participants as `person/…` tags, and finding meetings by them. The Windows app
// (PersonTagsTests.cs) pins the same strings, so the two stay byte-compatible.

import XCTest
@testable import MeetingEngineApp

final class PersonTagsTests: XCTestCase {
	typealias C = RecordingController

	func testNamesBecomeTags() {
		XCTAssertEqual(C.personTags(["Alice", "Bob Smith", "Smith, J.", "O'Neil", "Сергій", "Марʼяна К.", "a/b", "42", "x_y", "alice", "🙂", "-"]),
			["person/Alice", "person/Bob-Smith", "person/Smith-J", "person/O-Neil", "person/Сергій", "person/Марʼяна-К",
			 "person/a-b", "person/42", "person/x_y"])
		// The same name typed on another system (й as и + breve) is the same tag.
		XCTAssertEqual(C.personTags(["Сергі\u{0438}\u{0306}"]), C.personTags(["Сергі\u{0439}"]))
	}

	func testNewNoteHasPersonTags() {
		func note(_ people: [String], _ tags: [String] = []) -> String {
			C.buildNote(title: "T", date: "d", audioBase: "a", durationSeconds: 0, people: people, tags: tags, summary: "", transcript: "")
		}
		XCTAssertTrue(note(["Bob Smith"]).hasPrefix("---\ntype: meeting\ntags: [meeting, person/Bob-Smith]\ndate: d\n"))
		XCTAssertTrue(note([]).contains("\ntags: [meeting]\n"))
		XCTAssertTrue(note(["Al"], ["budget", "#x"]).contains("\ntags: [meeting, budget, \"#x\", person/Al]\n"))
		XCTAssertEqual(C.ownTags(in: note(["Al"], ["budget", "#x"])), ["budget", "#x"])
	}

	func testTagsFollowPeopleAndKeepTheRest() {
		let start = "---\ntype: meeting\ntags: [meeting, budget, person/Zoe]\n---\nx person/Al"
		let al = C.noteWithPeople(start, ["Al"])
		XCTAssertEqual(al, "---\ntype: meeting\ntags: [meeting, budget, person/Zoe, person/Al]\npeople:\n  - Al\n---\nx person/Al")
		XCTAssertEqual(C.noteWithPeople(al, ["Al"]), al)
		XCTAssertTrue(C.noteWithPeople(al, ["Bo"]).contains("tags: [meeting, budget, person/Zoe, person/Bo]\n"))
		XCTAssertEqual(C.noteWithPeople(al, []), start)
	}

	func testOldNoteGetsTagsWhenSavedAgain() {
		let old = "---\ntags: [meeting]\npeople:\n  - Al\n---\n"
		XCTAssertEqual(C.noteWithPeople(old, ["Al"]), "---\ntags: [meeting, person/Al]\npeople:\n  - Al\n---\n")
	}

	func testOtherTagStyles() {
		// The block list Obsidian writes, with Windows line ends.
		XCTAssertEqual(C.noteWithPersonTags("---\r\ntags:\r\n  - meeting\r\n  - person/Al\r\ndate: d\r\n---\r\n", from: ["Al"], to: ["Bo"]),
			"---\r\ntags:\r\n  - meeting\r\n  - person/Bo\r\ndate: d\r\n---\r\n")
		XCTAssertEqual(C.people(in: C.noteWithPeople("---\r\ntags: [meeting]\r\n---\r\n", ["Al"])), ["Al"])
		XCTAssertEqual(C.noteWithPersonTags("---\ntags: meeting\n---\n", from: [], to: ["Bo"]), "---\ntags: [meeting, person/Bo]\n---\n")
		XCTAssertEqual(C.noteWithPersonTags("---\ntags:\ndate: d\n---\n", from: [], to: ["Bo"]), "---\ntags: [person/Bo]\ndate: d\n---\n")
		XCTAssertEqual(C.noteWithPersonTags("---\ntype: meeting\ndate: d\n---\n", from: [], to: ["Bo"]),
			"---\ntype: meeting\ntags: [person/Bo]\ndate: d\n---\n")
		for odd in ["---\ntags: [meeting,\n  a]\n---\n", "---\ntags: [meeting] # mine\n---\n", "---\ntags: meeting, a\n---\n", "no frontmatter"] {
			XCTAssertEqual(C.noteWithPersonTags(odd, from: [], to: ["Bo"]), odd)
		}
	}

	func testFindingMeetingsByPerson() throws {
		let dir = FileManager.default.temporaryDirectory.appendingPathComponent("mn-tags-\(UUID().uuidString)")
		try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
		defer { try? FileManager.default.removeItem(at: dir) }
		for (title, day, people) in [("A", "01", "[alice, Bob]"), ("B", "02", "[Alice]"), ("C", "03", "[]")] {
			try "---\ntype: meeting\ndate: 2026-12-\(day) 10-00-00\npeople: \(people)\n---\n"
				.write(to: dir.appendingPathComponent(title + ".md"), atomically: true, encoding: .utf8)
		}
		let store = MeetingStore()
		store.reload(folder: dir)
		XCTAssertEqual(MeetingPeople.all(in: store.meetings), [.init(name: "Alice", count: 2), .init(name: "Bob", count: 1)])
		XCTAssertEqual(store.meetings.filter { MeetingPeople.took("ALICE", partIn: $0) }.map(\.title), ["B", "A"])
	}
}

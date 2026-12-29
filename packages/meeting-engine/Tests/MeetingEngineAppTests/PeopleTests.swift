// Participants live in the note's `people:` frontmatter. The Windows app
// (PeopleTests.cs) pins the same strings, so the two stay byte-compatible.

import XCTest
@testable import MeetingEngineApp
import MeetingEngineCore

final class PeopleTests: XCTestCase {

	private func note(people: [String]) -> String {
		RecordingController.buildNote(title: "T", date: "2026-06-24 09-30-00", audioBase: "recordings/T",
			durationSeconds: 60, speakerCount: 3, people: people, summary: "## Summary\n\nS",
			transcript: "[0:00] **You:** hi", model: "large-v3")
	}

	func testPeopleAreABlockListAfterSpeakersBeforeModel() {
		XCTAssertTrue(note(people: ["Alice", "Bob Smith"]).contains(
			"speakers: 3\npeople:\n  - Alice\n  - Bob Smith\nmodel: large-v3\n"))
		XCTAssertFalse(note(people: []).contains("people:"))
	}

	func testSpecialNamesAreQuotedAndRoundTrip() {
		let names = ["Smith, J.", "O'Neil", "Dr: Who", "#1 fan", "-dash", "yes", "42", "Сергій", "a \"b\""]
		let n = note(people: names)
		XCTAssertTrue(n.contains("  - \"Smith, J.\"\n"))
		XCTAssertTrue(n.contains("  - Сергій\n"))
		XCTAssertEqual(RecordingController.people(in: n), names)
	}

	func testReadsInlineListsAndScalars() {
		XCTAssertEqual(RecordingController.people(in: "---\npeople: [Alice, \"B, C\", 'D''s']\n---\n"), ["Alice", "B, C", "D's"])
		XCTAssertEqual(RecordingController.people(in: "---\npeople: Alice\n---\n"), ["Alice"])
		XCTAssertEqual(RecordingController.people(in: "---\r\npeople:\r\n  - A\r\n---\r\n"), ["A"])
		XCTAssertEqual(RecordingController.people(in: "# no frontmatter\npeople: x"), [])
	}

	func testNoteWithPeopleAddsReplacesRemovesInPlace() {
		let plain = note(people: [])
		let added = RecordingController.noteWithPeople(plain, ["Alice"])
		XCTAssertEqual(added, note(people: ["Alice"]))
		// An inline list written by hand in Obsidian is replaced where it is.
		let inline = plain.replacingOccurrences(of: "type: meeting\n", with: "type: meeting\npeople: [X]\n")
		XCTAssertTrue(RecordingController.noteWithPeople(inline, ["Y"]).contains("type: meeting\npeople:\n  - Y\ntags:"))
		XCTAssertEqual(RecordingController.noteWithPeople(added, []), plain)
		XCTAssertEqual(RecordingController.noteWithPeople(plain, []), plain)
	}

	func testParseInputTrimsAndDeduplicates() {
		XCTAssertEqual(RecordingController.parsePeopleInput(" Alice, bob ;\nALICE,, Bob "), ["Alice", "bob"])
	}

	// Same cases as Windows (PeopleTests.cs).
	func testPickingANameAddsCompletesOrRemovesIt() {
		for (typed, expected) in [("", "Alice"), ("Bob", "Bob, Alice"), ("Carol, ali", "Carol, Alice"),
			("Al", "Al, Alice"), ("alice, Bob", "Bob")] {
			XCTAssertEqual(MeetingPeople.toggled("Alice", in: typed, choices: ["Al", "Alice", "Bob"]), expected, typed)
		}
	}

	func testWhisperHintAddsNames() {
		XCTAssertEqual(RecordingController.whisperHint(vocabulary: "Kubernetes, OKR", people: ["Alice", "Bob"]),
			"Kubernetes, OKR. Alice, Bob")
		XCTAssertEqual(RecordingController.whisperHint(vocabulary: "", people: ["Alice"]), "Alice")
		XCTAssertEqual(RecordingController.whisperHint(vocabulary: "Jira", people: []), "Jira")
	}
}

// The search box. The Windows app (MeetingSearchTests.cs) checks the same cases.

import XCTest
@testable import MeetingEngineApp

final class MeetingSearchTests: XCTestCase {
	private func meeting(_ title: String, _ people: [String], folder: String = "", body: String = "", tags: String = "meeting") -> Meeting {
		let content = "---\ntype: meeting\ntags: [\(tags)]\nmodel: large\n---\n\n# \(title)\n\(body)"
		return Meeting(id: title, url: URL(fileURLWithPath: "/" + title), title: title, modified: .distantPast, date: .distantPast,
			durationSeconds: 0, appVersion: "", speakerCount: 0,
			searchHay: MeetingSearch.text(title: title, folder: folder, people: people, content: content), folder: folder, people: people)
	}

	private lazy var all = [
		meeting("Budget", ["Alice", "Bob Smith"], folder: "Clients/Acme", body: "We approved the plan."),
		meeting("Hiring", ["alice", "Сергій"], body: "Bob was mentioned."),
		meeting("Retro", [], body: "Nothing else.", tags: "meeting, urgent"),
	]

	private func find(_ q: String) -> [String] { all.filter { MeetingSearch.matches(q, $0) }.map(\.title) }

	func testEveryWordMustBeFoundAnywhere() {
		XCTAssertEqual(find("  "), ["Budget", "Hiring", "Retro"])
		XCTAssertEqual(find("PLAN budget"), ["Budget"])
		XCTAssertEqual(find("plan hiring"), [])
		XCTAssertEqual(find("acme"), ["Budget"])
		XCTAssertEqual(find("urgent"), ["Retro"])
		XCTAssertEqual(find("сергі\u{0438}\u{0306}"), ["Hiring"])
	}

	func testPropertiesAreNotSearched() {
		XCTAssertEqual(find("meeting"), [])
		XCTAssertEqual(find("large"), [])
	}

	func testAtLooksAtParticipantsOnly() {
		XCTAssertEqual(find("bob"), ["Budget", "Hiring"])
		XCTAssertEqual(find("@bob"), ["Budget"])
		XCTAssertEqual(find("@smi @ali"), ["Budget"])
		XCTAssertEqual(find("@ob"), [])
		XCTAssertEqual(find("@ali mentioned"), ["Hiring"])
		XCTAssertEqual(find("@").count, 3)
	}

	func testSuggestsParticipants() {
		func names(_ q: String) -> [String] { MeetingSearch.suggestions(q, in: all).map { "\($0.name) \($0.count)" } }
		XCTAssertEqual(names("ali"), ["Alice 2"])
		XCTAssertEqual(names("bob sm"), ["Bob Smith 1"])
		XCTAssertEqual(names("@СЕР"), ["Сергій 1"])
		XCTAssertEqual(names("@").count, 3)
		XCTAssertEqual(names(""), [])
		XCTAssertEqual(names("budget ali"), [])
	}
}

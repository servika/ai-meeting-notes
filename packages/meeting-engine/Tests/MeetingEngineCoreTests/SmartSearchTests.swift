// Search by meaning. The Windows app (SmartSearchTests.cs) checks the same cases.

import XCTest
@testable import MeetingEngineCore

final class SmartSearchTests: XCTestCase {
	/// A stand-in model that knows two subjects, and counts what it was asked to read.
	private actor FakeModel {
		var read = 0
		func embed(_ inputs: [String]) -> [[Float]] {
			read += inputs.count
			return inputs.map { text in
				var v = [Float](repeating: 0, count: SmartSearch.dimensions)
				let t = text.lowercased()
				if t.contains("budget") || t.contains("spend") { v[0] = 1 } else if t.contains("hiring") || t.contains("candidate") { v[1] = 1 } else { v[2] = 1 }
				return v
			}
		}
	}

	private var dir: URL!
	override func setUpWithError() throws {
		dir = FileManager.default.temporaryDirectory.appendingPathComponent("mn-smart-\(UUID().uuidString)")
		try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
	}
	override func tearDown() { try? FileManager.default.removeItem(at: dir) }

	private func note(_ title: String, _ text: String, _ time: Double = 1) throws -> SmartSearchIndex.Note {
		let url = dir.appendingPathComponent(title + ".md")
		try "---\ntype: meeting\n---\n\n# \(title)\n\n## Summary\n\(text)\n".write(to: url, atomically: true, encoding: .utf8)
		return .init(id: url.path, title: title, modified: Date(timeIntervalSince1970: time))
	}

	func testPassages() {
		let content = "---\ntype: meeting\n---\n\n# T\n\n## Summary\nShort **text**.\n\n## Transcript\n\n[0:05] **You:** Hi there\n[1:02:03] **Them:** Hello\n_(no speech detected)_\n---\n\n## Audio\n\n![[a.wav]]\n"
		XCTAssertEqual(SmartSearch.passages(content), ["Short text.", "You: Hi there\nThem: Hello\n---"])
		XCTAssertEqual(SmartSearch.passages("aaa bbb ccc", size: 8), ["aaa bbb", "ccc"])
		XCTAssertEqual(SmartSearch.passages("aaaaaaaaaa", size: 4), ["aaaa", "aaaa", "aa"])
		XCTAssertEqual(SmartSearch.passages("aaaa\nbbbb\ncccc", size: 8), ["aaaa\nbbbb", "cccc"])
		XCTAssertEqual(SmartSearch.passages(""), [])
	}

	func testWhichQueriesAreUseful() {
		XCTAssertTrue(SmartSearch.isUseful("budget"))
		for q in ["", " ab ", "@bob", "@bob budget"] { XCTAssertFalse(SmartSearch.isUseful(q), q) }
	}

	func testFindsByMeaningAndReadsEachNoteOnce() async throws {
		let model = FakeModel()
		let store = dir.appendingPathComponent("index")
		var notes = [try note("Money", "We spend less."), try note("People", "A good candidate."), try note("Lunch", "Pizza.")]
		let index = SmartSearchIndex(dir: store)
		try await index.update(notes, embed: { i, _ in await model.embed(i) })
		let hits = try await index.search("budget cuts", embed: { i, _ in await model.embed(i) })
		XCTAssertEqual(hits, [.init(id: notes[0].id, passage: "We spend less.", score: 1)])
		var read = await model.read
		XCTAssertEqual(read, 4)

		// Another launch: nothing is read again, except the note that changed.
		notes[2] = try note("Lunch", "Hiring a cook.", 2)
		let later = SmartSearchIndex(dir: store)
		try await later.update(notes, embed: { i, _ in await model.embed(i) })
		read = await model.read
		XCTAssertEqual(read, 5)
		XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: store.path).count, 3)
		let people = try await later.search("candidate", embed: { i, _ in await model.embed(i) })
		XCTAssertEqual(Set(people.map(\.id)), [notes[1].id, notes[2].id])

		// A deleted note is no longer found.
		try await later.update([notes[1]], embed: { i, _ in await model.embed(i) })
		let money = try await later.search("budget", embed: { i, _ in await model.embed(i) })
		XCTAssertEqual(money, [])
	}

	func testFailureIsReportedAndRetried() async throws {
		let model = FakeModel()
		let notes = [try note("Money", "We spend less.")]
		let index = SmartSearchIndex(dir: dir.appendingPathComponent("index"))
		do {
			try await index.update(notes, embed: { _, _ in throw SummaryError("Ollama isn't running") })
			XCTFail("should have failed")
		} catch { XCTAssertEqual("\(error)", "Ollama isn't running") }
		try await index.update(notes, embed: { i, _ in await model.embed(i) })
		let hits = try await index.search("budget", embed: { i, _ in await model.embed(i) })
		XCTAssertEqual(hits.count, 1)
	}

	func testNothingListensThere() async {
		do {
			_ = try await SmartSearch.embed(["x"], url: "http://127.0.0.1:9", keepAlive: "1m")
			XCTFail("should have failed")
		} catch { XCTAssertEqual("\(error)", "Ollama isn't running") }
	}
}

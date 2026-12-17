// Importing an existing audio file: it becomes an ordinary meeting in the vault
// (copied, converted, transcribed as one "Speaker" track) and the original file
// is left alone. Same substitutes as MeetingFlowTests: whisper CLI + summary engine.

import XCTest
@testable import MeetingEngineApp
@testable import MeetingEngineCore

final class ImportFlowTests: XCTestCase {

	private var vault: URL!
	private var meetings: URL!
	private var outside: URL!
	private var settings: AppSettings!
	private var store: MeetingStore!
	private var controller: RecordingController!
	private var server: StubSummaryServer?
	private let date = DateComponents(calendar: .current, year: 2025, month: 3, day: 4, hour: 9, minute: 15).date!

	override func setUpWithError() throws {
		vault = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("import-flow-\(UUID().uuidString)")
		meetings = vault.appendingPathComponent("Meetings")
		outside = vault.appendingPathComponent("Downloads")
		try FileManager.default.createDirectory(at: meetings, withIntermediateDirectories: true)
		try FileManager.default.createDirectory(at: outside, withIntermediateDirectories: true)

		clearSettingsDefaults()
		settings = AppSettings()
		settings.vaultPath = vault.path
		settings.meetingsFolder = "Meetings"
		settings.language = "en"
		settings.transcribeMeetings = true
		settings.summarizeMeetings = true
		settings.summaryEngine = "ollama"
		settings.ollamaModel = "stub-model"
		settings.audioRetention = "original"
		let model = vault.appendingPathComponent("ggml-stub.bin")
		FileManager.default.createFile(atPath: model.path, contents: Data("stub".utf8))
		settings.whisperModelPath = model.path

		store = MeetingStore()
		controller = RecordingController(settings: settings, store: store)
		setenv("MEETING_ENGINE_WHISPER_BIN", try StubWhisper.emitting(in: vault,
			system: [(0, 2, "Everyone is on this one track.")], mic: []), 1)
		server = try StubSummaryServer.returning("## Short summary\nImported fine.", in: vault)
		settings.ollamaURL = server!.url
	}

	override func tearDownWithError() throws {
		server?.stop()
		unsetenv("MEETING_ENGINE_WHISPER_BIN")
		clearSettingsDefaults()
		try? FileManager.default.removeItem(at: vault)
	}

	private func runToCompletion(timeout: TimeInterval = 60, _ start: () -> Void) {
		start()
		let done = expectation(description: "controller finished")
		let timer = Timer.scheduledTimer(withTimeInterval: 0.05, repeats: true) { [weak self] t in
			guard let self, !self.controller.busy else { return }
			t.invalidate()
			done.fulfill()
		}
		RunLoop.main.add(timer, forMode: .common)
		wait(for: [done], timeout: timeout)
	}

	private func sourceFile(_ name: String, format: [String] = []) throws -> URL {
		let wav = outside.appendingPathComponent("src-\(UUID().uuidString).wav")
		try TestAudio.writeWAV(at: wav.path, seconds: 2)
		guard !format.isEmpty else {
			let dst = outside.appendingPathComponent(name)
			try FileManager.default.moveItem(at: wav, to: dst)
			return dst
		}
		let dst = outside.appendingPathComponent(name)
		let p = Process()
		p.executableURL = URL(fileURLWithPath: "/usr/bin/afconvert")
		p.arguments = format + [wav.path, dst.path]
		try p.run(); p.waitUntilExit()
		XCTAssertEqual(p.terminationStatus, 0)
		return dst
	}

	private func request(_ url: URL, title: String = "Client call", people: [String] = []) -> RecordingController.ImportRequest {
		RecordingController.ImportRequest(fileURL: url, title: title, date: date, people: people)
	}

	private func note(_ title: String) throws -> String {
		try String(contentsOf: meetings.appendingPathComponent("\(title).md"), encoding: .utf8)
	}

	func testImportingAWavMakesAnOrdinaryMeeting() throws {
		let src = try sourceFile("call.wav")
		let before = try Data(contentsOf: src)
		runToCompletion { controller.importAudio(request(src, people: ["Alice", "Bob"])) }

		let n = try note("Client call")
		XCTAssertTrue(n.contains("date: 2025-03-04 09-15-00\naudio: recordings/Meeting 2025-03-04 09-15-00\nsource: import\nduration: 2\n"), n)
		XCTAssertTrue(n.contains("people:\n  - Alice\n  - Bob\n"), n)
		XCTAssertTrue(n.contains("[0:00] **Speaker:** Everyone is on this one track."), n)
		XCTAssertFalse(n.contains("**Them:**"), n)
		XCTAssertTrue(n.contains("## Short summary\nImported fine."), n)
		XCTAssertTrue(n.contains("## Audio\n\n**Recording**\n\n![[Meeting 2025-03-04 09-15-00.system.wav]]\n"), n)
		XCTAssertFalse(n.contains(".mic."), n)

		let rec = meetings.appendingPathComponent("recordings")
		XCTAssertTrue(FileManager.default.fileExists(atPath: rec.appendingPathComponent("Meeting 2025-03-04 09-15-00.system.wav").path))
		XCTAssertFalse(FileManager.default.fileExists(atPath: rec.appendingPathComponent("Meeting 2025-03-04 09-15-00.mic.wav").path))
		XCTAssertEqual(try Data(contentsOf: src), before, "the original file must be left alone")
		XCTAssertTrue(controller.status.hasPrefix("✅ Imported Client call"), controller.status)
	}

	func testM4AAndFlacAreDecoded() throws {
		let m4a = try sourceFile("a.m4a", format: ["-f", "m4af", "-d", "aac"])
		runToCompletion { controller.importAudio(request(m4a, title: "From m4a")) }
		XCTAssertTrue(try note("From m4a").contains("**Speaker:**"))

		unsetenv("MEETING_ENGINE_WHISPER_BIN")
		setenv("MEETING_ENGINE_WHISPER_BIN", try StubWhisper.emitting(in: vault, system: [(0, 1, "Flac works.")], mic: []), 1)
		let flac = try sourceFile("b.flac", format: ["-f", "flac", "-d", "flac"])
		runToCompletion { controller.importAudio(request(flac, title: "From flac")) }
		XCTAssertTrue(try note("From flac").contains("Flac works."))
		// Same date twice: the second import gets its own audio, not the first one's.
		XCTAssertTrue(try note("From flac").contains("audio: recordings/Meeting 2025-03-04 09-15-00 (2)"))
	}

	func testAnUnreadableFileLeavesNothingBehind() throws {
		let junk = outside.appendingPathComponent("notes.mp3")
		try Data("not audio".utf8).write(to: junk)
		runToCompletion { controller.importAudio(request(junk)) }
		XCTAssertFalse(FileManager.default.fileExists(atPath: meetings.appendingPathComponent("Client call.md").path))
		let left = try FileManager.default.contentsOfDirectory(atPath: meetings.appendingPathComponent("recordings").path)
		XCTAssertEqual(left, [])
		XCTAssertTrue(controller.status.hasPrefix("Couldn't read notes.mp3"), controller.status)
	}

	func testTitleClashGetsASuffixAndRegenerateKeepsItAnImport() throws {
		try "existing".write(to: meetings.appendingPathComponent("Client call.md"), atomically: true, encoding: .utf8)
		let src = try sourceFile("call.wav")
		runToCompletion { controller.importAudio(request(src)) }
		XCTAssertEqual(try note("Client call"), "existing")
		XCTAssertTrue(try note("Client call (2)").contains("source: import"))

		unsetenv("MEETING_ENGINE_WHISPER_BIN")
		setenv("MEETING_ENGINE_WHISPER_BIN", try StubWhisper.emitting(in: vault, system: [(0, 1, "Second pass.")], mic: []), 1)
		store.reload(folder: meetings)
		let m = store.meetings.first { $0.title == "Client call (2)" }!
		runToCompletion { controller.regenerate(m) }
		let n = try note("Client call (2)")
		XCTAssertTrue(n.contains("source: import"), n)
		XCTAssertTrue(n.contains("[0:00] **Speaker:** Second pass."), n)
		XCTAssertTrue(n.contains("**Recording**"), n)
	}

	func testTheFormIsPrefilledFromTheFile() throws {
		let src = try sourceFile("Weekly sync.wav")
		let r = RecordingController.importRequest(for: src)
		XCTAssertEqual(r.title, "Weekly sync")
		XCTAssertLessThan(abs(r.date.timeIntervalSinceNow), 120)
	}
}

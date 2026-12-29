// The note on disk is the product: its frontmatter and section layout have to
// stay byte-compatible with the Windows app (NOTE-FORMAT.md) and round-trip
// through the readers that re-generate from it.

import XCTest
@testable import MeetingEngineApp
import MeetingEngineCore

final class BuildNoteTests: XCTestCase {

	func testFullNoteLayout() {
		let note = RecordingController.buildNote(
			title: "Meeting 2026-06-24 10-00-00",
			date: "2026-06-24 10-00-00",
			audioBase: "recordings/Meeting 2026-06-24 10-00-00",
			durationSeconds: 1800,
			speakerCount: 3,
			summary: "## Short summary\nWe shipped it.",
			transcript: "[0:00] **You:** Hello.",
			audioExt: "m4a",
			model: "large-v3-turbo",
			summaryModel: "ollama/llama3.1:8b")

		XCTAssertEqual(note, """
		---
		type: meeting
		tags: [meeting]
		date: 2026-06-24 10-00-00
		audio: recordings/Meeting 2026-06-24 10-00-00
		duration: 1800
		speakers: 3
		model: large-v3-turbo
		summary_model: ollama/llama3.1:8b
		app_version: \(appVersion)
		---

		# Meeting 2026-06-24 10-00-00

		## Short summary
		We shipped it.

		## Transcript

		[0:00] **You:** Hello.

		## Audio

		**You (microphone)**

		![[Meeting 2026-06-24 10-00-00.mic.m4a]]

		**Them (system audio)**

		![[Meeting 2026-06-24 10-00-00.system.m4a]]

		""")
	}

	func testOptionalFrontmatterIsOmittedWhenUnset() {
		let note = RecordingController.buildNote(
			title: "T", date: "D", audioBase: "recordings/T",
			durationSeconds: 0, speakerCount: 1, summary: "", transcript: "x")
		XCTAssertFalse(note.contains("duration:"))
		XCTAssertFalse(note.contains("speakers:"))  // 1 speaker == the plain "Them"
		XCTAssertFalse(note.contains("model:"))
		XCTAssertFalse(note.contains("summary_model:"))  // no summary == nothing to credit
	}

	/// `summary_model:` must not collide with the whisper `model:` key - a reader
	/// asking for one must never get the other.
	func testSummaryModelAndTranscriptModelAreSeparateKeys() {
		let note = RecordingController.buildNote(
			title: "T", date: "D", audioBase: "recordings/T",
			durationSeconds: 10, speakerCount: 0, summary: "## Short summary\nx",
			transcript: "x", model: "large-v3-turbo", summaryModel: "claude/claude-opus-4-8")
		XCTAssertEqual(RecordingController.frontmatterValue("model", in: note), "large-v3-turbo")
		XCTAssertEqual(RecordingController.frontmatterValue("summary_model", in: note), "claude/claude-opus-4-8")
	}

	func testSummaryModelLabelsCarryProviderAndModelWithoutTheAPIKey() {
		XCTAssertEqual(SummaryEngine.ollama(url: "http://localhost:11434", model: "llama3.1:8b").label,
			"ollama/llama3.1:8b")
		let claude = SummaryEngine.claude(apiKey: "sk-ant-secret", model: "claude-opus-4-8")
		XCTAssertEqual(claude.label, "claude/claude-opus-4-8")
		XCTAssertFalse(claude.label.contains("secret"))
	}

	func testEmptyTranscriptGetsThePlaceholderNotAnEmptySection() {
		let note = RecordingController.buildNote(
			title: "T", date: "D", audioBase: "recordings/T",
			durationSeconds: 10, speakerCount: 0, summary: "", transcript: "")
		XCTAssertTrue(note.contains("## Transcript\n\n_(no speech detected)_\n"))
	}

	func testDeletedAudioReplacesTheEmbedsWithAnExplanation() {
		let note = RecordingController.buildNote(
			title: "T", date: "D", audioBase: "recordings/T",
			durationSeconds: 10, speakerCount: 0, summary: "", transcript: "x", audioExt: nil)
		XCTAssertTrue(note.contains("_Audio removed after transcription to save space._"))
		XCTAssertFalse(note.contains("![["))
	}

	func testEmbedsUseTheAudioFileNameNotItsFolderPath() {
		let note = RecordingController.buildNote(
			title: "T", date: "D", audioBase: "recordings/nested/Meeting X",
			durationSeconds: 1, speakerCount: 0, summary: "", transcript: "x")
		XCTAssertTrue(note.contains("![[Meeting X.mic.wav]]"))
		XCTAssertTrue(note.contains("audio: recordings/nested/Meeting X"))
	}

	func testFrontmatterReadsBackWhatBuildNoteWrote() {
		let note = RecordingController.buildNote(
			title: "T", date: "2026-06-24 10-00-00", audioBase: "recordings/T",
			durationSeconds: 42, speakerCount: 2, summary: "", transcript: "x")
		XCTAssertEqual(RecordingController.frontmatterValue("date", in: note), "2026-06-24 10-00-00")
		XCTAssertEqual(RecordingController.frontmatterValue("audio", in: note), "recordings/T")
		XCTAssertEqual(RecordingController.frontmatterValue("duration", in: note), "42")
		XCTAssertEqual(RecordingController.frontmatterValue("speakers", in: note), "2")
		XCTAssertEqual(RecordingController.frontmatterValue("app_version", in: note), appVersion)
	}
}

final class FrontmatterValueTests: XCTestCase {

	func testMissingKeyAndMissingFrontmatterBothReturnNil() {
		XCTAssertNil(RecordingController.frontmatterValue("nope", in: "---\ndate: x\n---\n"))
		XCTAssertNil(RecordingController.frontmatterValue("date", in: "# Just a note\ndate: x\n"))
	}

	func testBodyLinesAfterTheBlockAreNotRead() {
		let content = "---\ntype: meeting\n---\n\n# Title\n\naudio: not-frontmatter\n"
		XCTAssertNil(RecordingController.frontmatterValue("audio", in: content))
	}

	func testValueIsTrimmedAndKeepsInnerColons() {
		let content = "---\nurl: http://localhost:11434   \n---\n"
		XCTAssertEqual(RecordingController.frontmatterValue("url", in: content), "http://localhost:11434")
	}

	func testEmptyValueReadsAsEmptyStringNotNil() {
		XCTAssertEqual(RecordingController.frontmatterValue("model", in: "---\nmodel:\n---\n"), "")
	}
}

/// The `## My notes` section is the one part of the note the app never writes for
/// you - it's carried across every re-generate untouched, so these tests pin both
/// where it lives and that editing it leaves the rest of the note alone.
final class PersonalNotesTests: XCTestCase {

	private func note(personal: String, summary: String = "## Short summary\nWe shipped it.") -> String {
		RecordingController.buildNote(
			title: "T", date: "D", audioBase: "recordings/T",
			durationSeconds: 60, speakerCount: 0, personalNotes: personal,
			summary: summary, transcript: "[0:00] **You:** hi")
	}

	func testPersonalNotesSitUnderTheTitleAboveTheSummary() {
		let note = self.note(personal: "- [1:20] ask about the budget")
		XCTAssertTrue(note.contains("""
		# T

		## My notes

		- [1:20] ask about the budget

		## Short summary
		"""), note)
	}

	func testANoteWithoutPersonalNotesHasNoSuchSection() {
		XCTAssertFalse(note(personal: "").contains("## My notes"))
		XCTAssertFalse(note(personal: "   \n  ").contains("## My notes"))
	}

	func testTheSectionRoundTripsThroughTheReader() {
		let mine = "- [0:10] first\n- [2:05] second"
		XCTAssertEqual(RecordingController.existingPersonalNotes(in: note(personal: mine)), mine)
		XCTAssertEqual(RecordingController.existingPersonalNotes(in: note(personal: "")), "")
	}

	func testReadingIgnoresAHeadingThatMerelyStartsTheSameWay() {
		let content = "# T\n\n## My notes on the budget\nModel prose.\n\n## Transcript\n\nx\n"
		XCTAssertEqual(RecordingController.existingPersonalNotes(in: content), "")
	}

	func testEditingTheNotesLeavesTheGeneratedPartByteForByte() {
		let before = note(personal: "- [0:10] old")
		let after = RecordingController.noteWithPersonalNotes(before, "- [0:10] old\n- [3:00] new")

		XCTAssertEqual(RecordingController.existingPersonalNotes(in: after), "- [0:10] old\n- [3:00] new")
		XCTAssertEqual(after, note(personal: "- [0:10] old\n- [3:00] new"),
			"editing your notes must not reshape the rest of the note")
	}

	func testNotesAreAddedToANoteThatHasNoneYet() {
		let added = RecordingController.noteWithPersonalNotes(note(personal: ""), "- [0:30] jotted later")
		XCTAssertEqual(added, note(personal: "- [0:30] jotted later"))
	}

	func testEmptyNotesRemoveTheSectionEntirely() {
		let cleared = RecordingController.noteWithPersonalNotes(note(personal: "- [0:30] x"), "  \n ")
		XCTAssertEqual(cleared, note(personal: ""))
	}

	func testNotesGoAboveTheSummaryEvenWhenTheNoteHasNoTitleHeading() {
		let content = "## Short summary\nBody.\n\n## Transcript\n\nx\n"
		XCTAssertEqual(RecordingController.noteWithPersonalNotes(content, "mine"),
			"## My notes\n\nmine\n\n## Short summary\nBody.\n\n## Transcript\n\nx\n")
	}

	/// What the record panel does mid-meeting: stamp the line with the meeting
	/// clock and write it straight through to the note on disk.
	func testJottingDuringARecordingAppendsStampedLinesToTheNoteOnDisk() throws {
		let url = URL(fileURLWithPath: NSTemporaryDirectory())
			.appendingPathComponent("jot-\(UUID().uuidString).md")
		defer { try? FileManager.default.removeItem(at: url) }
		try note(personal: "", summary: "").write(to: url, atomically: true, encoding: .utf8)

		RecordingController.appendPersonalNote("ask about the budget", to: url, at: 74)
		RecordingController.appendPersonalNote("follow up with Dana", to: url, at: 3_723)

		let written = try String(contentsOf: url, encoding: .utf8)
		XCTAssertEqual(RecordingController.existingPersonalNotes(in: written),
			"- [1:14] ask about the budget\n- [1:02:03] follow up with Dana")
		XCTAssertTrue(written.contains("## Transcript"), "the rest of the note must survive")
	}

	func testASummaryKeptAfterAFailedReSummaryDoesNotSwallowYourNotes() {
		let block = RecordingController.existingSummaryBlock(in: note(personal: "- [0:10] mine"))
		XCTAssertEqual(block, "## Short summary\nWe shipped it.")
		XCTAssertFalse(block.contains("mine"))
	}
}

final class ExistingSummaryBlockTests: XCTestCase {

	private func note(summary: String) -> String {
		RecordingController.buildNote(
			title: "T", date: "D", audioBase: "recordings/T",
			durationSeconds: 1, speakerCount: 0, summary: summary, transcript: "[0:00] **You:** hi")
	}

	func testExtractsEverySummarySectionAndStopsAtTheTranscript() {
		let summary = "## Short summary\nOne line.\n\n## Action items\n- [ ] Do it"
		XCTAssertEqual(RecordingController.existingSummaryBlock(in: note(summary: summary)), summary)
	}

	func testANoteWithoutASummaryYieldsEmpty() {
		XCTAssertEqual(RecordingController.existingSummaryBlock(in: note(summary: "")), "")
	}

	func testTheTitleHeadingIsNotMistakenForASummary() {
		let block = RecordingController.existingSummaryBlock(in: note(summary: ""))
		XCTAssertFalse(block.contains("# T"))
	}

	func testWorksOnANoteWithNoFrontmatter() {
		let content = "# Title\n\n## Summary\nBody.\n\n## Transcript\n\nx\n"
		XCTAssertEqual(RecordingController.existingSummaryBlock(in: content), "## Summary\nBody.")
	}

	func testAudioSectionIsNotTreatedAsSummaryWhenTheTranscriptIsAbsent() {
		let content = "---\ntype: meeting\n---\n\n# T\n\n## Summary\nBody.\n\n## Audio\n\n![[x.wav]]\n"
		XCTAssertEqual(RecordingController.existingSummaryBlock(in: content), "## Summary\nBody.")
	}

	func testTranscriptLabelsIncludeNumberedAndNamedSpeakers() {
		XCTAssertEqual(NoteView.speakerSplit("**Them 2:** hi", timed: false)?.0, "Them 2")
		XCTAssertEqual(NoteView.speakerSplit("**Олена:** Добрий день", timed: true)?.0, "Олена")
		XCTAssertEqual(NoteView.speakerSplit("**Олена:** Добрий день", timed: true)?.1, "Добрий день")
		XCTAssertNil(NoteView.speakerSplit("**Important:** hi", timed: false))
		XCTAssertNil(NoteView.speakerSplit("plain text", timed: true))
	}
}

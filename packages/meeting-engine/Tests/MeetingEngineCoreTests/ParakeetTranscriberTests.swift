// The experimental Parakeet engine: language coverage, VAD-output parsing, the
// ≤15 s chunk plan, filler cleanup, and the WAV reader/writer. The real-model
// run at the end only happens where parakeet-cli, the VAD helper and the model
// are installed (a dev Mac); everywhere else it's skipped.

import XCTest
@testable import MeetingEngineCore

final class ParakeetTranscriberTests: XCTestCase {

	func testCoversItsLanguagesAndAuto() {
		for l in ["auto", "", "uk", "en", "ru", "de", "pl", "uk-UA", "EN"] {
			XCTAssertTrue(ParakeetTranscriber.covers(l), l)
		}
		for l in ["ja", "zh", "ar", "tr", "ko"] {
			XCTAssertFalse(ParakeetTranscriber.covers(l), l)
		}
	}

	func testParsesVADOutputInCentiseconds() {
		let out = """
		Detected 3 speech segments:
		Speech segment 0: start = 0.00, end = 534.00
		Speech segment 1: start = 653.00, end = 854.00
		garbage line
		Speech segment 2: start = 976.50, end = 1133.00
		"""
		let segs = ParakeetTranscriber.parseVADSegments(out)
		XCTAssertEqual(segs.count, 3)
		XCTAssertEqual(segs[0].start, 0, accuracy: 1e-9)
		XCTAssertEqual(segs[0].end, 5.34, accuracy: 1e-9)
		XCTAssertEqual(segs[2].start, 9.765, accuracy: 1e-9)
	}

	func testChunkPlanMergesCloseSpeechAndStaysUnderTheLimit() {
		// 0-5.34 and 6.53-8.54 are 1.19 s apart (> 1 s): separate.
		// 8.54 -> 9.0 gap 0.46 s: merged. A 40 s monologue: split into 3 even parts.
		let plan = ParakeetTranscriber.planChunks(speech: [
			(0, 5.34), (6.53, 8.54), (9.0, 12.0), (20, 60),
		], total: 61)
		XCTAssertEqual(plan.count, 5)
		XCTAssertEqual(plan[0].start, 0, accuracy: 1e-9)          // padding clamped at 0
		XCTAssertEqual(plan[1].start, 6.53 - 0.15, accuracy: 1e-9)
		XCTAssertEqual(plan[1].end, 12.0 + 0.15, accuracy: 1e-9)
		for c in plan {
			XCTAssertLessThanOrEqual(c.end - c.start, ParakeetTranscriber.maxChunkSeconds + 2 * ParakeetTranscriber.padSeconds + 1e-9)
		}
		XCTAssertEqual(plan.last!.end, 60.15, accuracy: 1e-9)
	}

	func testChunkPlanNeverMergesPastTheLimit() {
		let plan = ParakeetTranscriber.planChunks(speech: [(0, 10), (10.5, 20)], total: 30)
		XCTAssertEqual(plan.count, 2)
	}

	func testCleanTextStripsFillersAndDropsLaughter() {
		XCTAssertEqual(ParakeetTranscriber.cleanText("But um we can just have like uh separate server."),
			"But we can just have like separate server.")
		XCTAssertEqual(ParakeetTranscriber.cleanText("Uh, so we start."), "So we start.")
		XCTAssertEqual(ParakeetTranscriber.cleanText("Uh"), "")
		XCTAssertEqual(ParakeetTranscriber.cleanText("Ha ha ha."), "")
		XCTAssertEqual(ParakeetTranscriber.cleanText("Ха-ха!"), "")
		XCTAssertEqual(ParakeetTranscriber.cleanText("Так, це має сенс абсолютно.\n"), "Так, це має сенс абсолютно.")
		XCTAssertEqual(ParakeetTranscriber.cleanText("Mm-hmm."), "")
		XCTAssertEqual(ParakeetTranscriber.cleanText("Uh-huh."), "")
		// Words that merely contain the fillers are left alone.
		XCTAssertEqual(ParakeetTranscriber.cleanText("Umbrella and summary."), "Umbrella and summary.")
	}

	func testWavRoundTrip() throws {
		let samples: [Int16] = [0, 1, -1, 32767, -32768, 1234]
		let path = NSTemporaryDirectory() + "pk-\(UUID().uuidString).wav"
		defer { try? FileManager.default.removeItem(atPath: path) }
		try PCM16.write(samples, sampleRate: 16000, to: path)
		let back = try PCM16.read(path: path)
		XCTAssertEqual(back.samples, samples)
		XCTAssertEqual(back.sampleRate, 16000)
	}

	/// Real engine end-to-end on a synthesized phrase (needs `say`, the helpers
	/// from scripts/build-parakeet.sh and the model in ~/models).
	func testTranscribesSpeechWhenInstalled() throws {
		let model = ("~/models/" + ParakeetTranscriber.defaultModelFileName as NSString).expandingTildeInPath
		try XCTSkipUnless(ParakeetTranscriber.isAvailable(model: model), "Parakeet engine not installed")
		let aiff = NSTemporaryDirectory() + "pk-\(UUID().uuidString).aiff"
		defer { try? FileManager.default.removeItem(atPath: aiff) }
		try runProcess("/usr/bin/say", ["-v", "Samantha", "-o", aiff,
			"The quarterly budget review is scheduled for Thursday morning."])
		var fractions: [Double] = []
		let result = try ParakeetTranscriber.transcribe(wavPath: aiff, model: model, speaker: "Them",
			progress: { fractions.append($0) }, log: { _ in })
		XCTAssertFalse(result.usedWhisper, "clear English must stay on Parakeet")
		let segs = result.segments
		let text = segs.map(\.text).joined(separator: " ").lowercased()
		XCTAssertTrue(text.contains("budget"), text)
		XCTAssertTrue(text.contains("thursday"), text)
		XCTAssertEqual(segs.first?.speaker, "Them")
		XCTAssertEqual(fractions.last ?? 0, 1, accuracy: 1e-9)
	}

	// MARK: unsure readings → whisper

	private func reading(_ logprobs: [Double], duration: Double) -> ParakeetTranscriber.Reading {
		.init(duration: duration, text: "x",
			tokens: logprobs.map { .init(text: "▁x", start: 0, end: 0.1, logprob: $0) })
	}

	func testVerdicts() {
		typealias P = ParakeetTranscriber
		// Normal speech: confident, ~4-7 tokens/s.
		XCTAssertEqual(P.verdict(duration: 10, reading: reading(Array(repeating: -0.05, count: 45), duration: 10)), .keep)
		// The real failure: English-heavy speech read as English nonsense (-0.42, 2.5 tok/s).
		XCTAssertEqual(P.verdict(duration: 8.1, reading: reading(Array(repeating: -0.42, count: 20), duration: 8.1)), .reread)
		// Confident but far too few tokens for the speech: a language it doesn't know.
		XCTAssertEqual(P.verdict(duration: 10, reading: reading(Array(repeating: -0.05, count: 10), duration: 10)), .reread)
		// A chime/laugh: short and unsure → dropped, not re-read.
		XCTAssertEqual(P.verdict(duration: 0.8, reading: reading([-0.52, -0.6], duration: 0.8)), .drop)
		// A short but confident "Okay." stays.
		XCTAssertEqual(P.verdict(duration: 0.8, reading: reading([-0.1, -0.1], duration: 0.8)), .keep)
		// Too short to judge by log-probability, not a blip: kept.
		XCTAssertEqual(P.verdict(duration: 1.8, reading: reading([-0.3, -0.3, -0.3, -0.3], duration: 1.8)), .keep)
		// Speech by VAD, nothing read (or no output at all): whisper may hear it.
		XCTAssertEqual(P.verdict(duration: 3, reading: reading([], duration: 3)), .reread)
		XCTAssertEqual(P.verdict(duration: 3, reading: nil), .reread)
		XCTAssertEqual(P.verdict(duration: 1, reading: nil), .drop)
	}

	func testWholeTrackGoesToWhisperOnlyWhenMostOfItIsUnsure() {
		typealias P = ParakeetTranscriber
		let chunks: [(start: Double, end: Double)] = [(0, 10), (10, 20), (20, 30), (30, 31)]
		XCTAssertFalse(P.wholeTrackNeedsWhisper(chunks: chunks, verdicts: [.keep, .reread, .keep, .reread]))
		XCTAssertFalse(P.wholeTrackNeedsWhisper(chunks: chunks, verdicts: [.reread, .keep, .keep, .keep]))
		XCTAssertTrue(P.wholeTrackNeedsWhisper(chunks: chunks, verdicts: [.reread, .reread, .keep, .keep]))
		// A 1 s chunk isn't judged, so it can't tip the balance.
		XCTAssertFalse(P.wholeTrackNeedsWhisper(chunks: [(0, 10), (10, 11)], verdicts: [.keep, .reread]))
	}

	func testStitchedWhisperSegmentsMapBackToTheirChunks() {
		typealias P = ParakeetTranscriber
		// Chunk 3 (track 100-108 s) at 0 s in the stitched file, chunk 9 (track
		// 300-305 s) at 10 s (8 s + 2 s gap).
		let layout = [P.StitchedPiece(index: 3, offset: 0, length: 8, trackStart: 100),
		              P.StitchedPiece(index: 9, offset: 10, length: 5, trackStart: 300)]
		let segs = [TranscriptSegment(start: 0.5, end: 4, text: "a", speaker: "You"),
		            TranscriptSegment(start: 4.2, end: 9.5, text: "b", speaker: "You"),   // runs into the gap: clamped
		            TranscriptSegment(start: 10.4, end: 14, text: "c", speaker: "You")]
		let m = P.mapBack(segs, layout: layout)
		XCTAssertEqual(m[3]?.map(\.text), ["a", "b"])
		XCTAssertEqual(m[3]?[0].start ?? 0, 100.5, accuracy: 1e-9)
		XCTAssertEqual(m[3]?[1].end ?? 0, 108, accuracy: 1e-9)
		XCTAssertEqual(m[9]?.map(\.text), ["c"])
		XCTAssertEqual(m[9]?[0].start ?? 0, 300.4, accuracy: 1e-9)
		XCTAssertEqual(m[9]?[0].end ?? 0, 304, accuracy: 1e-9)
	}

	func testReadsParakeetJSON() throws {
		let path = NSTemporaryDirectory() + "pk-\(UUID().uuidString).json"
		defer { try? FileManager.default.removeItem(atPath: path) }
		try #"{"duration": 2.5, "text": " Hello there.", "tokens": [{"text": "▁Hello", "start": 0.08, "end": 0.24, "logprob": -0.01}, {"text": "▁there", "start": 0.3, "end": 0.5, "logprob": -0.03}]}"#
			.write(toFile: path, atomically: true, encoding: .utf8)
		let r = try XCTUnwrap(ParakeetTranscriber.readReading(jsonPath: path))
		XCTAssertEqual(r.text, " Hello there.")
		XCTAssertEqual(r.meanLogprob ?? 0, -0.02, accuracy: 1e-9)
		XCTAssertNil(ParakeetTranscriber.readReading(jsonPath: "/nonexistent.json"))
	}
}

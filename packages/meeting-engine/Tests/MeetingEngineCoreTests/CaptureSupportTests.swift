// The parts of capture that don't need a device: joining the mic pieces left by a
// dropout, and the diagnostic log.

import AVFoundation
import XCTest
@testable import MeetingEngineCore

final class CaptureSupportTests: XCTestCase {
	private var dir: URL!

	override func setUpWithError() throws {
		dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("capture-\(UUID().uuidString)")
		try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
	}

	override func tearDownWithError() throws {
		DiagnosticLog.setEnabled(false, appVersion: "")
		DiagnosticLog.useFolder(nil)
		DiagnosticLog.maxBytes = 2 * 1024 * 1024
		try? FileManager.default.removeItem(at: dir)
	}

	/// A constant-amplitude WAV, so "was this stretch audio or silence" is a sample check.
	private func wav(_ name: String, seconds: Double) throws -> URL {
		let url = dir.appendingPathComponent(name)
		let file = try AVAudioFile(forWriting: url, settings: [
			AVFormatIDKey: kAudioFormatLinearPCM, AVSampleRateKey: 48_000.0, AVNumberOfChannelsKey: 1,
			AVLinearPCMBitDepthKey: 16, AVLinearPCMIsFloatKey: false], commonFormat: .pcmFormatFloat32, interleaved: false)
		let frames = AVAudioFrameCount(seconds * 48_000)
		let buf = AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: frames)!
		buf.frameLength = frames
		for i in 0..<Int(frames) { buf.floatChannelData![0][i] = 0.5 }
		try file.write(from: buf)
		return url
	}

	func testPiecesAreJoinedWithSilenceInTheGap() throws {
		let first = try wav("a.wav", seconds: 1), second = try wav("b.wav", seconds: 2)
		let out = dir.appendingPathComponent("out.wav")
		let frames = try joinWavPieces([(first, 0), (dir.appendingPathComponent("missing.wav"), 1.5), (second, 3)],
			sampleRate: 48_000, to: out)
		XCTAssertEqual(frames, 5 * 48_000)

		let f = try AVAudioFile(forReading: out)
		let buf = AVAudioPCMBuffer(pcmFormat: f.processingFormat, frameCapacity: AVAudioFrameCount(f.length))!
		try f.read(into: buf)
		let s = buf.floatChannelData![0]
		XCTAssertEqual(s[24_000], 0.5, accuracy: 0.01)
		XCTAssertEqual(s[2 * 48_000], 0, accuracy: 0.001)
		XCTAssertEqual(s[4 * 48_000], 0.5, accuracy: 0.01)
	}

	func testLogIsSilentUntilEnabledThenRotatesAndClears() throws {
		DiagnosticLog.useFolder(dir.appendingPathComponent("logs"))
		DiagnosticLog.write("nothing yet"); DiagnosticLog.flush()
		XCTAssertFalse(FileManager.default.fileExists(atPath: DiagnosticLog.fileURL.path))

		DiagnosticLog.setEnabled(true, appVersion: "1.2.3")
		DiagnosticLog.write("hello"); DiagnosticLog.flush()
		let text = try String(contentsOf: DiagnosticLog.fileURL, encoding: .utf8)
		XCTAssertTrue(text.contains("v1.2.3"))
		XCTAssertTrue(text.contains("  hello\n"))

		DiagnosticLog.maxBytes = 10
		DiagnosticLog.write("after rotation"); DiagnosticLog.flush()
		XCTAssertFalse(try String(contentsOf: DiagnosticLog.fileURL, encoding: .utf8).contains("hello"))
		XCTAssertTrue(FileManager.default.fileExists(atPath: DiagnosticLog.fileURL.path + ".1"))

		DiagnosticLog.clear()
		XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: DiagnosticLog.folder.path), [])
	}
}

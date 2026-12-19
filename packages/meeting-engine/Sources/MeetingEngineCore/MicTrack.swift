// The microphone side of a recording.
//
// A mic can vanish mid-meeting (a Bluetooth headset drops, a USB mic is
// unplugged). AVFoundation then ends the recording file, so each device session
// records its own piece; on loss we reopen the mic - the same one, or the system
// default if it's gone - and at the end the pieces are joined with silence in the
// gaps, so the track stays aligned with the system audio.

import Foundation
import AVFoundation

/// An input device, for the settings picker.
public struct InputDevice: Identifiable, Hashable {
	public let id: String
	public let name: String
}

/// A track that stopped delivering audio mid-recording.
public struct CaptureLoss {
	public let recovered: Bool
	public let message: String
}

final class MicTrack {
	private let deviceID: String?
	private let log: (String) -> Void
	var onLoss: ((CaptureLoss) -> Void)?

	private let queue = DispatchQueue(label: "com.servika.meeting-engine.mic")
	private let lock = NSLock()
	private var current: MicPiece?   // guarded by `lock` (the level meter reads it)
	private var pieces: [(url: URL, offset: TimeInterval)] = []
	private var started = Date()
	private var stopping = false

	private static let retryDelay: TimeInterval = 2
	private static let maxAttempts = 5

	init(deviceID: String?, log: @escaping (String) -> Void) {
		self.deviceID = deviceID
		self.log = log
	}

	static func devices() -> [InputDevice] {
		AVCaptureDevice.DiscoverySession(deviceTypes: [.microphone, .external], mediaType: .audio, position: .unspecified)
			.devices.map { InputDevice(id: $0.uniqueID, name: $0.localizedName) }
	}

	/// Start recording. False when no mic could be opened.
	func start() -> Bool {
		queue.sync {
			started = Date()
			return open()
		}
	}

	var level: Float {
		lock.lock(); defer { lock.unlock() }
		return current?.level ?? 0
	}

	/// Stop and return the recorded pieces, each with its start time.
	func stop() -> [(url: URL, offset: TimeInterval)] {
		queue.sync {
			stopping = true
			current?.finish()
			lock.lock(); current = nil; lock.unlock()
			return pieces
		}
	}

	// On `queue`.
	private func open() -> Bool {
		let chosen = deviceID.flatMap { $0.isEmpty ? nil : AVCaptureDevice(uniqueID: $0) }
		if let deviceID, !deviceID.isEmpty, chosen == nil { log("chosen mic isn't connected - using the default one") }
		guard let device = chosen ?? AVCaptureDevice.default(for: .audio) else { return false }
		do {
			let piece = try MicPiece(device: device)
			piece.onUnexpectedEnd = { [weak self, weak piece] reason in
				self?.queue.async {
					guard let self, let piece, piece === self.current, !self.stopping else { return }
					self.lost(reason)
				}
			}
			lock.lock(); current = piece; lock.unlock()
			pieces.append((piece.url, pieces.isEmpty ? 0 : Date().timeIntervalSince(started)))
			piece.begin()
			log("mic: \(device.localizedName)")
			return true
		} catch {
			log("mic capture failed to start: \(error.localizedDescription)")
			return false
		}
	}

	private func lost(_ reason: String) {
		log("mic stopped mid-recording (\(reason)) - reconnecting")
		current?.close()
		lock.lock(); current = nil; lock.unlock()
		retry(attempt: 1)
	}

	private func retry(attempt: Int) {
		guard !stopping else { return }
		if open() {
			onLoss?(CaptureLoss(recovered: true,
				message: "The microphone dropped out and was reconnected. A few seconds of your side may be missing."))
		} else if attempt < Self.maxAttempts {
			queue.asyncAfter(deadline: .now() + Self.retryDelay) { [weak self] in self?.retry(attempt: attempt + 1) }
		} else {
			log("mic could not be reconnected")
			onLoss?(CaptureLoss(recovered: false,
				message: "The microphone stopped and couldn't be reconnected. Only the other side is being recorded."))
		}
	}
}

/// One uninterrupted stretch of mic audio from one device, in its own CAF file.
private final class MicPiece: NSObject, AVCaptureFileOutputRecordingDelegate {
	let url = URL(fileURLWithPath: NSTemporaryDirectory() + "me-mic-\(UUID().uuidString).caf")
	var onUnexpectedEnd: ((String) -> Void)?
	private let session = AVCaptureSession()
	private let output = AVCaptureAudioFileOutput()
	private let done = DispatchSemaphore(value: 0)

	init(device: AVCaptureDevice) throws {
		super.init()
		let input = try AVCaptureDeviceInput(device: device)
		guard session.canAddInput(input), session.canAddOutput(output) else {
			throw EngineError(message: "the microphone can't be used for recording")
		}
		session.addInput(input)
		session.addOutput(output)
	}

	func begin() {
		session.startRunning()
		output.startRecording(to: url, outputFileType: .caf, recordingDelegate: self)
	}

	var level: Float {
		output.connection(with: .audio)?.audioChannels.first.map { dbNormFromDB($0.averagePowerLevel) } ?? 0
	}

	/// Stop on request, waiting for the file to be finalized.
	func finish() {
		onUnexpectedEnd = nil
		if output.isRecording {
			output.stopRecording()
			_ = done.wait(timeout: .now() + 5)
		}
		close()
	}

	func close() { session.stopRunning() }

	func fileOutput(_ output: AVCaptureFileOutput, didFinishRecordingTo outputFileURL: URL,
		from connections: [AVCaptureConnection], error: Error?) {
		done.signal()
		onUnexpectedEnd?(error?.localizedDescription ?? "the device stopped delivering audio")
	}
}

/// Join mono 16-bit WAV pieces recorded at `sampleRate` into one WAV, with silence
/// where nothing was captured. Unreadable pieces are skipped. Returns the frames
/// written. Streams, so a long meeting isn't held in memory.
@discardableResult
func joinWavPieces(_ pieces: [(url: URL, offset: TimeInterval)], sampleRate: Double, to destination: URL) throws -> Int64 {
	let settings: [String: Any] = [
		AVFormatIDKey: kAudioFormatLinearPCM, AVSampleRateKey: sampleRate, AVNumberOfChannelsKey: 1,
		AVLinearPCMBitDepthKey: 16, AVLinearPCMIsFloatKey: false, AVLinearPCMIsBigEndianKey: false,
	]
	let out = try AVAudioFile(forWriting: destination, settings: settings, commonFormat: .pcmFormatFloat32, interleaved: false)
	let chunk: AVAudioFrameCount = 65_536
	guard let buffer = AVAudioPCMBuffer(pcmFormat: out.processingFormat, frameCapacity: chunk) else {
		throw EngineError(message: "could not allocate an audio buffer")
	}
	for piece in pieces {
		guard let input = try? AVAudioFile(forReading: piece.url), input.processingFormat == out.processingFormat else { continue }
		var gap = Int64(piece.offset * sampleRate) - out.length
		while gap > 0 {
			buffer.frameLength = AVAudioFrameCount(min(gap, Int64(chunk)))
			memset(buffer.floatChannelData![0], 0, Int(buffer.frameLength) * MemoryLayout<Float>.size)
			try out.write(from: buffer)
			gap -= Int64(buffer.frameLength)
		}
		while input.framePosition < input.length {
			try input.read(into: buffer)
			if buffer.frameLength == 0 { break }
			try out.write(from: buffer)
		}
	}
	return out.length
}

// Experimental second transcription engine: NVIDIA Parakeet TDT 0.6B v3, run
// through our `parakeet-json` (native/parakeet-json, built inside whisper.cpp).
//
// Parakeet covers 25 European languages (Ukrainian, Russian and English among
// them), and is roughly 10× faster than whisper large-v3 at similar quality on
// plain speech - but it has no language detection, no VAD, no prompt, and it
// drops sentences when given more than ~15 s at once. So each track is:
//   1. converted to 16 kHz mono (afconvert, as for whisper),
//   2. cut into speech segments by Silero VAD (`whisper-vad-speech-segments`),
//   3. regrouped into chunks of at most 15 s,
//   4. read by one `parakeet-json` process per batch of chunks, which also
//      gives each token's log-probability,
//   5. checked: a chunk Parakeet read unsurely (a language it doesn't know, a
//      sound) is re-read by whisper; most of a track unsure → whisper reads the
//      whole track (see `verdict` / `wholeTrackNeedsWhisper`),
// and every chunk becomes one TranscriptSegment, so the rest of the pipeline
// (echo removal, You/Them merge, diarization relabeling) works unchanged.

import Foundation

public enum ParakeetTranscriber {
	static let cliName = "parakeet-json"
	static let vadName = "whisper-vad-speech-segments"
	static let vadModelName = "ggml-silero-v5.1.2.bin"

	/// Default model location (what Settings downloads).
	public static let defaultModelFileName = "ggml-parakeet-tdt-0.6b-v3-q8_0.bin"
	public static let modelDownloadURL = URL(string:
		"https://huggingface.co/ggml-org/parakeet-GGUF/resolve/35156454d1a39de06863303dd209fd2bed6ee079/ggml-parakeet-tdt-0.6b-v3-q8_0.bin")!

	/// Longest audio handed to Parakeet in one pass.
	static let maxChunkSeconds = 15.0
	/// Neighbouring speech this close together is read as one chunk (more context).
	static let maxGapSeconds = 1.0
	/// Audio kept around each chunk so word edges aren't clipped.
	static let padSeconds = 0.15
	/// Chunks per parakeet-json process: the model loads once per batch, and
	/// batching is what lets progress (and cancellation) move during a long track.
	static let batchSize = 40

	// Unsure-reading thresholds. Calibrated on real uk/en meetings (2026-12-11):
	// the one true failure (English-heavy speech inside Ukrainian read as English
	// nonsense) scored -0.42; normal English chunks -0.01…-0.17; normal Ukrainian
	// mostly -0.02…-0.2, with surzhyk/Russian-mixed ones down to about -0.32. So
	// -0.2 catches every failure plus ~5-10% of fine chunks - harmless, since
	// those are re-read by whisper rather than dropped.
	/// Under this mean token log-probability Parakeet is guessing.
	static let unsureLogprob = -0.2
	/// …or under this many tokens per second of speech.
	static let unsureTokensPerSecond = 1.5
	/// Chunks shorter than this aren't judged on log-probability (too few tokens).
	static let minJudgedSeconds = 2.0
	/// Tokens-per-second is only meaningful on chunks at least this long.
	static let minRateJudgedSeconds = 5.0
	/// A chunk this short read this unsurely is a chime/click/laugh, not speech.
	static let blipMaxSeconds = 1.5
	static let blipLogprob = -0.5
	/// Over this share of judged chunks unsure: the track isn't in a language
	/// Parakeet reads - whisper takes the whole track.
	static let wholeTrackUnsureShare = 0.5
	/// Silence between chunks stitched together for one whisper re-read.
	static let rereadGapSeconds = 2.0

	/// ISO 639-1 codes Parakeet TDT 0.6B v3 was trained on.
	public static let languages: Set<String> = [
		"bg", "hr", "cs", "da", "nl", "en", "et", "fi", "fr", "de", "el", "hu", "it",
		"lv", "lt", "mt", "pl", "pt", "ro", "sk", "sl", "es", "sv", "ru", "uk",
	]

	/// Whether Parakeet can read meetings in `language`. "auto" counts as covered:
	/// Parakeet doesn't detect languages, it just reads - and unsure chunks go to
	/// whisper anyway. A pinned language outside its 25 isn't covered.
	public static func covers(_ language: String) -> Bool {
		let code = language.lowercased().split(whereSeparator: { $0 == "-" || $0 == "_" }).first.map(String.init) ?? ""
		return code.isEmpty || code == "auto" || languages.contains(code)
	}

	/// The whisper setup used for chunks Parakeet reads unsurely.
	public struct WhisperFallback {
		public let model: String
		public let language: String
		public let prompt: String
		public init(model: String, language: String, prompt: String) {
			self.model = model; self.language = language; self.prompt = prompt
		}
	}

	public struct Result {
		public let segments: [TranscriptSegment]
		/// Speech chunks the track was cut into.
		public let chunks: Int
		/// Chunks whisper re-read because Parakeet was unsure.
		public let rereadByWhisper: Int
		/// Whisper read the whole track (most of it was unsure).
		public let wholeTrackByWhisper: Bool
		/// Whether any of the transcript came from whisper.
		public var usedWhisper: Bool { wholeTrackByWhisper || rereadByWhisper > 0 }
	}

	// MARK: availability

	/// Why the engine's helpers can't run (binaries / VAD model), or nil. The
	/// Parakeet model itself is checked separately - Settings offers a download.
	public static func toolsUnavailableReason() -> String? {
		if resolve(cliName) == nil { return "\(cliName) not installed (run scripts/build-parakeet.sh)" }
		if resolve(vadName) == nil { return "\(vadName) not installed (run scripts/build-parakeet.sh)" }
		if vadModel() == nil { return "Silero VAD model not found" }
		return nil
	}

	public static func isAvailable(model: String) -> Bool {
		toolsUnavailableReason() == nil && FileManager.default.fileExists(atPath: (model as NSString).expandingTildeInPath)
	}

	// MARK: transcription

	/// - Parameter fallback: whisper for unsure chunks; nil (or a missing model)
	///   keeps Parakeet's reading of everything.
	public static func transcribe(
		wavPath: String,
		model: String,
		speaker: String,
		fallback: WhisperFallback? = nil,
		progress: ((Double) -> Void)? = nil,
		cancel: CancelToken? = nil,
		log: (String) -> Void
	) throws -> Result {
		if cancel?.isCancelled == true { throw CancelledError() }
		let modelPath = (model as NSString).expandingTildeInPath
		guard FileManager.default.fileExists(atPath: modelPath) else {
			throw EngineError(message: "Parakeet model not found: \(modelPath)")
		}
		guard let cli = resolve(cliName), let vadBin = resolve(vadName), let vad = vadModel() else {
			throw EngineError(message: "Parakeet engine unavailable: \(toolsUnavailableReason() ?? "unknown")")
		}
		let empty = Result(segments: [], chunks: 0, rereadByWhisper: 0, wholeTrackByWhisper: false)
		let src = (wavPath as NSString).expandingTildeInPath
		guard FileManager.default.fileExists(atPath: src) else {
			log("\(speaker): audio track not found, skipping")
			return empty
		}
		let whisper = fallback.flatMap { fb -> WhisperFallback? in
			FileManager.default.fileExists(atPath: (fb.model as NSString).expandingTildeInPath) ? fb : nil
		}
		// Parakeet's share of the progress bar; whisper's re-read gets the rest.
		let pkShare = whisper == nil ? 1.0 : 0.8

		let work = NSTemporaryDirectory() + "me-pk-\(UUID().uuidString)"
		try FileManager.default.createDirectory(atPath: work, withIntermediateDirectories: true)
		defer { try? FileManager.default.removeItem(atPath: work) }
		let wav16 = work + "/track.16k.wav"

		log("converting \((src as NSString).lastPathComponent) -> 16 kHz mono")
		try runProcess("/usr/bin/afconvert", ["-f", "WAVE", "-d", "LEI16@16000", "-c", "1", src, wav16])

		let pcm = try PCM16.read(path: wav16)
		let rate = Double(pcm.sampleRate)
		let total = Double(pcm.samples.count) / rate
		func samples(_ c: (start: Double, end: Double)) -> ArraySlice<Int16> {
			let from = max(0, Int(c.start * rate)), to = min(pcm.samples.count, Int(c.end * rate))
			return to > from ? pcm.samples[from..<to] : []
		}

		log("finding speech in \(speaker) track…")
		let vadOut = try runCapturingStdout(vadBin, ["-f", wav16, "-vm", vad, "-vmsd", "\(Int(maxChunkSeconds))", "-np"], cancel: cancel)
		let chunks = planChunks(speech: parseVADSegments(vadOut), total: total).filter { !samples($0).isEmpty }
		if chunks.isEmpty {
			log("\(speaker): no speech detected")
			return empty
		}

		var files: [String] = []
		for (i, c) in chunks.enumerated() {
			let path = work + String(format: "/%05d.wav", i)
			try PCM16.write(Array(samples(c)), sampleRate: pcm.sampleRate, to: path)
			files.append(path)
		}

		log("transcribing \(speaker) track with Parakeet (\(files.count) chunks)…")
		let threads = max(1, min(8, ProcessInfo.processInfo.activeProcessorCount))
		var done = 0
		for batch in stride(from: 0, to: files.count, by: batchSize).map({ Array(files[$0..<min($0 + batchSize, files.count)]) }) {
			if cancel?.isCancelled == true { throw CancelledError() }
			try runWhisper(cli, ["-m", modelPath, "-t", "\(threads)"] + batch, cancel: cancel, progress: nil)
			done += batch.count
			progress?(pkShare * Double(done) / Double(files.count))
		}

		let readings = files.map { readReading(jsonPath: $0 + ".json") }
		let verdicts = zip(chunks, readings).map { verdict(duration: $0.end - $0.start, reading: $1) }

		// Most of the track unsure: it isn't in a language Parakeet reads.
		if let fb = whisper, wholeTrackNeedsWhisper(chunks: chunks, verdicts: verdicts) {
			log("\(speaker): Parakeet unsure on most of the track - whisper reads it instead")
			let segs = try Transcriber.transcribe(wavPath: wav16, model: fb.model, language: fb.language, prompt: fb.prompt,
				speaker: speaker, progress: { progress?(pkShare + (1 - pkShare) * $0) }, cancel: cancel, log: log)
			return Result(segments: segs, chunks: chunks.count, rereadByWhisper: 0, wholeTrackByWhisper: true)
		}

		// Re-read the unsure chunks with whisper: stitched into one file (one
		// model load), then mapped back onto the track's timeline.
		var fromWhisper: [Int: [TranscriptSegment]] = [:]
		let unsure = verdicts.indices.filter { verdicts[$0] == .reread }
		if let fb = whisper, !unsure.isEmpty {
			log("\(speaker): whisper re-reads \(unsure.count) unsure chunk(s)")
			var stitched: [Int16] = []
			var layout: [StitchedPiece] = []
			let gap = [Int16](repeating: 0, count: Int(rereadGapSeconds * rate))
			for i in unsure {
				let piece = samples(chunks[i])
				layout.append(StitchedPiece(index: i, offset: Double(stitched.count) / rate,
					length: Double(piece.count) / rate, trackStart: chunks[i].start))
				stitched += piece
				stitched += gap
			}
			let rereadPath = work + "/reread.wav"
			try PCM16.write(stitched, sampleRate: pcm.sampleRate, to: rereadPath)
			let segs = try Transcriber.transcribe(wavPath: rereadPath, model: fb.model, language: fb.language, prompt: fb.prompt,
				speaker: speaker, progress: { progress?(pkShare + (1 - pkShare) * $0) }, cancel: cancel, log: log)
			fromWhisper = mapBack(segs, layout: layout)
		}
		progress?(1)

		var segments: [TranscriptSegment] = []
		var reread = 0
		for (i, c) in chunks.enumerated() {
			switch verdicts[i] {
			case .drop:
				continue
			case .reread where fromWhisper[i]?.isEmpty == false:
				segments += fromWhisper[i]!
				reread += 1
			default:
				// Kept - or unsure but whisper heard nothing there / isn't set up:
				// Parakeet's reading beats losing the chunk.
				let text = cleanText(readings[i]?.text ?? "")
				if !text.isEmpty { segments.append(TranscriptSegment(start: c.start, end: c.end, text: text, speaker: speaker)) }
			}
		}
		return Result(segments: segments, chunks: chunks.count, rereadByWhisper: reread, wholeTrackByWhisper: false)
	}

	// MARK: reading checks (unit-tested)

	/// What parakeet-json wrote for one chunk.
	struct Reading: Decodable {
		struct Token: Decodable { let text: String; let start: Double; let end: Double; let logprob: Double }
		let duration: Double
		let text: String
		let tokens: [Token]

		var meanLogprob: Double? { tokens.isEmpty ? nil : tokens.map(\.logprob).reduce(0, +) / Double(tokens.count) }
	}

	static func readReading(jsonPath: String) -> Reading? {
		guard let d = FileManager.default.contents(atPath: jsonPath) else { return nil }
		return try? JSONDecoder().decode(Reading.self, from: d)
	}

	enum Verdict: Equatable { case keep, reread, drop }

	/// Is Parakeet's reading of a chunk trustworthy?
	static func verdict(duration: Double, reading: Reading?) -> Verdict {
		// No answer at all (tool failed on this file): let whisper try.
		guard let r = reading else { return duration >= minJudgedSeconds ? .reread : .drop }
		guard let mean = r.meanLogprob else {
			// Speech by VAD, nothing read: whisper may hear it.
			return duration >= minJudgedSeconds ? .reread : .drop
		}
		if duration <= blipMaxSeconds && mean < blipLogprob { return .drop }
		if duration >= minJudgedSeconds && mean < unsureLogprob { return .reread }
		if duration >= minRateJudgedSeconds && Double(r.tokens.count) / duration < unsureTokensPerSecond { return .reread }
		return .keep
	}

	/// Whisper should read the whole track when most of its (judged) speech was unsure.
	static func wholeTrackNeedsWhisper(chunks: [(start: Double, end: Double)], verdicts: [Verdict]) -> Bool {
		var judged = 0.0, unsure = 0.0
		for (c, v) in zip(chunks, verdicts) where c.end - c.start >= minJudgedSeconds {
			judged += c.end - c.start
			if v == .reread { unsure += c.end - c.start }
		}
		return judged > 0 && unsure / judged > wholeTrackUnsureShare
	}

	/// One chunk inside the stitched re-read file.
	struct StitchedPiece { let index: Int; let offset: Double; let length: Double; let trackStart: Double }

	/// Map whisper segments from the stitched file back to their chunks, on the
	/// track's own timeline (keyed by chunk index).
	static func mapBack(_ segs: [TranscriptSegment], layout: [StitchedPiece]) -> [Int: [TranscriptSegment]] {
		var out: [Int: [TranscriptSegment]] = [:]
		for s in segs {
			// The piece this segment starts in (or the gap right after it).
			guard let p = layout.last(where: { $0.offset <= s.start + 0.05 }) else { continue }
			let start = p.trackStart + max(0, s.start - p.offset)
			let end = p.trackStart + min(p.length, max(0, s.end - p.offset))
			out[p.index, default: []].append(TranscriptSegment(start: start, end: max(start, end), text: s.text, speaker: s.speaker))
		}
		return out
	}

	// MARK: pure helpers (unit-tested)

	/// Parse `whisper-vad-speech-segments` output ("start = 653.00, end = 854.00",
	/// in centiseconds) into (start, end) seconds.
	static func parseVADSegments(_ output: String) -> [(start: Double, end: Double)] {
		var out: [(Double, Double)] = []
		for line in output.split(separator: "\n") {
			guard let s = line.range(of: "start = "), let e = line.range(of: ", end = ") else { continue }
			let startStr = line[s.upperBound..<e.lowerBound]
			let endStr = line[e.upperBound...].prefix { $0.isNumber || $0 == "." }
			if let a = Double(startStr), let b = Double(endStr), b > a { out.append((a / 100, b / 100)) }
		}
		return out
	}

	/// Group VAD speech segments into chunks of at most `maxChunkSeconds`:
	/// neighbours closer than `maxGapSeconds` are merged, a segment longer than
	/// the limit is split evenly, and each chunk is padded (clamped to the track).
	static func planChunks(speech: [(start: Double, end: Double)], total: Double) -> [(start: Double, end: Double)] {
		var pieces: [(Double, Double)] = []
		for s in speech.sorted(by: { $0.start < $1.start }) {
			let len = s.end - s.start
			if len <= maxChunkSeconds { pieces.append((s.start, s.end)); continue }
			let n = Int((len / maxChunkSeconds).rounded(.up))
			let step = len / Double(n)
			for k in 0..<n { pieces.append((s.start + Double(k) * step, s.start + Double(k + 1) * step)) }
		}
		var merged: [(start: Double, end: Double)] = []
		for p in pieces {
			if let last = merged.last, p.0 - last.end <= maxGapSeconds, p.1 - last.start <= maxChunkSeconds {
				merged[merged.count - 1].end = max(last.end, p.1)
			} else {
				merged.append((p.0, p.1))
			}
		}
		return merged.map { (max(0, $0.start - padSeconds), min(total, $0.end + padSeconds)) }.filter { $0.end > $0.start }
	}

	/// Parakeet transcribes hesitations ("uh", "um") and turns a lone chime or a
	/// laugh into a line; whisper drops both. Strip the fillers, and drop a chunk
	/// that's nothing but filler / laughter.
	static func cleanText(_ raw: String) -> String {
		var t = raw.replacingOccurrences(of: "\n", with: " ").trimmingCharacters(in: .whitespacesAndNewlines)
		t = t.replacingOccurrences(of: #"(?i)(^|\s)(uh+|um+|erm|hmm+|mm+)[,.]?(?=\s|$)"#, with: "$1", options: .regularExpression)
		t = t.replacingOccurrences(of: #"\s{2,}"#, with: " ", options: .regularExpression)
			.trimmingCharacters(in: .whitespacesAndNewlines)
		let letters = t.lowercased().filter { $0.isLetter }
		if letters.isEmpty { return "" }
		if letters.range(of: #"^(ha)+$|^(ах)+$|^(ха)+$|^m+h+m+$|^uh+h?uh$|^aha$"#, options: .regularExpression) != nil { return "" }
		// A leading capital after a stripped filler ("Uh, so we…" -> "so we…").
		if let first = t.first, first.isLowercase, raw.trimmingCharacters(in: .whitespaces).first?.isUppercase == true {
			t = first.uppercased() + t.dropFirst()
		}
		return t
	}

	// MARK: plumbing

	/// `packages/meeting-engine/vendor`, where the build scripts put the helpers -
	/// found only when running from a source checkout (swift run / swift test).
	private static let devVendorDir = URL(fileURLWithPath: #filePath)
		.deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
		.appendingPathComponent("vendor").path

	private static func resolve(_ name: String) -> String? {
		if let res = Bundle.main.resourceURL {
			let bundled = res.appendingPathComponent(name).path
			if FileManager.default.isExecutableFile(atPath: bundled) { return bundled }
		}
		for dir in [devVendorDir, "/opt/homebrew/bin", "/usr/local/bin"] {
			let candidate = "\(dir)/\(name)"
			if FileManager.default.isExecutableFile(atPath: candidate) { return candidate }
		}
		return nil
	}

	private static func vadModel() -> String? {
		var candidates: [String] = []
		if let res = Bundle.main.resourceURL?.path { candidates.append(res + "/" + vadModelName) }
		candidates.append(("~/models/" + vadModelName as NSString).expandingTildeInPath)
		candidates.append(devVendorDir + "/" + vadModelName)
		return candidates.first { FileManager.default.fileExists(atPath: $0) }
	}
}

/// Minimal 16-bit PCM mono WAV reader/writer (what afconvert produces for us).
enum PCM16 {
	struct Audio { let samples: [Int16]; let sampleRate: Int }

	static func read(path: String) throws -> Audio {
		let d = try Data(contentsOf: URL(fileURLWithPath: path))
		return try parse(d)
	}

	static func parse(_ d: Data) throws -> Audio {
		func u32(_ o: Int) -> Int { Int(d[o]) | Int(d[o + 1]) << 8 | Int(d[o + 2]) << 16 | Int(d[o + 3]) << 24 }
		func u16(_ o: Int) -> Int { Int(d[o]) | Int(d[o + 1]) << 8 }
		let b = d.startIndex
		guard d.count >= 12, String(bytes: d[b..<b + 4], encoding: .ascii) == "RIFF",
			String(bytes: d[b + 8..<b + 12], encoding: .ascii) == "WAVE"
		else { throw EngineError(message: "not a WAV file") }
		var off = b + 12
		var rate = 16000, channels = 1, bits = 16
		while off + 8 <= d.endIndex {
			let id = String(bytes: d[off..<off + 4], encoding: .ascii) ?? ""
			let size = u32(off + 4)
			let body = off + 8
			if id == "fmt ", body + 16 <= d.endIndex {
				channels = u16(body + 2); rate = u32(body + 4); bits = u16(body + 14)
			} else if id == "data" {
				guard channels == 1, bits == 16 else { throw EngineError(message: "expected 16-bit mono WAV") }
				let end = min(d.endIndex, body + size)
				let count = (end - body) / 2
				var samples = [Int16](repeating: 0, count: count)
				samples.withUnsafeMutableBytes { _ = d.copyBytes(to: $0, from: body..<body + count * 2) }
				return Audio(samples: samples.map { Int16(littleEndian: $0) }, sampleRate: rate)
			}
			off = body + size + (size % 2)
		}
		throw EngineError(message: "WAV has no data chunk")
	}

	static func write(_ samples: [Int16], sampleRate: Int, to path: String) throws {
		var d = Data()
		func put32(_ v: Int) { withUnsafeBytes(of: UInt32(v).littleEndian) { d.append(contentsOf: $0) } }
		func put16(_ v: Int) { withUnsafeBytes(of: UInt16(v).littleEndian) { d.append(contentsOf: $0) } }
		let dataBytes = samples.count * 2
		d.append(contentsOf: Array("RIFF".utf8)); put32(36 + dataBytes)
		d.append(contentsOf: Array("WAVE".utf8))
		d.append(contentsOf: Array("fmt ".utf8)); put32(16); put16(1); put16(1)
		put32(sampleRate); put32(sampleRate * 2); put16(2); put16(16)
		d.append(contentsOf: Array("data".utf8)); put32(dataBytes)
		samples.withUnsafeBytes { raw in
			for s in raw.bindMemory(to: Int16.self) { withUnsafeBytes(of: s.littleEndian) { d.append(contentsOf: $0) } }
		}
		try d.write(to: URL(fileURLWithPath: path))
	}
}

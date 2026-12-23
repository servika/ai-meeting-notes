// Experimental search by meaning: "budget cuts" finds the meeting where you "reduced
// marketing spend". A small embedding model, run by Ollama on this computer, turns
// passages of each note into vectors once; a search then embeds only the few words
// typed and compares. Nothing is generated, so it's quick and light.
//
// Same rules as the Windows app (SmartSearch.cs).

import CryptoKit
import Foundation

public enum SmartSearch {
	public static let model = "embeddinggemma:300m-qat-q4_0"
	public static let modelSize = "240 MB"
	/// The model's vectors can be cut short with little loss; this is a third of the full size.
	static let dimensions = 256
	/// Below this a passage has nothing to do with the query.
	static let minScore: Float = 0.33
	/// Weaker matches than this next to the best one are noise.
	static let maxGap: Float = 0.1

	static func queryInput(_ query: String) -> String { "task: search result | query: " + query }
	static func passageInput(title: String, _ passage: String) -> String { "title: \(title) | text: \(passage)" }

	/// Whether a query is worth searching by meaning: not a name lookup or a stray letter.
	public static func isUseful(_ query: String) -> Bool {
		let q = query.trimmingCharacters(in: .whitespacesAndNewlines)
		return q.count >= 3 && !q.contains("@")
	}

	/// The note as passages of about `size` characters, never across sections. Leaves
	/// out the properties, the audio section, timestamps and Markdown marks.
	public static func passages(_ content: String, size: Int = 1000) -> [String] {
		var lines = content.replacingOccurrences(of: "\r\n", with: "\n").components(separatedBy: "\n")
		if lines.first == "---", let end = lines.dropFirst().firstIndex(of: "---") { lines.removeSubrange(0...end) }
		var out: [String] = []
		var current = ""
		func flush() {
			if current.contains(where: \.isLetter) { out.append(current) }
			current = ""
		}
		for raw in lines {
			if raw == "## Audio" { break }
			if raw.hasPrefix("#") { flush(); continue }
			var line = raw.replacingOccurrences(of: #"^\s*(- )?\[\d+:\d\d(:\d\d)?\]\s*"#, with: "", options: .regularExpression)
				.replacingOccurrences(of: "**", with: "").trimmingCharacters(in: .whitespaces)
			if line.isEmpty || (line.hasPrefix("_(") && line.hasSuffix(")_")) { continue }
			while !line.isEmpty {
				if !current.isEmpty && current.count + line.count > size { flush() }
				var piece = line
				if line.count > size {
					let cut = line.prefix(size)
					piece = String(cut.lastIndex(of: " ").map { cut[..<$0] } ?? cut)
				}
				line = String(line.dropFirst(piece.count)).trimmingCharacters(in: .whitespaces)
				current += (current.isEmpty ? "" : "\n") + piece
			}
		}
		flush()
		return out
	}

	/// Vectors for `inputs` from Ollama. `keepAlive`: how long the model stays in memory after.
	public static func embed(_ inputs: [String], url: String, keepAlive: String) async throws -> [[Float]] {
		let base = url.trimmingCharacters(in: CharacterSet(charactersIn: "/ "))
		guard let u = URL(string: base + "/api/embed") else { throw SummaryError("bad Ollama URL: \(url)") }
		var req = URLRequest(url: u, timeoutInterval: 120)
		req.httpMethod = "POST"
		req.setValue("application/json", forHTTPHeaderField: "Content-Type")
		req.httpBody = try JSONSerialization.data(withJSONObject: [
			"model": model, "input": inputs, "dimensions": dimensions, "keep_alive": keepAlive,
		] as [String: Any])
		let data: Data, response: URLResponse
		do { (data, response) = try await URLSession.shared.data(for: req) }
		catch let e as URLError where e.code != .cancelled { throw SummaryError("Ollama isn't running") }
		let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any]
		let status = (response as? HTTPURLResponse)?.statusCode ?? 0
		if status == 404 { throw SummaryError("the search model isn't downloaded") }
		guard status == 200, let rows = obj?["embeddings"] as? [[NSNumber]], rows.count == inputs.count,
			rows.allSatisfy({ $0.count == dimensions })
		else { throw SummaryError("Ollama: \(obj?["error"] as? String ?? "HTTP \(status)")") }
		return rows.map { normalized($0.map(\.floatValue)) }
	}

	static func normalized(_ v: [Float]) -> [Float] {
		let length = v.reduce(0) { $0 + $1 * $1 }.squareRoot()
		return length > 0 ? v.map { $0 / length } : v
	}
}

/// The vectors of every note: in memory, and on disk so a note is only read by the
/// model once. Files are named by what was embedded, so renaming a folder or moving a
/// note costs nothing. It holds no text, and can be deleted at any time.
public actor SmartSearchIndex {
	public struct Note: Sendable {
		public let id: String, title: String, modified: Date
		public init(id: String, title: String, modified: Date) { self.id = id; self.title = title; self.modified = modified }
	}
	public struct Hit: Sendable, Equatable {
		public let id: String, passage: String, score: Float
	}
	public typealias Embed = @Sendable (_ inputs: [String], _ keepAlive: String) async throws -> [[Float]]

	private struct Entry { let title: String, modified: Date, file: String, vectors: [Float] }
	private let dir: URL
	private var entries: [String: Entry] = [:]
	private static let batch = 4

	public init(dir: URL) { self.dir = dir }

	/// Read new and changed notes. Goes a few passages at a time and rests as long as it
	/// worked, so the computer stays free; waits while `isBusy` (recording, processing).
	public func update(_ notes: [Note], embed: Embed, isBusy: @Sendable () async -> Bool = { false },
		progress: @Sendable (_ done: Int, _ total: Int) async -> Void = { _, _ in }) async throws {
		let ids = Set(notes.map(\.id))
		entries = entries.filter { ids.contains($0.key) }
		let todo = notes.filter { n in entries[n.id].map { $0.modified != n.modified || $0.title != n.title } ?? true }
		try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
		for (i, note) in todo.enumerated() {
			try Task.checkCancellation()
			guard let content = try? String(contentsOfFile: note.id, encoding: .utf8) else { continue }
			let inputs = SmartSearch.passages(content).map { SmartSearch.passageInput(title: note.title, $0) }
			let file = Self.fileName(inputs)
			var vectors = load(file)
			if vectors?.count != inputs.count * SmartSearch.dimensions {
				await progress(i, todo.count)
				var made: [Float] = []
				for start in stride(from: 0, to: inputs.count, by: Self.batch) {
					while await isBusy() { try await Task.sleep(for: .seconds(3)) }
					let began = Date()
					let part = Array(inputs[start..<min(start + Self.batch, inputs.count)])
					made += try await embed(part, "30s").flatMap { $0 }
					try await Task.sleep(for: .seconds(min(Date().timeIntervalSince(began), 5)))
				}
				made.withUnsafeBytes { try? Data($0).write(to: dir.appendingPathComponent(file), options: .atomic) }
				vectors = made
			}
			entries[note.id] = Entry(title: note.title, modified: note.modified, file: file, vectors: vectors ?? [])
		}
		if !notes.isEmpty { purge() }
	}

	/// Notes about `query`, best first, each with its most fitting passage.
	public func search(_ query: String, embed: Embed, limit: Int = 5) async throws -> [Hit] {
		guard !entries.isEmpty, let q = try await embed([SmartSearch.queryInput(query)], "1m").first else { return [] }
		var found: [(id: String, at: Int, score: Float)] = []
		for (id, e) in entries {
			var best: Float = -1, at = 0
			for n in 0..<(e.vectors.count / q.count) {
				var s: Float = 0
				for k in 0..<q.count { s += e.vectors[n * q.count + k] * q[k] }
				if s > best { best = s; at = n }
			}
			if best >= SmartSearch.minScore { found.append((id, at, best)) }
		}
		found.sort { $0.score > $1.score }
		guard let top = found.first?.score else { return [] }
		return found.prefix(limit).filter { $0.score >= top - SmartSearch.maxGap }.map { f in
			let passages = SmartSearch.passages((try? String(contentsOfFile: f.id, encoding: .utf8)) ?? "")
			return Hit(id: f.id, passage: f.at < passages.count ? passages[f.at] : "", score: f.score)
		}
	}

	private static func fileName(_ inputs: [String]) -> String {
		let text = SmartSearch.model + "\n" + inputs.joined(separator: "\u{0}")
		return SHA256.hash(data: Data(text.utf8)).map { String(format: "%02x", $0) }.joined() + ".vec"
	}

	private func load(_ file: String) -> [Float]? {
		guard let data = try? Data(contentsOf: dir.appendingPathComponent(file)), data.count % 4 == 0 else { return nil }
		return [Float](unsafeUninitializedCapacity: data.count / 4) { buffer, count in
			count = data.copyBytes(to: buffer) / 4
		}
	}

	/// Delete vectors of notes that are gone or have changed.
	private func purge() {
		let used = Set(entries.values.map(\.file))
		for f in (try? FileManager.default.contentsOfDirectory(at: dir, includingPropertiesForKeys: nil)) ?? []
		where f.pathExtension == "vec" && !used.contains(f.lastPathComponent) {
			try? FileManager.default.removeItem(at: f)
		}
	}
}

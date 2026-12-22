import Foundation

// MARK: participants (`people:` frontmatter)
//
// Who took part in a meeting, as the user listed them. Stored in the note's
// frontmatter as a YAML block list - the shape Obsidian's Properties editor itself
// writes, so editing the list there causes no churn:
//
//     people:
//       - Alice
//       - Bob
//
// Like `## My notes` it's the user's data, never generated: re-generating carries
// it across. The names also reach whisper (spelling) and the summary model.
// Byte-compatible with the Windows app (NoteFormat.cs) - see NOTE-FORMAT.md.
extension RecordingController {
	static let peopleKey = "people"

	/// The participants listed in a note's frontmatter (block or inline-flow list,
	/// or a single scalar). Empty when there's no `people:` key.
	static func people(in content: String) -> [String] { frontmatterList(peopleKey, in: content) }

	/// A list in the frontmatter, however it's written: block, inline or one value.
	static func frontmatterList(_ key: String, in content: String) -> [String] {
		let lines = content.components(separatedBy: "\n").map { $0.hasSuffix("\r") ? String($0.dropLast()) : $0 }
		guard let fm = frontmatterRange(lines),
			let i = (fm.lowerBound..<fm.upperBound).first(where: { lines[$0].hasPrefix("\(key):") })
		else { return [] }
		let rest = lines[i].dropFirst(key.count + 1).trimmingCharacters(in: .whitespaces)
		var names: [String] = []
		if rest.hasPrefix("[") && rest.hasSuffix("]") {
			names = splitFlowList(String(rest.dropFirst().dropLast()))
		} else if rest.isEmpty {
			var j = i + 1
			while j < fm.upperBound {
				let t = lines[j].trimmingCharacters(in: .whitespaces)
				guard t == "-" || t.hasPrefix("- ") else { break }
				names.append(unquote(String(t.dropFirst()).trimmingCharacters(in: .whitespaces)))
				j += 1
			}
		} else {
			names = [unquote(rest)]
		}
		return normalizedPeople(names)
	}

	/// A copy of `content` whose frontmatter lists `people` - replacing an existing
	/// `people:` entry in place, adding one at its canonical spot (before `model:` /
	/// `summary_model:` / `app_version:`) when missing, and removing it when the
	/// list is empty. The participants' tags follow; the rest is left byte-for-byte alone.
	static func noteWithPeople(_ content: String, _ people: [String]) -> String {
		let content = noteWithPersonTags(content, from: Self.people(in: content), to: people)
		var lines = content.components(separatedBy: "\n")
		guard let fm = frontmatterRange(lines) else { return content }
		let block = peopleFrontmatter(normalizedPeople(people))
			.components(separatedBy: "\n").filter { !$0.isEmpty }

		if let i = (fm.lowerBound..<fm.upperBound).first(where: { lines[$0].hasPrefix("\(peopleKey):") }) {
			var end = i + 1
			while end < fm.upperBound {
				let l = lines[end]
				guard l.hasPrefix(" ") || l.hasPrefix("\t") || l.hasPrefix("-") else { break }
				end += 1
			}
			lines.replaceSubrange(i..<end, with: block)
			return lines.joined(separator: "\n")
		}
		guard !block.isEmpty else { return content }
		let anchors = ["model:", "summary_model:", "app_version:"]
		let at = (fm.lowerBound..<fm.upperBound).first { i in anchors.contains { lines[i].hasPrefix($0) } } ?? fm.upperBound
		lines.insert(contentsOf: block, at: at)
		return lines.joined(separator: "\n")
	}

	/// The frontmatter lines for `people` ("" when empty), each ending in "\n".
	static func peopleFrontmatter(_ people: [String]) -> String {
		guard !people.isEmpty else { return "" }
		return "\(peopleKey):\n" + people.map { "  - \(yamlScalar($0))\n" }.joined()
	}

	/// Parse what the user typed (comma- or newline-separated) into names.
	static func parsePeopleInput(_ text: String) -> [String] {
		normalizedPeople(text.components(separatedBy: CharacterSet(charactersIn: ",;\n")))
	}

	/// Trimmed, non-empty, de-duplicated (case-insensitively), in the given order.
	static func normalizedPeople(_ names: [String]) -> [String] {
		var seen = Set<String>()
		return names.map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
			.filter { !$0.isEmpty && seen.insert($0.lowercased()).inserted }
	}

	/// Whisper's initial prompt: the vocabulary hint plus the participants' names,
	/// so names are spelled right in the transcript too.
	static func whisperHint(vocabulary: String, people: [String]) -> String {
		let v = vocabulary.trimmingCharacters(in: .whitespacesAndNewlines)
		let names = people.joined(separator: ", ")
		return [v, names].filter { !$0.isEmpty }.joined(separator: v.hasSuffix(".") ? " " : ". ")
	}

	/// The participants currently on disk for a meeting - re-read at write time,
	/// so a list edited while a run is going isn't overwritten by the finished note.
	func people(at url: URL) -> [String] {
		Self.people(in: (try? String(contentsOf: url, encoding: .utf8)) ?? "")
	}

	// MARK: YAML helpers

	/// Index range of the frontmatter body (between the opening and closing `---`).
	static func frontmatterRange(_ lines: [String]) -> Range<Int>? {
		guard lines.first?.trimmingCharacters(in: .whitespacesAndNewlines) == "---" else { return nil }
		guard let close = lines.indices.dropFirst().first(where: { lines[$0].trimmingCharacters(in: .whitespacesAndNewlines) == "---" })
		else { return nil }
		return 1..<close
	}

	/// A name as a YAML scalar - plain when that's unambiguous, double-quoted
	/// otherwise (commas, colons, brackets, a leading indicator, a bool/null word).
	static func yamlScalar(_ s: String) -> String {
		let special = CharacterSet(charactersIn: ":#,[]{}\"'\\&*!|>%@`")
		let reserved: Set<String> = ["true", "false", "yes", "no", "on", "off", "null", "~"]
		let needsQuotes = s.rangeOfCharacter(from: special) != nil
			|| s.hasPrefix("-") || s.hasPrefix("?")
			|| reserved.contains(s.lowercased())
			|| Double(s) != nil
		guard needsQuotes else { return s }
		return "\"" + s.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"") + "\""
	}

	private static func unquote(_ s: String) -> String {
		if s.count >= 2, s.hasPrefix("\""), s.hasSuffix("\"") {
			return String(s.dropFirst().dropLast())
				.replacingOccurrences(of: "\\\"", with: "\"").replacingOccurrences(of: "\\\\", with: "\\")
		}
		if s.count >= 2, s.hasPrefix("'"), s.hasSuffix("'") {
			return String(s.dropFirst().dropLast()).replacingOccurrences(of: "''", with: "'")
		}
		return s
	}

	/// Split the inside of a YAML flow list on commas outside quotes.
	private static func splitFlowList(_ s: String) -> [String] {
		var items: [String] = []
		var current = ""
		var quote: Character?
		var escaped = false
		for c in s {
			if let q = quote {
				current.append(c)
				if escaped { escaped = false } else if c == "\\" && q == "\"" { escaped = true } else if c == q { quote = nil }
			} else if c == "\"" || c == "'" {
				quote = c; current.append(c)
			} else if c == "," {
				items.append(unquote(current.trimmingCharacters(in: .whitespaces))); current = ""
			} else {
				current.append(c)
			}
		}
		items.append(unquote(current.trimmingCharacters(in: .whitespaces)))
		return items
	}
}

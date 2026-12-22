import Foundation

// MARK: participants as tags
//
// Each participant is also a nested tag, so notes can be found by person in Obsidian
// (search `tag:#person/Bob-Smith`, or the tag pane):
//
//     tags: [meeting, person/Alice, person/Bob-Smith]
//
// `people:` stays the source; the tags follow it. Tags the user added are kept.
// Byte-compatible with the Windows app (NoteFormat.Tags.cs) - see NOTE-FORMAT.md.
extension RecordingController {
	static let personTagPrefix = "person/"

	/// Tags for `people`. Tags can't hold spaces or punctuation: those become "-".
	static func personTags(_ people: [String]) -> [String] {
		normalizedPeople(people.compactMap { name in
			var s = ""
			for u in name.precomposedStringWithCanonicalMapping.unicodeScalars {
				if CharacterSet.alphanumerics.contains(u) || u == "_" {
					s.unicodeScalars.append(u)
				} else if !s.isEmpty && s.unicodeScalars.last != "-" {
					s += "-"
				}
			}
			if s.unicodeScalars.last == "-" { s.unicodeScalars.removeLast() }
			return s.isEmpty ? nil : personTagPrefix + s
		})
	}

	/// The tags the user added to a note: all but `meeting` and its participants'.
	static func ownTags(in content: String) -> [String] {
		let ours = Set((["meeting"] + personTags(people(in: content))).map { $0.lowercased() })
		return frontmatterList("tags", in: content).filter { !ours.contains($0.lowercased()) }
	}

	/// The user's tags currently on disk, to carry across a re-generate.
	func ownTags(at url: URL) -> [String] {
		Self.ownTags(in: (try? String(contentsOf: url, encoding: .utf8)) ?? "")
	}

	static func tagsFrontmatter(people: [String], own: [String]) -> String {
		"tags: [" + normalizedPeople(["meeting"] + own + personTags(people)).map(yamlScalar).joined(separator: ", ") + "]\n"
	}

	/// `content` with its person tags changed from `old` participants' to `new` ones'.
	/// Keeps every other tag and the list's style; a list we can't safely rewrite
	/// (comments, several lines in brackets) is left alone.
	static func noteWithPersonTags(_ content: String, from old: [String], to new: [String]) -> String {
		var lines = content.components(separatedBy: "\n")
		guard let fm = frontmatterRange(lines) else { return content }
		let wanted = personTags(new)
		let keep = Set(wanted.map { $0.lowercased() })
		let drop = Set(personTags(old).map { $0.lowercased() }).subtracting(keep)
		func flow(_ tags: [String]) -> String { "tags: [" + tags.map(yamlScalar).joined(separator: ", ") + "]" }

		guard let i = (fm.lowerBound..<fm.upperBound).first(where: { lines[$0].hasPrefix("tags:") }) else {
			guard !wanted.isEmpty else { return content }
			let type = (fm.lowerBound..<fm.upperBound).first { lines[$0].hasPrefix("type:") }
			let cr = lines[0].hasSuffix("\r") ? "\r" : ""
			lines.insert(flow(wanted) + cr, at: type.map { $0 + 1 } ?? fm.lowerBound)
			return lines.joined(separator: "\n")
		}

		var end = i + 1
		let rest = lines[i].dropFirst("tags:".count).trimmingCharacters(in: .whitespacesAndNewlines)
		if rest.isEmpty {
			while end < fm.upperBound {
				let t = lines[end].trimmingCharacters(in: .whitespacesAndNewlines)
				guard t == "-" || t.hasPrefix("- ") else { break }
				end += 1
			}
		}
		guard rest.hasPrefix("[") == rest.hasSuffix("]"), rest.hasPrefix("[") || !rest.contains(","),
			!lines[i..<end].contains(where: { $0.contains(" #") }) else { return content }

		let current = frontmatterList("tags", in: content)
		var tags = current.filter { !drop.contains($0.lowercased()) }
		let have = Set(tags.map { $0.lowercased() })
		tags += wanted.filter { !have.contains($0.lowercased()) }
		guard tags != current else { return content }

		let cr = lines[i].hasSuffix("\r") ? "\r" : ""
		var block: [String] = []
		if !tags.isEmpty {
			if rest.isEmpty && end > i + 1 {
				let indent = String(lines[i + 1].prefix { $0 == " " || $0 == "\t" })
				block = [lines[i]] + tags.map { "\(indent)- \(yamlScalar($0))\(cr)" }
			} else {
				block = [flow(tags) + cr]
			}
		}
		lines.replaceSubrange(i..<end, with: block)
		return lines.joined(separator: "\n")
	}
}

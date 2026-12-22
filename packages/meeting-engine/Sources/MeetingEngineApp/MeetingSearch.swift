import Foundation

/// The search box: every word must be found, in any order, in the title, folder,
/// participants, your tags or the note's text. `@ann` looks at participants only.
/// Same rules as the Windows app (MeetingSearch.cs).
enum MeetingSearch {
	/// What a note is searched by. Leaves out the other properties: with those in,
	/// words like "meeting" or "model" would match every note.
	static func text(title: String, folder: String, people: [String], content: String) -> String {
		var body = Substring(content)
		if content.hasPrefix("---"), let end = content.range(of: "\n---", range: content.index(content.startIndex, offsetBy: 3)..<content.endIndex) {
			body = content[end.upperBound...]
		}
		return ([title, folder] + people + RecordingController.ownTags(in: content) + [String(body)])
			.joined(separator: "\n").lowercased()
	}

	static func matches(_ query: String, _ meeting: Meeting) -> Bool {
		words(query).allSatisfy { word in
			word.hasPrefix("@")
				? word == "@" || meeting.people.contains { hasWord($0, startingWith: String(word.dropFirst())) }
				: meeting.searchHay.contains(word)
		}
	}

	/// Participants whose name is being typed ("bo", "@bo", "bob sm"), to offer as a filter.
	static func suggestions(_ query: String, in meetings: [Meeting], limit: Int = 5) -> [MeetingPeople.Person] {
		let typed = words(query)
		guard !typed.isEmpty else { return [] }
		return Array(MeetingPeople.all(in: meetings).filter { p in
			typed.allSatisfy { hasWord(p.name, startingWith: $0.hasPrefix("@") ? String($0.dropFirst()) : $0) }
		}.prefix(limit))
	}

	private static func words(_ query: String) -> [String] {
		query.lowercased().split(whereSeparator: \.isWhitespace).map(String.init)
	}

	private static func hasWord(_ name: String, startingWith start: String) -> Bool {
		start.isEmpty || words(name).contains { $0.hasPrefix(start) }
	}
}

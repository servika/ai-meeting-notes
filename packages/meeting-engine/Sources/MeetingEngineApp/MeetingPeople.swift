import Foundation

/// Finding meetings by who took part. Names are compared ignoring case, as they are
/// when a note's `people:` is saved. Same rules as the Windows app (MeetingPeople.cs).
enum MeetingPeople {
	struct Person: Hashable {
		let name: String
		let count: Int
	}

	/// Everyone listed in `meetings`, by name, with how many meetings they're in.
	/// A name spelled in different case is shown as in the first (newest) meeting.
	static func all(in meetings: [Meeting]) -> [Person] {
		var names: [String: String] = [:]
		var counts: [String: Int] = [:]
		for name in meetings.flatMap(\.people) {
			let key = name.lowercased()
			if names[key] == nil { names[key] = name }
			counts[key, default: 0] += 1
		}
		return names.map { Person(name: $1, count: counts[$0] ?? 0) }
			.sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
	}

	static func took(_ person: String, partIn meeting: Meeting) -> Bool {
		meeting.people.contains { $0.lowercased() == person.lowercased() }
	}
}

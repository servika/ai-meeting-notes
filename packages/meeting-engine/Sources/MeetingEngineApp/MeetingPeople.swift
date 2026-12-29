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

	/// The names to choose from when filling in participants. A name with a separator in
	/// it can't be typed in the comma-separated field either, so it isn't offered.
	static func choices(in meetings: [Meeting]) -> [String] {
		all(in: meetings).map(\.name).filter { !$0.contains(",") && !$0.contains(";") }
	}

	/// The participants field after `name` is picked from the list: added, or removed when
	/// it was there. A started name the pick completes ("Al" → Alice) is replaced.
	static func toggled(_ name: String, in typed: String, choices: [String]) -> String {
		let key = name.lowercased()
		var people = RecordingController.parsePeopleInput(typed)
		if people.contains(where: { $0.lowercased() == key }) {
			people.removeAll { $0.lowercased() == key }
		} else {
			if let last = people.last?.lowercased(), key.hasPrefix(last),
				!choices.contains(where: { $0.lowercased() == last }) {
				people.removeLast()
			}
			people.append(name)
		}
		return people.joined(separator: ", ")
	}

	static func took(_ person: String, partIn meeting: Meeting) -> Bool {
		meeting.people.contains { $0.lowercased() == person.lowercased() }
	}
}

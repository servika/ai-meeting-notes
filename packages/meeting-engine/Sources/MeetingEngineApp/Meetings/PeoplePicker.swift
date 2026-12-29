import SwiftUI

/// The list next to a participants field: everyone from the other meetings, to tick
/// instead of typing the names again.
struct PeoplePicker: View {
	@Binding var text: String
	let choices: [String]
	var onPick: () -> Void = {}

	var body: some View {
		let listed = Set(RecordingController.parsePeopleInput(text).map { $0.lowercased() })
		Menu {
			ForEach(choices, id: \.self) { name in
				Toggle(name, isOn: Binding(
					get: { listed.contains(name.lowercased()) },
					set: { _ in
						text = MeetingPeople.toggled(name, in: text, choices: choices)
						onPick()
					}))
			}
		} label: {
			Image(systemName: "chevron.down")
		}
		.menuStyle(.borderlessButton)
		.menuIndicator(.hidden)
		.fixedSize()
		.disabled(choices.isEmpty)
		.help(choices.isEmpty ? "People you add to meetings will be listed here" : "Choose from people in your other meetings")
		.accessibilityLabel("Choose participants")
	}
}

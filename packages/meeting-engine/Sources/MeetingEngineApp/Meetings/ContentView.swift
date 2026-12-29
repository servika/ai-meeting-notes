import SwiftUI
import AppKit
import MeetingEngineCore

struct ContentView: View {
	@EnvironmentObject var settings: AppSettings
	@EnvironmentObject var store: MeetingStore
	@EnvironmentObject var controller: RecordingController
	@EnvironmentObject var updates: UpdateChecker
	@EnvironmentObject var smart: SmartSearchController
	@State private var selection: Meeting.ID?
	@State private var query = ""
	@AppStorage("meetingsAsFolders") private var asFolders = false
	@State private var namingFolder: FolderNaming?

	/// Show only meetings this person took part in.
	@State private var personFilter: String?

	/// The filter, unless nobody is listed under that name any more.
	private var person: String? {
		personFilter.flatMap { p in store.meetings.contains { MeetingPeople.took(p, partIn: $0) } ? p : nil }
	}
	private var isFiltering: Bool { !query.isEmpty || person != nil }

	private var filteredMeetings: [Meeting] {
		let person = person
		return store.meetings.filter { m in
			MeetingSearch.matches(query, m) && (person.map { MeetingPeople.took($0, partIn: m) } ?? true)
		}
	}

	/// Found by meaning only, so not in the list above them.
	private var relatedMeetings: [(meeting: Meeting, passage: String)] {
		let listed = Set(filteredMeetings.map(\.id))
		let person = person
		return smart.hits.compactMap { hit in
			guard !listed.contains(hit.id), let m = store.meetings.first(where: { $0.id == hit.id }),
				person.map({ MeetingPeople.took($0, partIn: m) }) ?? true else { return nil }
			return (m, hit.passage)
		}
	}

	private func updateSmartSearch() {
		smart.update(enabled: settings.isEnabled(.smartSearch), url: settings.ollamaURL, meetings: store.meetings)
	}

	var body: some View {
		VStack(spacing: 0) {
			updateBanner
			NavigationSplitView {
			VStack(spacing: 0) {
				HStack(spacing: 8) {
					Picker("View", selection: $asFolders) {
						Label("List", systemImage: "list.bullet").tag(false)
						Label("Folders", systemImage: "folder").tag(true)
					}
					.pickerStyle(.segmented).labelsHidden()
					peopleMenu
					Button { namingFolder = .create(parent: "", moving: nil) } label: { Image(systemName: "folder.badge.plus") }
						.buttonStyle(.borderless)
						.help("New folder")
						.disabled(settings.meetingsDirURL == nil)
				}
				.padding(.horizontal, 12).padding(.vertical, 6)
				if let person { personFilterBar(person) }
				ForEach(MeetingSearch.suggestions(query, in: store.meetings).filter { $0.name.lowercased() != person?.lowercased() }, id: \.name) {
					suggestion($0)
				}

				List(selection: $selection) {
					if asFolders {
						FolderTree(
							node: .tree(folders: isFiltering ? [] : store.folders, meetings: filteredMeetings),
							// A search or filter shows every match, whatever is collapsed.
							expandAll: isFiltering,
							onDrop: { ids, folder in
								for m in store.meetings where ids.contains(m.id) { move(m, to: folder) }
							},
							onNewFolder: { namingFolder = .create(parent: $0, moving: nil) },
							onRename: { namingFolder = .rename($0) },
							onDelete: { store.deleteEmptyFolder($0) },
							canRename: { !isActive(inside: $0) },
							row: { row($0) })
					} else {
						ForEach(filteredMeetings) { row($0, showsFolder: true) }
					}
					relatedSection
				}
				.listStyle(.sidebar)
				.searchable(text: $query, placement: .sidebar, prompt: "Search, or @name for participants")
				.overlay {
					if isFiltering && filteredMeetings.isEmpty && relatedMeetings.isEmpty && !smart.isSearching {
						ContentUnavailableView("No meetings found", systemImage: "magnifyingglass")
					}
				}

				Divider()
				RecordPanel().environmentObject(controller).padding(14)
			}
			.navigationSplitViewColumnWidth(min: 250, ideal: 290)
		} detail: {
			if let id = selection, let meeting = store.meetings.first(where: { $0.id == id }) {
				// Only show processing state on the meeting actually being processed,
				// not whichever one happens to be selected.
				let isProcessingThis = controller.busy && controller.activeID == meeting.id
				MeetingDetail(
					meeting: meeting,
					content: store.content(of: meeting),
					busy: isProcessingThis,
					progress: controller.progress,
					status: controller.status,
					eta: controller.remaining,
					folders: store.folders,
					canMove: controller.activeID != meeting.id,
					onMove: { move(meeting, to: $0) },
					onMoveToNewFolder: { namingFolder = .create(parent: "", moving: meeting) },
					onRename: { newName in
						if let renamed = store.rename(meeting, to: newName) {
							selection = renamed.id
							// If we renamed the note of the in-progress/processing recording,
							// keep the controller pointed at it so finalize writes there
							// instead of creating a duplicate.
							if controller.activeID == meeting.id { controller.activeID = renamed.id }
						}
					},
					onRegenerate: { count in controller.regenerate(meeting, speakerCount: count) },
					onCompress: { controller.compressAudio(meeting) },
					onDelete: { store.delete(meeting); selection = nil },
					onCancel: { controller.cancelProcessing() },
					onSaveNotes: { notes in store.savePersonalNotes(notes, for: meeting) },
					peopleChoices: MeetingPeople.choices(in: store.meetings),
					onSavePeople: { people in store.savePeople(people, for: meeting) },
					onShowPerson: { personFilter = $0 })
			} else if settings.meetingsDirURL == nil {
				// First run: guide the user to set up before anything else.
				ContentUnavailableView {
					Label("Welcome to AI Meeting Notes", systemImage: "waveform")
				} description: {
					Text("To get started, choose a folder where your meeting notes will be saved. Then pick a transcription model, and you're ready to record.")
				} actions: {
					SettingsLink { Text("Open Settings to set up") }
						.buttonStyle(.borderedProminent)
				}
			} else {
				ContentUnavailableView("No meeting selected", systemImage: "waveform",
					description: Text("Record a meeting, or pick one from the list."))
			}
		}
		.tint(brand)
		.onAppear {
			smart.isBusy = { [weak controller] in controller.map { $0.isRecording || $0.busy } ?? false }
			store.reload(folder: settings.meetingsDirURL)
			updateSmartSearch()
		}
		.onChange(of: store.meetings) { updateSmartSearch() }
		.onChange(of: settings.isEnabled(.smartSearch)) { updateSmartSearch() }
		.onChange(of: query) { smart.search(query) }
		.onChange(of: controller.activeID) {
			guard let id = controller.activeID else { return }
			// Don't leave a new recording hidden behind the filter.
			if let person, let m = store.meetings.first(where: { $0.id == id }), !MeetingPeople.took(person, partIn: m) {
				personFilter = nil
			}
			selection = id
		}
		.modifier(FolderNamingAlert(naming: $namingFolder, onDone: nameFolder))
		}
	}

	private func row(_ meeting: Meeting, showsFolder: Bool = false) -> some View {
		MeetingRow(meeting: meeting, showsFolder: showsFolder)
			.tag(meeting.id)
			.contextMenu {
				Menu("Move to") {
					MoveMenuItems(folders: store.folders, current: meeting.folder,
						onMove: { move(meeting, to: $0) },
						onNewFolder: { namingFolder = .create(parent: "", moving: meeting) })
				}
				.disabled(controller.activeID == meeting.id)
				Divider()
				Button("Delete", role: .destructive) {
					store.delete(meeting)
					if selection == meeting.id { selection = nil }
				}
			}
	}

	// MARK: search by meaning (experimental)

	@ViewBuilder private var relatedSection: some View {
		if settings.isEnabled(.smartSearch), SmartSearch.isUseful(query) {
			if !relatedMeetings.isEmpty {
				Section("Related by meaning") {
					ForEach(relatedMeetings, id: \.meeting.id) { found in
						VStack(alignment: .leading, spacing: 2) {
							row(found.meeting, showsFolder: true)
							Text(found.passage.replacingOccurrences(of: "\n", with: " "))
								.font(.caption).foregroundStyle(.secondary).lineLimit(2)
						}
						.tag(found.meeting.id)
					}
				}
			} else if smart.isSearching {
				Text("Searching by meaning…").font(.caption).foregroundStyle(.secondary)
			}
			if let problem = smart.problem {
				Text("Smart search is unavailable: \(problem).").font(.caption).foregroundStyle(.orange)
			}
		}
	}

	// MARK: participants

	private var peopleMenu: some View {
		Menu {
			Picker("Participant", selection: $personFilter) {
				Text("Everyone").tag(String?.none)
				ForEach(MeetingPeople.all(in: store.meetings), id: \.name) { p in
					Text("\(p.name) (\(p.count))").tag(String?.some(p.name))
				}
			}
			.pickerStyle(.inline).labelsHidden()
		} label: {
			Image(systemName: person == nil ? "person.2" : "person.2.fill")
		}
		.menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize()
		.help("Show meetings with a participant")
		.disabled(!store.meetings.contains { !$0.people.isEmpty })
	}

	private func personFilterBar(_ person: String) -> some View {
		HStack(spacing: 6) {
			Label("With \(person)", systemImage: "person.fill").lineLimit(1)
			Spacer(minLength: 4)
			Button { personFilter = nil } label: { Image(systemName: "xmark.circle.fill") }
				.buttonStyle(.borderless).help("Show all meetings")
		}
		.font(.callout)
		.padding(.horizontal, 10).padding(.vertical, 5)
		.background(RoundedRectangle(cornerRadius: 8).fill(brand.opacity(0.15)))
		.padding(.horizontal, 12).padding(.bottom, 6)
	}

	/// A participant whose name is being typed in the search box.
	private func suggestion(_ p: MeetingPeople.Person) -> some View {
		Button { personFilter = p.name; query = "" } label: {
			HStack(spacing: 6) {
				Image(systemName: "person").foregroundStyle(brand)
				Text(p.name).lineLimit(1)
				Spacer(minLength: 4)
				Text("\(p.count)").foregroundStyle(.secondary)
			}
			.contentShape(Rectangle())
		}
		.buttonStyle(.plain).font(.callout)
		.help("Show meetings with \(p.name)")
		.padding(.horizontal, 22).padding(.vertical, 4)
	}

	// MARK: folders

	/// The meeting being recorded or processed stays put until it's done: the
	/// controller is writing to that file.
	private func move(_ meeting: Meeting, to folder: String) {
		guard controller.activeID != meeting.id else { return }
		let wasSelected = selection == meeting.id
		if let moved = store.move(meeting, to: folder), wasSelected { selection = moved.id }
	}

	private func isActive(inside folder: String) -> Bool {
		guard let id = controller.activeID, let m = store.meetings.first(where: { $0.id == id }) else { return false }
		return m.folder == folder || m.folder.hasPrefix(folder + "/")
	}

	/// Returns false when the name can't be used.
	private func nameFolder(_ naming: FolderNaming, _ name: String) -> Bool {
		switch naming {
		case let .create(parent, meeting):
			guard let folder = store.createFolder(name, in: parent) else { return false }
			if let meeting { move(meeting, to: folder) } else { asFolders = true }
			return true
		case let .rename(folder):
			guard !isActive(inside: folder), let root = store.root else { return false }
			let old = root.appendingPathComponent(folder).path + "/"
			guard let renamed = store.renameFolder(folder, to: name) else { return false }
			if let id = selection, id.hasPrefix(old) {
				selection = root.appendingPathComponent(renamed).path + "/" + id.dropFirst(old.count)
			}
			return true
		}
	}

	/// A slim "update available" bar at the top of the window. Empty (no space)
	/// when the app is current or the user dismissed the notice.
	@ViewBuilder private var updateBanner: some View {
		if updates.updateAvailable, let v = updates.latestVersion {
			HStack(spacing: 10) {
				Image(systemName: "arrow.down.circle.fill").foregroundStyle(brand)
				Text("Version \(v) is available.").font(.callout)
				Spacer()
				if let url = updates.releaseURL {
					Link("Download", destination: url)
						.buttonStyle(.borderedProminent).controlSize(.small)
				}
				Button { updates.dismiss() } label: { Image(systemName: "xmark") }
					.buttonStyle(.borderless).controlSize(.small)
					.help("Dismiss until the next version")
			}
			.padding(.horizontal, 14).padding(.vertical, 8)
			.background(.bar)
		}
	}
}

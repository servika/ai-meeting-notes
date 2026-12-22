import SwiftUI

/// The meetings list as a tree of folders (rows for a `List`).
struct FolderTree<Row: View>: View {
	let node: FolderNode
	let expandAll: Bool
	let onDrop: ([String], String) -> Void
	let onNewFolder: (String) -> Void
	let onRename: (String) -> Void
	let onDelete: (String) -> Void
	let canRename: (String) -> Bool
	@ViewBuilder let row: (Meeting) -> Row
	/// Collapsed folders, one per line: new folders start open.
	@AppStorage("collapsedFolders") private var collapsed = ""

	var body: some View {
		ForEach(node.folders) { folder in
			DisclosureGroup(isExpanded: expansion(of: folder.path)) {
				FolderTree(node: folder, expandAll: expandAll, onDrop: onDrop, onNewFolder: onNewFolder,
					onRename: onRename, onDelete: onDelete, canRename: canRename, row: row)
			} label: {
				HStack {
					Label(folder.name, systemImage: "folder").lineLimit(1)
					Spacer(minLength: 0)
					Text("\(folder.count)").font(.caption).foregroundStyle(.secondary)
				}
				.contentShape(Rectangle())
				.dropDestination(for: String.self) { ids, _ in onDrop(ids, folder.path); return true }
				.contextMenu {
					Button("New Folder Inside…") { onNewFolder(folder.path) }
					Button("Rename…") { onRename(folder.path) }.disabled(!canRename(folder.path))
					Divider()
					Button("Delete Empty Folder", role: .destructive) { onDelete(folder.path) }
						.disabled(folder.count > 0 || !folder.folders.isEmpty)
				}
			}
		}
		ForEach(node.meetings) { row($0).draggable($0.id) }
	}

	private func expansion(of path: String) -> Binding<Bool> {
		Binding(
			get: { expandAll || !collapsed.split(separator: "\n").contains(Substring(path)) },
			set: { open in
				var all = Set(collapsed.split(separator: "\n").map(String.init))
				if open { all.remove(path) } else { all.insert(path) }
				collapsed = all.sorted().joined(separator: "\n")
			})
	}
}

/// "Move to" choices, shared by the row's context menu and the meeting's header.
struct MoveMenuItems: View {
	let folders: [String]
	let current: String
	let onMove: (String) -> Void
	let onNewFolder: () -> Void

	var body: some View {
		Button("No folder") { onMove("") }.disabled(current.isEmpty)
		if !folders.isEmpty { Divider() }
		ForEach(folders, id: \.self) { folder in
			Button(folder.replacingOccurrences(of: "/", with: " › ")) { onMove(folder) }.disabled(folder == current)
		}
		Divider()
		Button("New Folder…", action: onNewFolder)
	}
}

/// What a folder name is being asked for.
enum FolderNaming {
	/// A new folder; `moving` goes into it right away.
	case create(parent: String, moving: Meeting?)
	case rename(String)
}

struct FolderNamingAlert: ViewModifier {
	@Binding var naming: FolderNaming?
	let onDone: (FolderNaming, String) -> Bool
	@State private var name = ""
	@State private var failed = false

	func body(content: Content) -> some View {
		content
			.onChange(of: naming != nil) {
				if case let .rename(folder) = naming { name = MeetingFolders.name(of: folder) } else if naming != nil { name = "" }
			}
			.alert(title, isPresented: Binding(get: { naming != nil }, set: { if !$0 { naming = nil } }), presenting: naming) { what in
				TextField("Name", text: $name)
				Button("Cancel", role: .cancel) {}
				Button("OK") { failed = !onDone(what, name) }
			}
			.alert("That name can't be used", isPresented: $failed) {
				Button("OK") {}
			} message: {
				Text("Pick a name that isn't empty and isn't already used in the same place.")
			}
	}

	private var title: String {
		if case .rename = naming { return "Rename folder" }
		return "New folder"
	}
}

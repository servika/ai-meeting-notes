import Foundation
import MeetingEngineCore

/// Runs the experimental search by meaning for the UI: keeps the index up to date in
/// the background and looks up what's typed once typing pauses.
@MainActor final class SmartSearchController: ObservableObject {
	/// Meetings about the current query, best first.
	@Published private(set) var hits: [SmartSearchIndex.Hit] = []
	@Published private(set) var isSearching = false
	/// "Reading meetings: 3 of 40", or "" when up to date.
	@Published private(set) var progress = ""
	/// Why it can't work right now.
	@Published private(set) var problem: String?

	/// True while the computer has better things to do (recording, processing).
	var isBusy: () -> Bool = { false }

	private let index: SmartSearchIndex
	private var enabled = false
	private var url = ""
	private var notes: [SmartSearchIndex.Note] = []
	private var indexing: Task<Void, Never>?
	private var needsUpdate = false
	private var searching: Task<Void, Never>?

	nonisolated static var defaultFolder: URL {
		FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
			.appendingPathComponent("AI Meeting Notes/search-index")
	}

	init(folder: URL = SmartSearchController.defaultFolder) { index = SmartSearchIndex(dir: folder) }

	/// Call when the meetings or the settings change. Cheap when there's nothing new.
	func update(enabled: Bool, url: String, meetings: [Meeting]) {
		self.enabled = enabled
		self.url = url
		notes = meetings.map { .init(id: $0.id, title: $0.title, modified: $0.modified) }
		guard enabled else {
			indexing?.cancel(); searching?.cancel()
			hits = []; isSearching = false; progress = ""; problem = nil
			return
		}
		startIndexing()
	}

	private func startIndexing() {
		needsUpdate = true
		// A run in progress picks the change up when it's done: restarting it on every
		// saved note could keep a long meeting from ever being finished.
		guard indexing == nil else { return }
		indexing = Task {
			while needsUpdate && !Task.isCancelled {
				needsUpdate = false
				let url = url
				do {
					try await index.update(notes,
						embed: { try await SmartSearch.embed($0, url: url, keepAlive: $1) },
						isBusy: { [weak self] in await self?.isBusy() ?? false },
						progress: { [weak self] done, total in await self?.show(done, total) })
					problem = nil
				} catch is CancellationError {
				} catch {
					if !Task.isCancelled { problem = "\(error)" }
				}
				progress = ""
			}
			indexing = nil
			// Switched off and on again while this was winding down.
			if needsUpdate && enabled { startIndexing() }
		}
	}

	private func show(_ done: Int, _ total: Int) {
		if enabled { progress = "Reading meetings: \(done + 1) of \(total)" }
	}

	func search(_ query: String) {
		searching?.cancel()
		hits = []
		isSearching = false
		guard enabled, SmartSearch.isUseful(query) else { return }
		isSearching = true
		let url = url
		searching = Task {
			do {
				try await Task.sleep(for: .milliseconds(500))
				let found = try await index.search(query) { try await SmartSearch.embed($0, url: url, keepAlive: $1) }
				try Task.checkCancellation()
				hits = found
				// Ollama is back: finish reading the notes.
				if problem != nil { problem = nil; startIndexing() }
			} catch {
				if Task.isCancelled { return }
				problem = "\(error)"
			}
			isSearching = false
		}
	}
}

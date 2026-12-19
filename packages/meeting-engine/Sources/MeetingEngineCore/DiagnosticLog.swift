import Foundation

/// Opt-in troubleshooting log, off by default: nothing lands on disk until the
/// user turns it on in Settings. Records devices, capture losses, pipeline stages
/// and errors - never audio, transcripts or note contents.
///
/// Best-effort throughout (a logging failure must never take down a recording),
/// and bounded: at `maxBytes` the file rotates into a single `.1` backup.
/// Same shape as the Windows app's DiagnosticLog.
public enum DiagnosticLog {
	static var maxBytes = 2 * 1024 * 1024
	private static let queue = DispatchQueue(label: "com.servika.meeting-engine.log")
	private static var enabled = false
	private static var folderOverride: URL?

	public static var folder: URL {
		folderOverride ?? FileManager.default.homeDirectoryForCurrentUser
			.appendingPathComponent("Library/Logs/AI Meeting Notes", isDirectory: true)
	}

	public static var fileURL: URL { folder.appendingPathComponent("meeting-notes.log") }
	private static var backupURL: URL { folder.appendingPathComponent("meeting-notes.log.1") }

	/// Redirect the log elsewhere (tests); nil restores the default folder.
	static func useFolder(_ url: URL?) { queue.sync { folderOverride = url } }

	/// Turn logging on or off. Each switch-on starts a self-describing block, so a
	/// log sent over says which build and which macOS produced it.
	public static func setEnabled(_ on: Bool, appVersion: String) {
		let wasOn = queue.sync { () -> Bool in defer { enabled = on }; return enabled }
		if on, !wasOn {
			write("=== AI Meeting Notes v\(appVersion) | macOS \(ProcessInfo.processInfo.operatingSystemVersionString) | log started ===")
		}
	}

	/// Append one timestamped line. Does nothing when logging is off.
	public static func write(_ message: String) {
		let now = Date()
		queue.async {
			guard enabled else { return }
			let fm = FileManager.default
			try? fm.createDirectory(at: folder, withIntermediateDirectories: true)
			let size = (try? fm.attributesOfItem(atPath: fileURL.path)[.size] as? Int) ?? 0
			if size >= maxBytes {
				try? fm.removeItem(at: backupURL)
				try? fm.moveItem(at: fileURL, to: backupURL)
			}
			let f = DateFormatter()
			f.locale = Locale(identifier: "en_US_POSIX")
			f.dateFormat = "yyyy-MM-dd HH:mm:ss.SSS"
			let line = Data("\(f.string(from: now))  \(message)\n".utf8)
			if let h = try? FileHandle(forWritingTo: fileURL) {
				defer { try? h.close() }
				_ = try? h.seekToEnd()
				try? h.write(contentsOf: line)
			} else {
				try? line.write(to: fileURL)
			}
		}
	}

	/// Delete the log and its backup.
	public static func clear() {
		queue.sync {
			try? FileManager.default.removeItem(at: fileURL)
			try? FileManager.default.removeItem(at: backupURL)
		}
	}

	/// Wait for pending lines to reach the disk (tests).
	static func flush() { queue.sync {} }
}

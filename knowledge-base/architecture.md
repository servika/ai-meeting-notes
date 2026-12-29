# Architecture

**Answers:** how is the code organized, and which file does what (macOS ↔ Windows)?

_Last verified: 2026-12-29 (commit `ed12ae6`). If a path here disagrees with the
tree, trust the tree over this doc - and fix the doc in the same change._

## Pipeline (both apps)

```
record (mic + system, two tracks) → transcribe (whisper.cpp) → merge (You/Them)
  → summarize (Ollama local  OR  Claude API; map-reduce for long meetings)
  → write Markdown note into the vault → (optional) compress/delete audio
```

- **Two audio tracks**: the user's mic ("You") and system audio ("Them"), captured
  separately and merged by timestamp in the transcript.
- **Zero-setup system audio**: macOS uses Core Audio process taps; Windows uses
  WASAPI loopback (`WasapiLoopbackCapture`) + `WasapiCapture`. No virtual device.
- **Summary engines**: local **Ollama** (default) or the **Claude API**. Long
  transcripts (over 90k chars) are cut into 60k-char chunks and map-reduced.
- **Note format**: see [`../NOTE-FORMAT.md`](../NOTE-FORMAT.md). YAML frontmatter
  (`type: meeting`, `tags: [meeting]`, `duration:`, `speakers:`, `audio:` …) + a
  summary body + audio embeds the app hides in-app.

## macOS app - `packages/meeting-engine`

Swift Package (`Package.swift`), SwiftUI. Two main modules, plus `meeting-engine`, a small
command-line tool for working on capture:

- **`MeetingEngineCore`** - engine logic: `Recorder`, `MicTrack`, `Transcriber`,
  `ParakeetTranscriber` (experimental), `Summarizer`, `Diarizer`, `SmartSearch`,
  `DiagnosticLog`, `CoreAudioHelpers`, `Cancellation`.
- **`MeetingEngineApp`** - the app/UI. Notable files:
  - `RecordingController.swift` (+ `+Trim`, `+AudioRetention`, `+Estimate`, `+Import`,
    `+People`, `+Tags` extensions)
    - orchestrates the pipeline and app state (`busy`, `activeID`, etc.).
  - `MeetingStore.swift` - reads/writes notes in the vault. `MeetingFolders`,
    `MeetingPeople`, `MeetingSearch`, `SmartSearchController` - folders, participants, search.
  - `AppSettings.swift`, `Settings/` - settings UI + persistence (UserDefaults).
  - `Meetings/` - the meeting list/detail UI, incl. `TrimAudioWindow.swift` +
    `TrimWaveform.swift` (loudness-strip trim, start and end).
  - `SummaryPrompts.swift` - summary prompts.
  - `FeatureFlags.swift` - experimental-feature gating (`FeatureFlag` +
    `experimentalMode`, off by default).
  - `ModelDownloader.swift`, `UpdateChecker.swift`, `MeetingDetector.swift`,
    `CalendarMonitor.swift`, `NotificationManager.swift`.
  - Diarization: sherpa-onnx, experimental toggle (see ROADMAP/CHANGELOG).

`vendor/` holds the bundled binaries: `whisper-cli` (whisper.cpp, built by
`scripts/build-whisper.sh`), the Silero VAD model, and the optional Parakeet tools
(`scripts/build-parakeet.sh`; our `parakeet-json` source is in `native/`).

## Windows app - `packages/meeting-notes-windows`

.NET 8, three app projects (`MeetingNotes.sln`):

- **`MeetingNotes.Core`** - **pure, portable logic; builds & unit-tests on any OS**
  (no Windows deps). Port of `MeetingEngineCore`. Files: `MeetingPipeline`,
  `Transcriber`, `WhisperTranscriber`, `Summarizer`, `OllamaClient`, `MeetingStore`,
  `NoteFormat`, `AppSettings`, `AudioTrimmer`, `AudioRetention`, `AudioImport`,
  `MeetingFolders`, `MeetingPeople`, `MeetingSearch`, `SmartSearch`, `ModelDownloader`,
  `ModelAdvice`, `SpeedTest`, `UpdateChecker`, `SummaryPrompts`, `DiagnosticLog`, `BuildInfo`.
- **`MeetingNotes.Audio`** - NAudio: WASAPI capture (`MeetingRecorder`), playback
  (`AudioPlayer`), waveform/loudness (`Waveform`), compression
  (`AudioCompressor`), import (`AudioImporter`), call detection (`MeetingDetector`). Targets `net8.0-windows`.
- **`MeetingNotes.App`** - WPF UI using the **WPF-UI** ("lepo.co/wpfui") Fluent
  toolkit. `MainWindow.xaml(.cs)` is the bulk of the UI, split into `MainWindow.*.cs`
  partials (`Settings`, `Meetings`, `Folders`, `People`, `SmartSearch`,
  `SpeedTest`, `Shell`). Trim UI:
  `TrimWindow.xaml(.cs)` + `WaveformTrimControl.cs` (start and end handles). Targets `net8.0-windows`.

Settings are one page for everyday choices with the rest under **Advanced** (0.19.0).
The app always uses Ollama on this PC (`OllamaClient.LocalUrl`) and its own bundled
`whisper-cli.exe`; neither is a setting.

Two whisper builds ship in `vendor/`: the processor one, and `gpu/whisper-cli.exe` (Vulkan,
built by `scripts/build-whisper-gpu.ps1` with a patch that prefers a dedicated card). With
`AppSettings.UseGpu` on, `WhisperTranscriber` tries the GPU build first and falls back to the
processor on any failure or empty text. Wrong but sensible-looking words can't be caught that
way, so the switch stays disabled until `SpeedTest` (**Test this PC**) saw the card read its
clip correctly (`AppSettings.GpuVerified`). `SpeedTest` times both builds and recommends models.

Tests (`tests/`): `Core.Tests` and `Integration.Tests` run on any OS; `Audio.Tests` and
`UI.Tests` run on Windows only.

## macOS ↔ Windows parity map

| Concern | macOS (Swift) | Windows (C#) |
|---|---|---|
| Pipeline orchestration | `RecordingController` | `MeetingPipeline` + `MainWindow` |
| Transcription | `Transcriber` / whisper-cli | `Transcriber` + `WhisperTranscriber` |
| Summarization | `Summarizer` | `Summarizer` |
| Note storage / format | `MeetingStore` | `MeetingStore` + `NoteFormat` |
| Trim | `RecordingController+Trim` + `TrimAudioWindow` | `AudioTrimmer` + `TrimWindow` |
| Waveform | `TrimWaveform` | `Waveform` + `WaveformTrimControl` |
| Settings persistence | `AppSettings` (UserDefaults) | `AppSettings` (`settings.json`) + `MainWindow.Settings` |
| Model download | `ModelDownloader` | `ModelDownloader` |
| Update check | `UpdateChecker` | `UpdateChecker` |
| Prompts | `SummaryPrompts` | `SummaryPrompts` |
| Smart search (experimental) | `SmartSearch` + `SmartSearchController` | `SmartSearch` + `MainWindow.SmartSearch` |
| Recognize speakers (experimental) | `Diarizer` (sherpa-onnx CLI) | `SpeakerRecognizer` starts the app itself with `--voice-worker` (`MeetingNotes.Voice`, sherpa-onnx library); `SpeakerVoices` joins and matches voices |
| Name speakers, remember voices | not ported | `SpeakerLabels`, `VoiceStore` (`voices.dat`, DPAPI), `SpeakerSuggestions` (a match is only suggested, the user confirms). Prints of unnamed people are never stored |
| Parakeet (experimental) | `ParakeetTranscriber` | not ported |

**Windows user data lives outside the install dir** - `%APPDATA%\MeetingNotes\`
holds `settings.json`, downloaded whisper models, logs, and update-check state; the notes
vault is wherever the user chose. (This is why the installer can uninstall/upgrade
freely without losing config - see `scripts/installer.iss`.)

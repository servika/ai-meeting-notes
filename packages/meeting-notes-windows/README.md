# AI Meeting Notes - Windows

Native Windows port of [AI Meeting Notes](../../README.md). Records a meeting
(system audio + your mic, no virtual device), transcribes it locally with
whisper.cpp, and summarizes it into a Markdown note in your Obsidian vault.

Status: **in development** (MVP). See [../../WINDOWS-PLAN.md](../../WINDOWS-PLAN.md).

## Layout

| Project | Target | Builds on |
|---|---|---|
| `src/MeetingNotes.Core` | `net8.0` | any OS (incl. macOS dev box) |
| `src/MeetingNotes.Audio` | `net8.0-windows` | Windows only (CI / your PC) |
| `src/MeetingNotes.App` | WPF, `net8.0-windows` | runs on Windows; compiles anywhere with `-p:EnableWindowsTargeting=true` |
| `tests/MeetingNotes.Core.Tests` | `net8.0` | any OS |

`Core` is pure portable logic (transcription orchestration, Ollama/Claude
summarization, note storage, settings) and is unit-tested cross-platform. The
Windows-only projects build on the `windows-latest` GitHub Actions runner.

## Build & test

```bash
# Portable Core (works on macOS/Linux/Windows)
dotnet build src/MeetingNotes.Core/MeetingNotes.Core.csproj
dotnet test  tests/MeetingNotes.Core.Tests/MeetingNotes.Core.Tests.csproj

# Full solution (Windows only - needs the net8.0-windows targeting pack)
dotnet build MeetingNotes.sln
```

Requires the .NET 8 SDK.

## Whisper setup

The app needs `whisper-cli.exe` and a ggml model (`.bin`):

- **Model** - click **Download** in Settings (the recommended one is preselected); it lands in
  `%APPDATA%/MeetingNotes/models/`. Or use an existing `.bin` (Settings → Advanced).
- **whisper-cli.exe** - bundle it once with `pwsh ./scripts/setup-whisper.ps1`
  (downloads the latest whisper.cpp Windows binary into `src/MeetingNotes.App/vendor/`,
  copied next to the app on build and auto-resolved).
- **Graphics card build (optional)** - `pwsh ./scripts/build-whisper-gpu.ps1` compiles the
  same whisper.cpp version with Vulkan into `vendor/gpu/` (needs Visual Studio's C++ tools;
  installs the Vulkan SDK). Used when **Transcribe on the graphics card** is on; any failure
  falls back to the processor build. It carries one small patch, which prefers a dedicated
  card over built-in graphics.

**Settings → Test this PC** times both builds on `speed-test.wav` with the `base` model and
recommends models (`SpeedTest.cs`). Its **Copy report** text is what to ask testers for.

## Troubleshooting

Settings → Advanced → **Write diagnostic log** (off by default) records what the app does with
your capture devices and each pipeline stage - no audio, no transcript, no note
contents. It lands in `%APPDATA%/MeetingNotes/logs/meeting-notes.log` (self-rotating,
capped at ~4 MB); **Open log folder** and **Clear log** sit next to the checkbox.
Turn it on, reproduce the problem, and attach the file to a bug report.

Recording-specific notes:

- A capture device that drops out mid-meeting (Bluetooth headset reconnecting, a
  call app switching the default endpoint, resume from sleep) is detected: the app
  tries to reconnect the track automatically and shows a banner either way. If
  neither track can be captured, the recording stops and keeps what it has.
- Auto-stop distinguishes "nobody spoke" from "the device stopped sending audio"
  and says which one it was.
- Recording stops on its own near the WAV format's 4 GB ceiling (roughly 2¾ hours of
  system audio) and at 4 hours, warning once beforehand. These ceilings are not part
  of the auto-stop option - past them the file becomes unreadable, so they hold even
  with auto-stop switched off.

## Release

Local packaging (self-contained zip, + an installer if Inno Setup is on PATH):

```powershell
pwsh ./scripts/build-app.ps1   # -> publish/AI-Meeting-Notes-Windows-<ver>.zip
```

Cut a public release: bump `VERSION`, then push a tag `win-v<version>` (or run the
**Windows release** workflow manually). CI publishes a self-contained build, packages
a zip + Inno Setup installer, and attaches them to a GitHub Release. Authenticode
signing (Azure Trusted Signing) runs automatically when these repo secrets are set:
`AZURE_TENANT_ID`, `AZURE_CLIENT_ID`, `AZURE_CLIENT_SECRET`, `TRUSTED_SIGNING_ENDPOINT`,
`TRUSTED_SIGNING_ACCOUNT`, `TRUSTED_SIGNING_PROFILE` - until then the build is unsigned
(SmartScreen warns on first run).
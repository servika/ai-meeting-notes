# Build, test, release

**Answers:** how do I build/test/release each app, update the website, and read CI?

_Last verified: 2026-12-29 (commit `ed12ae6`; macOS 0.50.0, Windows 0.20.0). Commands
and action versions drift - if one fails, check the scripts in
`packages/*/scripts/` and `.github/workflows/` over this doc, and fix the doc._

## macOS app (`packages/meeting-engine`)

Requires Xcode + Swift (dev machine has Swift 6.4).

```bash
cd packages/meeting-engine
swift build                    # compile the Swift package
swift test                     # unit + integration tests
./scripts/build-app.sh         # build the .app bundle (bundles + ad-hoc signs whisper-cli)
./scripts/make-dmg.sh          # build a .dmg (.build/AI Meeting Notes <ver>.dmg)
```

`make-dmg.sh` produces an ad-hoc-signed DMG with no env vars. For a Gatekeeper-clean
public build it signs + notarizes when these are set (see the memory
`signing-setup`; **do not commit credentials**):

```bash
export DEVELOPER_ID_APP="Developer ID Application: … (TEAMID)"
export NOTARY_PROFILE="NOTARY_PROFILE"     # a stored `xcrun notarytool` keychain profile
```

## Windows app (`packages/meeting-notes-windows`) - building on a Mac

The dev machine is macOS, but the Windows app can be **compiled** (not run) there:

- **Core** and **Integration** tests run anywhere:
  ```bash
  cd packages/meeting-notes-windows
  # Only the .NET 11 runtime is installed but the projects target net8.0, so roll forward:
  DOTNET_ROLL_FORWARD=Major dotnet test tests/MeetingNotes.Core.Tests/MeetingNotes.Core.Tests.csproj
  DOTNET_ROLL_FORWARD=Major dotnet test tests/MeetingNotes.Integration.Tests/MeetingNotes.Integration.Tests.csproj
  ```
- **App / Audio** target `net8.0-windows` (WPF + NAudio). They **compile** on macOS
  only with `EnableWindowsTargeting`, and **cannot run** off Windows:
  ```bash
  dotnet build src/MeetingNotes.App/MeetingNotes.App.csproj -c Release -p:EnableWindowsTargeting=true
  # or the whole solution:
  dotnet build -c Release -p:EnableWindowsTargeting=true
  ```
- **Gotcha:** the App project pulls in `System.Drawing` + WinForms (tray icon), so
  `Brush`/`Pen`/`Color`/`Point`/`MouseEventArgs` are ambiguous with WPF `System.
  Windows.Media`. Add `using X = System.Windows.Media.X;` aliases in new WPF files
  (see `WaveformTrimControl.cs`).
- The app itself runs only on Windows. CI (`windows-app.yml`, job `ui`) drives it there:
  settings, recording from a virtual sound card, transcription, and updating from 0.11.0.
  whisper on a graphics card is only checked on a software Vulkan driver.
  A real call, a real microphone, Ollama downloads and the dark theme still need a
  **real PC** - call that out, don't claim it works.

## Releasing

Full list of checks: [`../docs/RELEASE-CHECKLIST.md`](../docs/RELEASE-CHECKLIST.md).

### macOS - local, signed + notarized

```bash
cd packages/meeting-engine
DEVELOPER_ID_APP="…" NOTARY_PROFILE="…" ./scripts/make-dmg.sh --release
```
This builds → signs → notarizes → staples → creates git tag **`v<VERSION>`** and a
GitHub Release with the DMG attached under the stable name **`AI-Meeting-Notes.dmg`**
(the URL the website points at). It refuses to `--release` a non-notarized DMG.
`gh release create` tags the remote default branch HEAD → **push `main` first**.

### Windows - CI, tag-triggered

Push `main` first and wait for **Windows app** to pass on that commit, then:

```bash
git tag win-v<VERSION> && git push origin win-v<VERSION>
```
`.github/workflows/windows-release.yml` (on `win-v*`) builds a self-contained zip +
Inno Setup installer and publishes a Release with **`AI-Meeting-Notes-Setup-<VERSION>.exe`** and
**`AI-Meeting-Notes-Windows-<VERSION>.zip`** (the version is in the names since 0.17.4
and 0.17.5). The release workflow runs no tests itself.
The Vulkan build of whisper-cli is compiled in CI and cached until its script or patch
changes; a run without the cache takes several minutes longer.
Windows **Authenticode signing is not yet configured** (Azure Trusted Signing
secrets unset) → builds ship **unsigned**, SmartScreen warns on first run.

## Website (`docs/`, GitHub Pages from `main`)

`docs/index.html` is the landing page. On load, JS queries the GitHub Releases API
and repoints the macOS/Windows download buttons to the **newest release of each
series** (`v*` vs `win-v*`; `/releases/latest` is unusable because there are two
series). It also has **pinned fallback URLs** used when JS/API fails - **bump those
to the new versions on each release** (search `releases/download/` in `index.html`). The Windows URL has the version twice: in
the tag and in the file name. Do it after the release is out, or the links break.
Pages auto-deploys on push to `main`.

## CI workflows (`.github/workflows/`)

| Workflow | Trigger | Does |
|---|---|---|
| `build.yml` | every push / PR | Obsidian plugin (ubuntu) + macOS app (macos-15: `swift build`, `swift test`, `build-app.sh`) |
| `windows-app.yml` | push/PR touching `packages/meeting-notes-windows/**` | `build`: Core, Audio and Integration tests; `ui`: installer, app and upgrade tests, with screenshots |
| `windows-release.yml` | `win-v*` tag / manual | Windows release (zip + installer) |
| `release.yml` | tags except `v*`/`win-v*` | Obsidian plugin draft release |

Actions are pinned to Node-24 majors (`checkout@v7`, `setup-node@v7`,
`setup-dotnet@v6`, `cache@v6`, `action-gh-release@v3`). `azure/trusted-signing-
action` is intentionally left at `v0.5.0` (v2 rebranded/changed inputs; only runs
when signing secrets are set).

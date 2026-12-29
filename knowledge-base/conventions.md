# Conventions & workflow

**Answers:** how do I version, changelog, commit, and keep the two apps in parity?

_Last verified: 2026-12-29 (commit `ed12ae6`)._

## Versioning

- Each app is versioned **independently**. Bump the app's `VERSION` file
  (`packages/meeting-engine/VERSION`, `packages/meeting-notes-windows/VERSION`).
- SemVer-ish: patch for fixes, minor for features.
- Release tags: macOS **`v<x.y.z>`**, Windows **`win-v<x.y.z>`**.

## CHANGELOG + ROADMAP (do this every change)

- **Always bump `VERSION` and add a `CHANGELOG.md` entry** with each feature/fix.
- `CHANGELOG.md` has a per-app section (`## macOS app`, `## Windows app`,
  `## Obsidian plugin`). Add a new `### [x.y.z] - YYYY-MM-DD` block at the **top of
  that app's section**, grouped by `#### Added / Changed / Fixed`. User-facing
  wording (what changed for the user), not implementation notes.
- `ROADMAP.md`: when you pick up an item, implement it, then **remove it from the
  active list and add a ✅ entry under `## Completed`** (newest first, with the
  version). New bugs/ideas found along the way go into the right section.
- Docs-only changes don't need a version bump.

## Commits

- **No `Co-Authored-By` trailer** (see memory `no-coauthor-trailer`).
- Short imperative subject; body can summarize per-app when a commit spans both.
- Keep website/`docs` changes as their own commit (recent history does this).
- Branch is `main`; commit/push only when the user asks.

## The port-parity rule (important)

macOS (`meeting-engine`) is the **reference implementation**; Windows
(`meeting-notes-windows`) is a **C# port** of the same logic. Consequences:

- A **bug fixed on one side usually exists on the other** - check and port it. The
  ROADMAP explicitly tracks such cross-ports (e.g. the whisper stdout-drain /
  empty-JSON handling, per-language model override, cross-track echo dedup).
- A **feature added on one side is a natural follow-up on the other**. The differences that
  remain are listed in ROADMAP under "Parity between the apps".
- Keep names/structure analogous where practical (see the parity map in
  [`architecture.md`](architecture.md)).

## Testing

- Windows **Core** logic → add xUnit tests in `tests/MeetingNotes.Core.Tests`; whole
  flows (stub whisper + stub summary server) → `tests/MeetingNotes.Integration.Tests`.
  Run both with `DOTNET_ROLL_FORWARD=Major` (see [`build-test-release.md`](build-test-release.md)).
- Windows **UI** → `tests/MeetingNotes.UI.Tests` drives the real app and an update from
  0.11.0, in CI only. Changing a control's `x:Name`, or where it sits in Settings,
  usually means updating these tests.
- macOS → `swift test`: Core, App and Integration test targets.
- Windows **App/Audio** → only compile-checked on a Mac; CI runs them on Windows with a
  virtual sound card. Real calls, real microphones, Ollama downloads and the dark theme
  still need a **real PC**; macOS capture and permissions need a real Mac session. Say so plainly; don't overclaim.

## Feature flags

On macOS, experimental features are gated behind a master `experimentalMode` switch (off by
default) via `FeatureFlags.swift` (`FeatureFlag` enum: `speakerRecognition`,
`parakeetEngine`, `smartSearch`). Windows has no master switch: smart search is a plain
setting (`AppSettings.SmartSearch`, off by default), and so is `AppSettings.UseGpu`. Prompts live in
`SummaryPrompts.swift`. (See memory `feature-flags-architecture`.)

## Secrets - never commit

Signing credentials (Apple app-specific password / notary profile, any Azure
Trusted Signing secrets) live in the local `.env`, the macOS keychain, or GitHub
repo secrets - **never in the repo or this KB**. Reference the *process*, not the
values.

# Knowledge base

**Answers:** where do I start, and what's in this repo?

_Last verified: 2026-12-29 (commit `ed12ae6`). If a path, command, or version here
disagrees with the actual repo, trust the repo (source files, `VERSION`,
`CHANGELOG.md`) over this doc - and fix the doc in the same change._

Lightweight orientation for anyone (human or AI agent) working on this repo. Read
this first, then the file relevant to your task. Keep these docs short and current -
if something here is stale, fix it in the same change.

## What this project is

**AI Meeting Notes** - a local-first desktop app that records a meeting (your mic +
system audio), transcribes it with whisper.cpp, summarizes it with a local LLM
(Ollama) or the Claude API, and writes a Markdown note into an Obsidian-style vault.
Everything runs on-device except the optional Claude summary engine.

The **product is the desktop app**; the **output is a plain folder of Markdown**
(contract in [`../NOTE-FORMAT.md`](../NOTE-FORMAT.md)). Obsidian is an *optional
viewer*, not a dependency.

## The three packages (versioned independently)

| Package | What | Stack | Version file | Release tag |
|---|---|---|---|---|
| `packages/meeting-engine` | **macOS app** (primary, reference impl) | Swift / SwiftUI | `VERSION` | `v<x.y.z>` |
| `packages/meeting-notes-windows` | **Windows app** (C# port) | .NET 8 / C# / WPF | `VERSION` | `win-v<x.y.z>` |
| `packages/ai-meeting-notes` | **Obsidian plugin** - *deprecated*, not developed | TypeScript | `manifest.json` | other tags |

macOS is the source of truth; Windows re-implements the same logic in C#. Bug fixes
often need porting both ways - see [`conventions.md`](conventions.md).

## KB files

- [`architecture.md`](architecture.md) - package internals, key source files, the
  macOS ↔ Windows parity map.
- [`build-test-release.md`](build-test-release.md) - how to build, test, release each
  app, plus the website and CI workflows. Includes the macOS-dev-machine gotchas for
  building/testing the Windows app.
- [`conventions.md`](conventions.md) - versioning, CHANGELOG/ROADMAP workflow, commit
  style, port-parity rule.

## Repo-root docs worth knowing

- [`../README.md`](../README.md) - public project readme.
- [`../CHANGELOG.md`](../CHANGELOG.md) - per-app shipped history (bump every release).
- [`../ROADMAP.md`](../ROADMAP.md) - planned work, known bugs, completed highlights.
- [`../NOTE-FORMAT.md`](../NOTE-FORMAT.md) - the Markdown output contract.
- [`../docs/RELEASE-CHECKLIST.md`](../docs/RELEASE-CHECKLIST.md) - checks before a
  release: automated gates, data safety, manual smoke tests.
- [`../WINDOWS-PLAN.md`](../WINDOWS-PLAN.md) - the Windows port plan/phases.
- [`../CONTRIBUTING.md`](../CONTRIBUTING.md) - contributor guide.

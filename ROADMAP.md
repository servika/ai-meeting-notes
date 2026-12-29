# Roadmap

Planned and in-progress work for **AI Meeting Notes** - the macOS app
(`packages/meeting-engine`) and the Windows app (`packages/meeting-notes-windows`).
Items are grouped by theme and roughly ordered by priority within each group.
Nothing here is started unless marked otherwise.

See [CHANGELOG.md](CHANGELOG.md) for what's already shipped.

---

## Known bugs

_None open._

## Parity between the apps

Windows 0.11.0 was called aligned with macOS 0.45.0 too early: a code comparison found
broken and missing features, fixed in Windows 0.11.1-0.13.0. The CI job `ui` in
`windows-app.yml` now drives the real app on Windows: settings across a restart, call
detection, recording and transcription, tray and quitting, folders, and updating from
0.11.0. Still worth checking by hand on a real PC before a release: a real call with a
real microphone, Ollama downloads, and the dark theme.

Known differences:

- **macOS: name speakers and remember voices** (Windows 0.21.0 has both). macOS runs the
  sherpa-onnx command-line tool, which gives no voice prints; it needs the library.
  Until then, re-generating on macOS a note with named speakers numbers them again.
- **Windows: Parakeet engine** (experimental on macOS). Needs our `parakeet-json`
  helper built for Windows in CI.
- **Calendar check for detected meetings** (macOS only) - on hold with the rest of
  the calendar integration.

## Windows app (active)

- **Graphics card transcription: check on real cards** (experimental since Windows 0.20.0).
  CI has no graphics card; it only runs our Vulkan build on a software one. Collect
  **Copy report** texts from NVIDIA, AMD and Intel laptops, then correct the cost factors in
  `SpeedTest.cs` (they come from one Mac) and decide whether to switch it on by default.
  `KHR_coopmat` is disabled because Mesa's software driver gave wrong words with it; AMD and
  Intel cards may be faster with it, so try it again on real ones.

A native Windows port in a new package `packages/meeting-notes-windows/`, leaving
the macOS app untouched. Full step-by-step plan: **[WINDOWS-PLAN.md](WINDOWS-PLAN.md)**.

- **Stack:** .NET 8 + C#, NAudio for capture, WPF UI (chosen over WinUI 3 so it
  builds on CI without the Windows App SDK workload).
- **Zero-setup system audio** via WASAPI loopback (`WasapiLoopbackCapture`) + mic
  via `WasapiCapture`, as two separate tracks - the Windows equivalent of the
  macOS Core Audio process taps, no virtual device required.
- **Reused logic (re-implemented in C#):** whisper.cpp transcription + You/Them
  two-track merge, Ollama/Claude summarization with map-reduce, Markdown note
  storage in the Obsidian vault. These are pure logic/HTTP/filesystem.
- **v1 = MVP:** record → transcribe → summarize → note (Phases 0-6 shipped:
  engine + WPF UI + in-app model download + self-contained packaging/installer).
  Diarization, auto meeting-detection, tray UI, and ETA are deferred (plan Phase 7).
- **Distribution:** the **Windows release** workflow (`win-v*` tag → publish → zip
  + Inno Setup installer → GitHub Release) is wired and green; the first build
  shipped as **win-v0.1.0** (unsigned beta, whisper-cli bundled), and the landing
  page has a Windows download. **Remaining: a real-hardware smoke-test** - the live
  WASAPI capture and WPF UI are CI-compiled but haven't run on Windows yet - then
  Authenticode signing (below).
- **Installer: verify the clean-upgrade path on real hardware.** The installer now
  carries a fixed `AppId`, `UsePreviousAppDir/Tasks`, and a `PrepareToInstall`
  `[Code]` step that silently uninstalls a prior version before copying new files
  (`scripts/installer.iss`) - but it's only been reviewed, not run (ISCC is
  Windows-only, and this repo builds on macOS/CI). Remaining: on a real Windows box,
  install an older build → install the next version → confirm settings, model path
  and the vault all survive (they live in `%APPDATA%\MeetingNotes\` and the chosen
  vault, outside `{app}`), and that no orphaned files remain in
  `Program Files\AI Meeting Notes`. Also confirm the `unins000.exe` self-copy poll
  actually waits long enough on a slow machine. Possible follow-up: a "remove my
  settings and models too" checkbox on uninstall as an opt-in escape hatch.

- **Authenticode signing + SmartScreen (the notarization analogue).**
  The release workflow already signs the published `.exe`s and the installer when
  six repo secrets are set (`AZURE_TENANT_ID`, `AZURE_CLIENT_ID`,
  `AZURE_CLIENT_SECRET`, `TRUSTED_SIGNING_ENDPOINT`, `TRUSTED_SIGNING_ACCOUNT`,
  `TRUSTED_SIGNING_PROFILE`); until then the build is unsigned and Windows
  SmartScreen warns on first run (the macOS Gatekeeper-warning equivalent). To
  enable, set up **Azure Trusted Signing** (~$10/mo, no hardware token, the modern
  path):
  1. In the Azure Portal, create a **Trusted Signing account** (the service is
     region-limited - pick a supported region) and a **certificate profile** of
     type **Public Trust**. Note the account's **endpoint URI**, account name, and
     profile name.
  2. Complete Microsoft's **identity validation** (individual or organization).
     This is the gating wait - like the Apple Developer enrollment - and can take
     a few business days; a new individual cert also carries no SmartScreen
     reputation until downloads accrue, so early users may still see a warning
     that fades over time.
  3. Create an **Azure AD app registration** (service principal) with a client
     secret, and grant it the **Trusted Signing Certificate Profile Signer** role
     on the signing account.
  4. Add the six values above as GitHub **repository secrets**. The next
     `win-v*` release then signs automatically via `azure/trusted-signing-action`
     - no code change needed.
  Alternative if Trusted Signing isn't available in your region: a classic **OV/EV
  code-signing certificate** (~$200-400/yr; EV gives instant SmartScreen
  reputation but needs a hardware token / cloud HSM) signed with `signtool` -
  would require swapping the signing steps in the workflow.

## UX polish

_Nothing open right now - the last two items shipped (see Completed)._

## Summary quality

- **Meeting category (1:1, daily sync, planning, …).**
  Add a `category:` frontmatter field (NOT `type:` - that's already
  `type: meeting`). Levels, in order of value:
  1. **Label only** - a dropdown (presets + custom) for organizing / searching /
     Dataview queries.
  2. **Per-category summary prompts** - the real win: tailor the summary to the
     type (1:1 → action items + growth notes; standup → updates + blockers;
     planning → decisions + owners; interview → candidate signals). Reuses the
     existing per-model prompt machinery.
  3. **Auto-detect** - infer the category from the calendar event title (once
     calendar integration lands) or via an LLM classification. Defer.

## Transcription engine & setup

Both items below come from reading [Yogurt](https://github.com/frigadehq/yogurt)'s
source (MIT; Electron app, same no-bot two-track idea as ours).

- **Parakeet TDT 0.6B v3 as a second ASR engine.**
  NVIDIA's model (CC-BY-4.0 - attribution in THIRD-PARTY-NOTICES), 25 European
  languages **including Ukrainian, Russian and English**; much faster than
  whisper large-v3 and, per Yogurt, more accurate on those languages.
  **It's already in whisper.cpp:** since v1.9.x the tree has `parakeet.h` and
  ships `parakeet-cli` / `parakeet-quantize` (the Homebrew whisper-cpp 1.9.5 on
  this Mac has them). Weights: `ggml-org/parakeet-GGUF` →
  `ggml-parakeet-tdt-0.6b-v3-q8_0.bin` (~0.65 GB). We pin **v1.8.6** in
  `scripts/build-whisper.sh`, so step one is a bump to 1.9.5 and building the
  `parakeet-cli` target next to `whisper-cli`.
  How Yogurt runs it (`app/native/parakeet-server/server.cpp`,
  `app/src/main/asr/parakeet.ts`, `transcribe.ts`) - the parts worth copying:
  - **Never more than ~15 s per pass** - Parakeet drops sentences on long audio.
    They cut at the quietest 100 ms inside a 2 s window around an even split
    (`parakeetPasses`), so the last pass is never a sub-second scrap that comes
    back as "Yeah.". For us: VAD-segment each track (we already bundle Silero),
    then feed the segments.
  - **No language detection and no VAD inside Parakeet.** Out-of-coverage
    languages come back as confident-looking Latin gibberish. So whisper still
    *detects the language* first (a small whisper is enough), and routing is
    per track: Parakeet if the language is one of its 25, whisper otherwise
    (`engineFor`). Our uk/en mix stays inside Parakeet's coverage.
  - **Gibberish detector:** per chunk (≥5 s, ≥1 s clear speech), mean token
    log-prob < -0.2 or < 1.5 tokens/s → "Parakeet doesn't know this"; 3 such
    chunks in a row → that track falls back to whisper (`garbageSignal`,
    `garbageWatch`).
  - **Blip filter:** chunks ≤1.5 s with mean log-prob < -0.5 (chimes,
    notification sounds) go to whisper, whose VAD drops them - otherwise Parakeet
    invents "Yeah."/"Oh" lines.
  - Output = SentencePiece tokens with times + log-probs; words are glued at the
    `▁` marker, lines end on sentence punctuation (`parakeetSegments`). We'd map
    that to our existing segment type so the You/Them merge, echo dedup and
    diarization keep working unchanged.
  - Kill switch: a setting/env var forcing whisper-only.
  - No prompt support → our **vocabulary hint** won't reach Parakeet's
    transcript. Yogurt's answer (`vocab.ts`): the word list (user jargon +
    attendee names + companies derived from their email domains, minus gmail &
    co.) goes into whisper's prompt *and* into the summary/chat LLM prompt as
    "these are spelled like this", so the notes come out right even when the
    transcript doesn't. Worth copying regardless of Parakeet - including the
    auto-vocabulary from calendar attendees.
  **Benchmark (2026-12-11, M1 Max 32 GB)** - three 10-min clips from the
  2026-06-25 meeting in `input/` (English system track; Ukrainian-with-English-
  jargon mic and system tracks), whisper large-v3 run exactly as the app does
  (`-l auto --suppress-nst -mc 0 --vad`) vs `parakeet-cli` q8_0 on Silero-VAD
  chunks ≤15 s (one process for all chunks). No hand-made reference, so quality
  is a side-by-side read, not WER.
  - **Speed:** whisper 41-71 s per 10 min; Parakeet **5-7 s** of ASR (incl.
    model load), ~15 s end-to-end with a naive ffmpeg-per-chunk script. ≈10×
    faster; a 2.5 h two-track meeting would go from ~30 min to ~3 min.
  - **English:** on par. Parakeet has better punctuation/casing ("LLM", "Jira")
    but keeps fillers (uh/um); each engine makes its own word errors.
  - **Ukrainian:** on par or slightly better in plain speech - proper sentences,
    +5-10% words captured (whisper dropped some phrases). **But English jargon
    gets transliterated into Cyrillic** ("PRD" → "піродії", "standalone" →
    "стинделон", "pain points" → "пен поинтси", "Domain Model" → "домальні
    моделі"), where whisper writes it in Latin ("Discovery", "PRD",
    "Markdown"). And an English-heavy sentence inside Ukrainian speech can flip
    a chunk into English nonsense ("Factory work, discovery, and the main
    model device may put them.").
  - **vs large-v3-turbo** (same clips, same flags): turbo took **18-30 s** per
    10 min (~2.5× faster than large-v3, still 3-4× slower than Parakeet's
    ASR). Quality-wise turbo is **not better than Parakeet**: it transliterates
    English jargon into Cyrillic too ("Фактс Реворк Скавері Домейн Модель",
    "пірді" for PRD), loses punctuation/casing over long stretches (whole
    passages lowercase, unpunctuated), and skips a few phrases; Parakeet
    captured the most words on every clip (en 1236 / uk-mic 1265 / uk-sys 806
    vs turbo 1115 / 1230 / 764 vs large-v3 1112 / 1204 / 753). **large-v3 is the
    only one of the three that keeps English terms in Latin** in Ukrainian speech.
  - Verdict: **don't replace large-v3 as the default** for our uk/en IT
    meetings - the jargon is exactly what notes and search need. **Parakeet is a
    candidate to replace turbo** in the "faster" tier (`recommendedWhisperModel`
    gives turbo to 12-24 GB Macs): faster and at least as good here. It's also
    clearly fast enough for **live transcription** (~0.01× real time). A proper
    WER needs a hand-corrected 2-3 min reference.
  **Plan:** (1) ~~benchmark~~ (done, above); (2) ~~add it as an engine choice
  behind `experimentalMode`~~ (shipped in 0.40.0 - `ParakeetTranscriber`,
  `FeatureFlag.parakeetEngine`); (3) it's the enabler for live transcription
  (see below). Follow-ups: ~~the gibberish detector + per-track fallback to
  whisper~~ (done in 0.40.0: our `parakeet-json` gives per-token log-probs; a
  chunk with mean < -0.2 (≥2 s) or < 1.5 tok/s (≥5 s) is re-read by whisper,
  short unsure sounds dropped, >50% unsure → whisper takes the whole track.
  Calibrated on the 2026-06-25 meeting: Yogurt's English-tuned -0.2 also catches
  ~5-10% of fine surzhyk/Russian-mixed Ukrainian chunks, which is harmless as
  they're re-read, not dropped - but a Ukrainian-specific threshold could cut
  that whisper time); ~~spelling the vocabulary-hint words into the summary prompt
  so jargon is fixed in the notes~~ (done in 0.41.0); ~~port the vocabulary hint to
  Windows~~ (done in Windows 0.8.0).

- **Hardware-aware model choice at setup (replace RAM-only thresholds).**
  Today `recommendedWhisperModel` / `recommendedOllamaModel`
  (`Settings/SettingsSupport.swift`) are fixed RAM steps (24/12 GB, 48/24/12
  GB). Yogurt's picker (`packages/picker/`) is better in two ways worth copying:
  - **Summary LLM: estimate tokens/s, not just "fits in RAM".** Memory-bandwidth
    table per chip (M1 68 GB/s, M1 Pro 200, M1 Max 400, M2 100, M3 Pro 150, M4
    Pro 273, M4 Max 546, …; `bandwidth.ts`). For each model:
    `tok/s ≈ bandwidth / (fileGB × activeParams/totalParams) × 0.75`, needing
    `fileGB + KV(0.08 GB per 1k ctx) + 1.5 GB` to fit in the usable pool. On a
    Mac the pool is **70% of RAM, but always leaving ≥10 GB free above 20 GB**
    (70% alone gave a 24 GB Mac a 26B model and froze it). Recommend the best
    model that reaches ≥15 tok/s, also offer "smarter" (≥5 tok/s) and "faster"
    (1.5× speed) alternatives, and mark the rest as "too slow"/"no memory". MoE
    models (active params ≪ total) come out right automatically.
  - **ASR: a 15-second speed check at first run** (`asr/speedCheck.ts`): time
    each candidate on a bundled clip (warm up on the first 3 s first), compute the
    real-time factor, keep the first that's fast enough; also checks it actually
    produced words (some GPUs return nothing). Cached by CPU/GPU key, re-run when
    the hardware changes. Yogurt skips this on Mac (all Apple Silicon is fast
    enough for turbo), but for us it would also decide Parakeet vs whisper and
    large-v3 vs turbo, and feed the existing processing ETA
    (`RecordingController+Estimate.swift`) with a measured factor instead of a
    guess.
  Show it in onboarding / Quick setup: "Your M1 Max (32 GB): transcription
  large-v3-turbo (~0.1× real time), summary qwen2.5:14b (~25 tok/s)".

## Capture & product (the "Notion-grade" roadmap)

- **Smart search (experimental since macOS 0.49.0, Windows 0.17.0).** Embeddings from
  `embeddinggemma:300m-qat-q4_0` through Ollama. On 25 Ukrainian/English test queries over
  12 short notes it put the right meeting first 23-24 times, as well as larger models did
  (`nomic-embed-text`: 4, no use for Ukrainian). Before it leaves experimental: check the
  relevance cut-off on a real archive, and consider answering questions over the found passages.

- **Meetings by person.** Participants are stored as `people:` (macOS 0.42.0,
  Windows 0.9.0), also as `person/…` tags, with a filter in the meetings list (macOS
  0.47.0, Windows 0.15.0). Later, names from Zoom / Teams / Meet.
  **Calendar integration is on hold** (decided 2026-12-19): no pre-filling
  `people:` from event attendees for now.

- **Product shape decided: the desktop app is the product; output is a folder of
  Markdown.** Obsidian is an *optional viewer* of that folder, not a dependency -
  see [NOTE-FORMAT.md](NOTE-FORMAT.md) (the output contract). The standalone
  Obsidian *plugin* (`packages/ai-meeting-notes`) is **deprecated** now that the
  apps capture with zero setup; it stays for the record but isn't developed.
- **Optional: read-only Obsidian companion (deferred).**
  If Obsidian-native querying is ever wanted, repurpose the plugin as a *read-only*
  client over the apps' output (no recording): dashboards, search, "re-summarize"
  via a small localhost API exposed by the app. Only worth it if in-app library +
  plain Markdown prove insufficient.
- **Real multi-speaker diarization** (phase 1 shipped in 0.23.0 as the
  experimental "Recognize speakers" toggle - see Completed). Remaining phases:
  - **Phase 2:** UI to **rename speakers** per meeting (and persist the mapping).
  - **Phase 3:** Auto-name from **calendar attendees** / LLM inference, once those land.
  - **Idea: speaker names straight from the call app (Accessibility).** Seen in
    [Yogurt](https://github.com/frigadehq/yogurt) (`app/src/main/callNames/`): with
    the Accessibility permission it reads the *active speaker* highlighted in the
    Zoom / Teams / Meet window while recording, timestamps it, and later labels the
    "Them" lines with real names (falls back to "Them" when unknown). More accurate
    than calendar/LLM guessing for remote calls, and needs no voice embeddings -
    but fragile (depends on each app's UI tree, breaks on their redesigns), browser
    Meet needs per-browser handling, and it's an extra scary permission. Not
    committed; revisit after Phase 2 (rename UI), which it would feed.

  Other follow-ups now that the pipeline exists: ~~let the user pin the speaker
  count~~ (done in 0.25.0 - per-meeting count, since auto-estimate proved
  unreliable on real audio), expose the clustering threshold, try a better
  embedding model (wespeaker over-split least in testing), and fold the mic
  "You" track into the embedding space so a remote echo of the user isn't
  counted as a separate "Them".
- **Live transcription during the meeting + chat with the running notes.**
  Today the pipeline is strictly post-hoc: stop → transcribe → summarize → note.
  The next capture-level step is showing the transcript *as the meeting happens*,
  and letting the user ask questions against it mid-meeting ("what did they commit
  to?", "summarize the last 10 minutes", "did we decide on the deadline?").
  Two halves, and the first gates the second:
  - **Streaming ASR.** whisper.cpp large-v3 can't do this - it's a batch,
    30-second-window model and takes minutes on a long file. The candidate is
    **[Moonshine v2](https://github.com/moonshine-ai/moonshine-v2)** (streaming
    ASR for edge devices): flexible input windows instead of Whisper's fixed
    30s zero-padded one, plus a streaming cache that reuses prior compute as
    audio arrives - ~73-107ms latency CPU-only on a MacBook, against seconds
    for Whisper. Runs on both tracks (mic + system loopback), so the You/Them
    split we already have carries over.
    Two caveats to settle before committing:
    1. **Licensing.** English models are MIT; **all non-English models
       (Ukrainian included) are under the non-commercial Moonshine Community
       License** - a blocker for a paid/commercial build, needs a direct
       agreement with Moonshine AI. Alternatives to evaluate if that fails:
       `whisper-streaming`/WhisperLive over a small whisper model, or
       Apple's on-device `SpeechAnalyzer` (macOS 26+).
    2. **Quality.** Moonshine tops out at ~200M params vs large-v3's 1.5B, and
       its models are per-language - so uk/en code-switching, common on our
       meetings, likely degrades. Also unclear how it handles a 40-minute
       session (docs recommend staying under ~30s of input per call, i.e. we'd
       own the VAD chunking).
    **Therefore: live ASR is a draft, not a replacement.** Keep whisper large-v3
    as the authoritative pass after the meeting ends; the streaming transcript is
    a real-time view that gets overwritten by the final one. Benchmark both on
    the real Ukrainian recordings in `input/` before any of this is committed to.

    **Update (2026-12, from reading Yogurt's code):** two more candidates, and
    they change the plan.
    - **Apple `SpeechAnalyzer` / `SpeechTranscriber` (macOS 26+, Apple Silicon)**
      is what Yogurt uses for live words (`native/yogurt-audio/main.swift`,
      `LiveSpeech`): one analyzer per track, fed the same 16 kHz buffers as the
      recorder with `bufferStartTime` on meeting time, `reportingOptions:
      [.volatileResults]` + `attributeOptions: [.audioTimeRange]` so each word
      has a time; volatile results are replaced by finals, finals are replaced by
      the real ASR's lines. Locale model installed once via
      `AssetInventory.assetInstallationRequest` + `reserve`. Never
      `SFSpeechRecognizer` (may go to the server). Yogurt measured it *worse* than
      whisper (25.0% vs 19.5% WER), so it's display-only.
      **Blocker for us: no Ukrainian (or Russian).** Checked on this Mac (macOS
      27.2): `SpeechTranscriber.supportedLocales` = en, de, es, fr, it, pt, ja,
      ko, zh/yue, hi + Indian languages. So it can only be the English-meeting
      path.
    - **Parakeet TDT 0.6B v3 in small VAD chunks** (see "Parakeet" under
      Transcription below). Yogurt's "live" transcript is mostly this: a VAD
      chunker cuts each track into ≤15 s pieces as they're recorded, each piece
      goes to a warm `parakeet-server`, lines appear seconds after they're said.
      Parakeet covers Ukrainian, is MIT-compatible (CC-BY-4.0) and fast enough to
      keep up with two tracks on any Apple Silicon - this likely beats Moonshine
      (licence) for us.
    Revised shape: **Parakeet-in-chunks as the live view for uk/en and the 25
    European languages, Apple SpeechAnalyzer optionally for the instant
    "volatile" words in English, whisper large-v3 stays the final pass** (or
    Parakeet becomes the final pass too, if the benchmark says so).
  - **In-meeting chat.** A side panel over the live transcript buffer - the same
    Ollama/Claude engines and prompt machinery the summary already uses, but with
    the running transcript as context instead of a finished one. Short meetings
    fit a context window whole; longer ones reuse the map-reduce chunking. This is
    the real-time sibling of **Chat over meetings (RAG)** under Postponed (which
    queries the finished archive) - shared retrieval/prompt layer, so worth
    designing the two together.
  Gate behind `experimentalMode` like diarization, and expect it to land Windows-side
  too (WASAPI loopback already gives the same two-track feed).
- ✅ **Native macOS notification on meeting detection.** Shipped in 0.28.0. A
  system notification ("Meeting detected", with a **Record** action) fires when
  another app starts using the mic while AI Meeting Notes is backgrounded/hidden
  (`UNUserNotificationCenter`); the in-app nudge still covers the foreground.
  Respects the "Suggest recording…" toggle, asks permission on first use, once per
  meeting.

## Completed

- **Feature parity** (macOS 0.45.0, Windows 0.11.0) - Windows got voice detection,
  a model per language, a prompt per summary model, Compress audio, and working
  re-generate/trim for M4A; macOS got the microphone picker, mic reconnection, the
  diagnostic log and the full language list. Also closes the Windows "silently empty
  note" bug: unreadable audio is now an error.

- **macOS: participants field in the record panel** (macOS 0.44.0) - add people
  while recording, parity with Windows 0.9.0.

- **Import an existing audio file** (macOS 0.43.0, Windows 0.10.0) - MP3/M4A/WAV/AAC/FLAC
  become ordinary meetings (`source: import`, one `Speaker` track). Video files
  (Zoom/Teams MP4) were left out on purpose; possible follow-up.

- **Windows: personal notes + vocabulary hint** (Windows 0.8.0) - parity with macOS
  0.40.0 / 0.41.0: `## My notes` preserved on re-generate, written byte-identically,
  handed to the summary; vocabulary hint passed to whisper (`--prompt`) and to the
  summary as correct spellings.

See [CHANGELOG.md](CHANGELOG.md) for the full shipped history. Highlights:

- ✅ **Vocabulary hint reaches the summary.** Shipped in macOS 0.41.0. The
  vocabulary hint was only a whisper prompt (and never reached the Parakeet engine,
  which takes none), so jargon misheard in the transcript stayed misspelled in the
  notes. The summary model now gets the hint as the correct spellings (map and
  reduce passes alike), plus - for Parakeet transcripts - a note that English terms
  may appear in Cyrillic ("піродії" → PRD).
- ✅ **macOS: start handle in the Trim window (matches Windows).** Shipped in macOS
  0.41.0. A green start marker + slider next to the red end one, so small talk
  before the meeting can be cut as well as a forgotten tail;
  `RecordingController.trimAudio(_:startSeconds:endSeconds:)` cuts both WAV and
  M4A tracks from the start offset.
- ✅ **Don't show the Compress button while a meeting is still processing.**
  Shipped in macOS 0.35.0 (the button only appears once the meeting is idle and
  uncompressed WAVs remain).
- ✅ **Windows: visual trim with start & end handles.** Shipped in Windows 0.5.0.
  Trimming opens a window with a loudness waveform and a draggable green start /
  red end handle, a preview transport, and "set to playhead" shortcuts - cutting
  both the head and the tail, replacing the old "keep first N seconds" text prompt.
  New `Waveform` (Audio), `WaveformTrimControl` + `TrimWindow` (App), and a
  start+end `AudioTrimmer.TrimWav` overload (Core, unit-tested). macOS follow-up
  (a start handle there too) is under UX polish.
- ✅ **Windows: installer cleans the previous version, keeps config.** Shipped in
  Windows 0.4.3. A fixed `AppId` + `UsePreviousAppDir/Tasks` + a `PrepareToInstall`
  `[Code]` step silently uninstall a prior install before copying new files, so no
  orphaned files linger; user settings/models/vault live outside `{app}` and
  survive. Real-hardware verification still pending (under Windows app).
- ✅ **Windows: settings-saved confirmation + reusable Stop button.** Shipped in
  Windows 0.4.1/0.4.2. Saving Settings now shows a green auto-fading "Saved" bar,
  and the "Stop processing" button re-arms on every run (it used to grey out after
  the first cancel).
- ✅ **macOS: Trim window closes on confirm.** Shipped in macOS 0.38.2. Confirming
  "Trim & Re-generate" now dismisses the (value-based) window and hands off to the
  meeting's processing bar, instead of leaving it open with only Cancel live.
- ✅ **Developer ID signing + notarization + DMG.** Shipped (first signed release
  0.26.0). `scripts/make-dmg.sh --release` builds, signs with Developer ID,
  notarizes, staples, and publishes a GitHub release with the DMG - gated on
  `DEVELOPER_ID_APP` / `NOTARY_PROFILE`. Apple Developer Program enrollment is
  done; the public download opens with no Gatekeeper warning. Mac App Store stays
  ruled out - the sandbox forbids process-tap system-audio capture and shelling
  out to `whisper-cli`.
- ✅ **Check for a new version.** Shipped in 0.27.0. On launch (throttled to once
  a day) the app queries the GitHub Releases API for the latest macOS `v*` release,
  and shows a dismissible "Version X is available - Download" bar plus a manual
  **Check for updates** button in Settings → About. Privacy-safe: one outbound
  request, no telemetry, no auto-install (Download opens the release page).
  Possible follow-up: one-click download + auto-relaunch (e.g. Sparkle).
- ✅ **Map-reduce summarization for long meetings.** Shipped in 0.22.0.
  Transcripts over ~40k chars are split into ~24k-char chunks (fits even modest
  context windows), each summarized into partial notes (map), then combined into
  the final summary (reduce). Even coverage regardless of length, and smaller
  models can handle long meetings. The model is kept loaded between chunks
  (`keep_alive` during map) and unloaded after the final pass. Possible
  follow-up: recursive reduce if the combined partials themselves get large.
- ✅ **Per-stage processing controls.** Shipped in 0.24.0. Settings →
  "Processing steps" toggles for Transcribe and Summarize, each disabled with an
  inline note when its dependency is missing (no whisper model → no
  transcription; no local model / Claude key → no summary). Replaced the summary
  engine "None" option (migrated to the toggle).
- ✅ **Experimental mode + per-meeting speaker count.** Shipped in 0.25.0. A
  master "Experimental features" switch gates R&D features (off by default).
  Speaker recognition now lets you set the exact number of remote speakers per
  meeting (stored in `speakers:` frontmatter), since auto-detect proved
  unreliable on real audio.
- ✅ **Multi-speaker diarization - phase 1 (experimental).** Shipped in 0.23.0
  as the "Recognize speakers" toggle. Runs sherpa-onnx (segmentation + speaker
  embeddings + clustering, native/offline) on the **system track** and relabels
  whisper's segments by time overlap into `Them 1 / Them 2 / …`; the mic track
  stays "You". Off by default; the toggle is disabled until the binary + ONNX
  models are installed (`scripts/setup-diarization.sh`), bundled into the app
  when present. Threshold-based clustering auto-estimates the speaker count.
  Remaining phases (rename UI, calendar/LLM auto-naming) are under Capture &
  product.
- ✅ **Tighter Obsidian note integration.** Shipped in 0.17.0. Notes now
  embed both audio tracks (`![[… .mic.wav]]` / `… .system.wav`) in an Audio
  section so Obsidian shows inline players, and carry `tags: [meeting]` for
  querying (alongside the existing `type: meeting`). The app hides the Audio
  section (it accesses recordings directly). Possible follow-up: auto-fill a
  `participants` field once real speaker identification exists.
- ✅ **Estimate transcription time (ETA).** Shipped. An up-front estimate from
  audio length × a **learned per-model end-to-end rate** (self-calibrating EMA,
  seeded by model size), shown counting down in the record panel and the meeting
  processing bar - covers transcription *and* the opaque summary phase. Replaced
  the 0.18.0 progress-extrapolation ETA, which couldn't see the summary phase.
  Rates persist in UserDefaults (`procRate.<model>`).

(Fixed: "processing bar showed on the wrong meeting" - 0.21.1 scopes the busy UI
to `controller.activeID == meeting.id`.)

(Fixed: "model stays in memory after processing" - 0.21.3 sends `keep_alive: 0`
so Ollama unloads the summary model right after summarizing; whisper-cli already
exits after each transcription.)

## Postponed

- **Safer storage for the Claude API key.**
  Currently stored in UserDefaults as plaintext. The Keychain was the obvious
  candidate but isn't wanted (2026-12) - where to keep it instead is still open.
- **Chat over meetings (RAG).**
  Ask questions across the meeting archive.
- **Idea (undecided): local MCP server over the notes folder.**
  A cheaper alternative to in-app RAG: let Claude Desktop / Claude Code / Cursor
  query the archive themselves ("what did we decide on X last week?"). Yogurt does
  this (`app/native/yogurt-mcp`, `app/src/main/mcp/`): off by default; read tools
  (list/search meetings, read note, transcript, calendar context) behind one switch,
  write tools (rename, file, add notes, start recording) behind a second switch, also
  off; transport is a Unix socket with `0600` perms (named pipe on Windows), no
  per-client token. Ours could be even simpler since the output is plain Markdown +
  frontmatter: a small stdio MCP binary bundled in the app that reads the notes
  folder. Caveat to show in the UI: the MCP client may send what it reads to its
  cloud model - this breaks the "nothing leaves the Mac" promise unless the user opts in.

(The **Windows app** moved from Postponed to active - see the "Windows app"
section above and [WINDOWS-PLAN.md](WINDOWS-PLAN.md). Decided on a Windows-native
.NET/C# app rather than a cross-platform Tauri rewrite, to avoid re-doing the
mature macOS app and to use NAudio's strong WASAPI loopback support.)

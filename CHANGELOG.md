# Changelog

All notable changes are documented here. The format is based on
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

This repo ships these apps, versioned independently:

- **macOS app** - `packages/meeting-engine` (version in `packages/meeting-engine/VERSION`)
- **Windows app** - `packages/meeting-notes-windows` (version in its `VERSION`)
- **Obsidian plugin** (legacy) - `packages/ai-meeting-notes` (version in its `manifest.json`)

---

## macOS app

### [0.51.0] - 2026-12-29

#### Changed
- **Recognize speakers (experimental) uses NVIDIA TitaNet Small** to tell voices apart. On
  test calls it separated different people more clearly than the previous model. Run
  `scripts/setup-diarization.sh` again to get it; until then the old one keeps working.

#### Fixed
- The transcript view shows `Them 1`, `Speaker 2` and people's names as speaker labels, not
  only `You` and `Them`.

### [0.50.0] - 2026-12-29

#### Added
- **Choose participants from a list.** The arrow next to the Participants field lists
  everyone from your other meetings: tick names instead of typing them again. It works
  while recording, under a meeting's title and when importing audio.

### [0.49.1] - 2026-12-23

#### Fixed
- **Re-generate no longer erases text it doesn't replace.** With Transcribe or Summarize
  switched off, or no summary engine set up, the note lost the transcript or summary it
  already had. The same happened when no speech was recognized. Now the existing text stays,
  with the name of the model that wrote it, and the status line says what was kept.

### [0.49.0] - 2026-12-23

#### Added
- **Smart search (experimental, off by default).** Finds meetings by meaning as well as by
  words: "budget cuts" also finds the meeting where you reduced marketing spend, even in
  another language. Such meetings are listed under **Related by meaning**, each with the
  passage that fits. Switch it on in Settings → General → Experimental features. It uses a small model
  (240 MB download) in Ollama on your computer: about 300 MB of memory, only while reading
  or searching. Each meeting is read once in the background, with pauses, and never while
  recording or processing. Nothing leaves your computer.

### [0.48.0] - 2026-12-22

#### Added
- **Search by participant from the search box.** Typing a name suggests matching
  participants; pick one to see only their meetings. `@ann` finds meetings Ann took part
  in, not ones where she was only mentioned, and can be mixed with other words.

#### Changed
- Search finds notes with all the words you type, in any order, in the title, folder,
  participants, your tags and the note's text. The note's technical properties no longer
  match, so "meeting" doesn't find everything. It also says when nothing was found.

### [0.47.0] - 2026-12-22

#### Added
- **Find meetings by participant.** The people button above the meetings list shows only
  meetings with one person, in the list or in folders; so does clicking a name under a
  meeting's title. It can be combined with search, and works for existing meetings.
- **Participants are also tags**: `person/Bob-Smith` next to `meeting` in the note's
  properties, so Obsidian can search (`tag:#person/Bob-Smith`) and group by them. The tags
  follow the participants. Existing notes get them when you save the participants again
  or re-generate.

#### Fixed
- Re-generating a meeting keeps the tags you added to its note yourself.
- Participants can be saved in a note that has Windows line endings.

### [0.46.0] - 2026-12-22

#### Added
- **Folders for meetings.** Group meetings by client, project or topic, with folders
  inside folders. Switch the sidebar between **List** and **Folders** (a tree), and move
  a meeting by dragging it, from its right-click menu, or with the folder button under
  its title. They are real folders in your notes folder, so Obsidian shows the same
  structure; recordings stay in `recordings/`. The list shows each meeting's folder.
- Meeting notes already in subfolders are now listed. Other notes there are ignored.

### [0.45.0] - 2026-12-19

Brings over what only the Windows app had.

#### Added
- **Microphone picker** (Settings → General → Recording). Choose which mic to
  record; if it isn't connected, the system default is used.
- **A microphone that drops out mid-meeting is reconnected and reported.** When a
  headset disconnects or a USB mic is unplugged, the app reopens it (or the default
  mic) and keeps recording, with the gap left silent so the transcript's times stay
  right. A banner and a notification tell you, including when it couldn't be
  reconnected.
- **Diagnostic log** (Settings → General → Troubleshooting, **off by default**).
  Records devices, processing steps, meeting titles and errors - no audio,
  transcripts or note contents - in `~/Library/Logs/AI Meeting Notes`.
- **More meeting languages to pin**: 24 instead of 5, the same list as on Windows.

### [0.44.0] - 2026-12-19

#### Added
- **Add participants while recording.** The record panel now has a
  **Participants** field during a recording, next to the personal-note one (as on
  Windows). Type names separated by commas; Return, Save, leaving the field, or
  stopping the recording saves them into the meeting's `people:`, so transcription
  and the summary get the names. It stays in step with the field under the
  meeting title.

### [0.43.0] - 2026-12-17

#### Added
- **Import an existing audio file.** **Import Audio…** under the Record button
  (or File → Import Audio…, ⌘O) takes an MP3, M4A, WAV, AAC or FLAC file. A short
  form - pre-filled from the file - sets the title, the date and time (the file's
  creation time, so an old recording lands in the right place in the list), the
  language and the participants. The file is copied into your notes folder as
  16 kHz WAV and processed like a recording; the original is never touched. The
  meeting then works like any other: re-generate, trim, the player, My notes,
  participants, and the audio-retention setting.
  An imported file is one mixed track, so its transcript lines are **Speaker**
  (Speaker 1, 2, … with speaker recognition on) instead of You / Them, the note is
  marked `source: import`, and the summary model is told so. See
  [NOTE-FORMAT.md](NOTE-FORMAT.md).

### [0.42.0] - 2026-12-17

#### Added
- **Participants.** A field under the meeting title lists who took part
  (comma-separated; Return or Save). They're stored in the note's properties as
  `people:` - the list Obsidian's Properties editor shows and edits - so meetings
  can be found by person in Obsidian (search, Dataview, Bases) and here. Like
  **My notes**, the list is yours: re-generating carries it across untouched.
  The names are added to whisper's prompt so they're spelled right in the
  transcript, and the summary model is told who took part (the transcript only
  says You / Them / Speaker N). See [NOTE-FORMAT.md](NOTE-FORMAT.md).

### [0.41.0] - 2026-12-11

#### Added
- **Trim the start of a recording, not just the end.** The Trim window gets a
  green start marker (drag it on the waveform, use its slider, or **Set to
  playhead**) next to the red end one, so small talk before the meeting began can
  be cut as well as a recording you forgot to stop. Both tracks keep only the part
  between the markers, the note's duration follows, and the meeting is
  re-transcribed and summarized - so transcript times count from the new start
  (the times on your own notes stay as you wrote them). Matches the Windows app.

#### Changed
- **The vocabulary hint now reaches the summary too.** It used to be only a hint
  for whisper, so a name or term the transcript still misheard stayed misspelled
  in the notes - and with the experimental Parakeet engine, which takes no hint,
  it was ignored entirely. The summary model now gets it as the correct spellings
  to use (in every pass of a long meeting), and for Parakeet transcripts is also
  told that English terms may appear in Cyrillic ("піродії" for PRD) and should be
  written in their usual form.

### [0.40.0] - 2026-08-21

#### Added
- **Personal notes during a meeting.** A field under the Record button takes a
  line at a time while you're recording; each one is stamped with the meeting
  clock (`- [12:04] ask about the budget`) and written straight into the note's
  new `## My notes` section, so nothing is lost if the app or the Mac goes down
  mid-meeting. The menu bar gets **Add a Note…** while recording, which brings the
  window up with the cursor already in the field. Afterwards, a **My notes** tab
  on the meeting makes the same section editable.
  Your notes live under the title, above the summary, and are **never** rewritten
  by the app: re-generating a meeting replaces what the model wrote and carries
  your section across untouched. They're also handed to the summary model as your
  own emphasis (they were never spoken, so they aren't in the transcript), so the
  summary and action items reflect what you flagged. See
  [NOTE-FORMAT.md](NOTE-FORMAT.md).
- **Experimental: Parakeet transcription engine.** Settings → General →
  Experimental features → **Parakeet transcription engine** transcribes with
  NVIDIA's Parakeet TDT 0.6B v3 instead of whisper. It covers 25 European
  languages (Ukrainian, Russian and English among them) and is **about 10× faster
  than whisper large-v3** - a 10-minute track takes ~10-15 s on an M1 Max - with
  similar quality on plain speech. Known trade-off: English terms inside
  Ukrainian speech come out in Cyrillic ("PRD" → "піродії"), where large-v3 keeps
  them in Latin, and the vocabulary hint isn't used. The model (~670 MB) is
  downloaded from the new **Parakeet engine** section of the Transcription tab;
  until it's there, or when a meeting is pinned to a language Parakeet doesn't
  cover, transcription falls back to whisper. Under the hood each track is cut
  into ≤15 s speech chunks by Silero VAD (Parakeet drops sentences on longer
  input and has no speech detector), hesitations ("uh", "um", "mm-hmm") and
  laugh-only chunks are dropped, and the result feeds the same echo removal,
  You/Them merge and speaker recognition as whisper.
  **Unsure chunks go to whisper.** Parakeet reads a language it doesn't know as
  confident-looking nonsense (an English-heavy sentence inside Ukrainian came out
  as "Factory work, discovery, and the main model device may put them."), so each
  chunk's token log-probabilities are checked: a chunk read unsurely is re-read by
  your regular whisper model (all such chunks stitched into one file, so whisper
  loads once), a short unsure sound is dropped, and if most of a track is unsure
  whisper transcribes that whole track. On our test meetings that's ~2-10% of
  chunks, and the note's `model` then reads e.g.
  `parakeet-tdt-0.6b-v3-q8_0 + large-v3`. The helpers - our own small
  `parakeet-json` (Parakeet with per-token log-probabilities, `native/parakeet-json`)
  and `whisper-vad-speech-segments` - are built from whisper.cpp v1.9.5 by the new
  `scripts/build-parakeet.sh` and bundled; the main `whisper-cli` stays on v1.8.6.

### [0.39.2] - 2026-09-01

#### Fixed
- **Renaming a meeting while it was being processed left two notes.** The
  destination note was resolved once, before transcription started, and written
  minutes later - so renaming the note in the meantime made the finished run
  recreate the pre-rename filename, leaving the vault with two notes for one
  recording: the renamed one still holding the placeholder, and a duplicate under
  the old name holding the summary. The note to write into is now re-resolved
  immediately before every write, in recording, re-generate and compress alike.

### [0.39.1] - 2026-08-17

#### Fixed
- **The meeting title was invisible on macOS 26.** The title row shares one line
  with the action buttons, and Tahoe's bordered buttons are wide enough that the
  editable title field collapsed to an invisible sliver in a normal-width window -
  the text cursor still appeared over it, but there was no title to see (it came
  back only when the window was stretched to full width). The actions are now
  borderless icons with a fixed size, and the title field keeps a minimum width
  and layout priority, so the title stays readable at any window size.

### [0.39.0] - 2026-08-14

#### Added
- **Notes record which model wrote the summary.** New `summary_model:` frontmatter
  key holding `provider/model` (e.g. `ollama/llama3.1:8b`,
  `claude/claude-opus-4-8`), so summary quality is comparable across engines on a
  real archive - until now the note kept the whisper model (`model:`) but nothing
  about the summary engine, and both are settings that change over time. Written
  only when a summary was actually produced, and never contains the API key. A
  re-generate whose summary fails keeps the previous summary *and* its
  `summary_model`, so the note never credits an engine for text it didn't write.
  Documented in [NOTE-FORMAT.md](NOTE-FORMAT.md) (which was also missing the
  existing `model:` key).

### [0.38.4] - 2026-08-13

#### Fixed
- **Transcription no longer fails with a dyld crash on macOS 14 and 15.** The
  bundled `whisper-cli` was compiled without an explicit deployment target, so
  it inherited the build machine's OS as its minimum (macOS 26 for the 0.38.3
  release) and *strongly* linked Metal classes newer than the app's own 14.4
  minimum. On an older Mac the binary launched and then died at load time -
  `whisper-cli exited 6: dyld: Symbol not found: _OBJC_CLASS_$_MTLResidencySetDescriptor`
  (macOS 15+) - surfaced in the app as a "Failed:" message with no transcript.
  `scripts/build-whisper.sh` now passes `-DCMAKE_OSX_DEPLOYMENT_TARGET=14.4`, so
  those classes are weak-linked and ggml's existing `@available(macOS 15.0, *)`
  guards take the fallback path. The script also verifies `minos` after building
  (and rejects a stale cached binary) so a mismatch can't reach a release again.

### [0.38.3] - 2026-07-28

#### Fixed
- **Speaker recognition no longer mis-parses output with Windows line endings.**
  The diarizer's span parser split on single characters, but `\r\n` is one
  character in Swift, so CRLF output collapsed into a single bogus speaker span.
- **Compressing audio can never encode a track onto itself.** Already-compressed
  `.m4a` tracks are skipped, and the encoder refuses a source/destination match -
  the same class of defect that could delete Windows recordings.

#### Added
- **A unit-test suite for the app and the capture engine** (`swift test`, also run
  in CI): transcript merge and cross-track echo removal, speaker-span parsing and
  relabeling, summary chunking and engine guards, note format and frontmatter,
  vault listing/rename/delete, audio retention, trimming, settings and feature
  flags, and the processing-time estimator.
- **Integration tests that run the real flows end to end** - re-generate, compress,
  trim-then-re-generate, stop-in-flight - over a temporary vault, with only the
  whisper CLI and the summary engine substituted (a real child process and a real
  local HTTP server). Non-UI coverage is now 49%, with the recording controller at
  59% and the transcription path at 89%.
- **A release checklist** (`docs/RELEASE-CHECKLIST.md`) covering what no test can:
  real capture, permissions, the menu bar, and cross-platform note compatibility.

### [0.38.2] - 2026-07-24

#### Fixed
- **The Trim window now closes when you confirm a trim.** Confirming "Trim &
  Re-generate" used to leave the window open with only Cancel usable; it now closes
  and hands off to the meeting's normal processing bar. (The Trim window is a
  value-based window, so its dismiss needs the meeting id to match.)

### [0.38.1] - 2026-07-22

#### Fixed
- **The "update available" bar no longer overlaps the meeting list and note.** It
  was added as a safe-area inset on the split view, which floated it over the
  content; it's now a proper row above the window so it pushes everything down.
- **No more duplicate notes for one recording.** Renaming a meeting while it was
  still recording (or processing) could leave you with two notes for the same
  audio - one with the summary, one with only the transcript. Finalize now writes
  back to the note it has been tracking for that recording, falling back to the
  audio link only if needed, instead of spawning a fresh note when a re-scan
  transiently missed the renamed placeholder.
- **Renaming a note now updates its `# ` heading too.** The in-note title used to
  keep the old "Meeting &lt;timestamp&gt;" text after a rename, which then leaked
  into re-generated notes and made duplicates hard to tell apart.

### [0.38.0] - 2026-07-16

#### Added
- **Playhead on the Trim loudness diagram.** The diagram now shows a moving line
  that follows playback, so the audio position is aligned with the loudness bars.
  Clicking anywhere on the diagram seeks playback to that spot (to listen around
  the cut); the cut point is now placed by dragging the red marker.

#### Changed
- **The "Are you in a meeting?" prompt now dismisses itself after 6 seconds**
  instead of 30, so an ignored prompt clears out of the way quickly.

### [0.37.1] - 2026-07-10

#### Fixed
- **Repetition loops in long transcripts.** Whisper conditions each 30-second
  window on the text it already decoded; on long recordings one repeated sentence
  could feed back into the decoder and replace the rest of the transcript with the
  same phrase over and over. Transcription now runs with context conditioning
  disabled (`-mc 0`), which eliminates the loop while keeping the content intact
  (verified against a 70-minute recording that previously looped for an hour).

### [0.37.0] - 2026-07-07

#### Added
- **Loudness diagram in the Trim window.** The trim screen now shows a compact
  waveform-style strip of the recording's loudness over time: quiet stretches are
  dimmed so the spot where the meeting actually ended (sound dies down, but the
  recording keeps going) stands out at a glance. The part that would be removed is
  tinted red, and clicking or dragging on the diagram places the cut point directly.

### [0.36.1] - 2026-07-07

#### Fixed
- **Trim window now closes after confirming a trim.** Confirming "Trim & Re-generate"
  left the trim window open in a dead state (player unloaded, every control except
  Cancel disabled) because the dismiss call from inside the confirmation dialog only
  closed the dialog. The confirm action now closes the window itself; the trim ran
  fine either way.

### [0.36.0] - 2026-07-07

#### Added
- **Trim recording.** For meetings where you forgot to stop recording (and the file
  ends with unrelated audio), a new scissors button in the meeting's toolbar opens a
  dedicated Trim window: listen with the built-in player, place the cut point (slider
  or "Set to playhead"), and trim. Both tracks (mic + system, WAV or compressed m4a)
  are shortened in place - each replaced atomically only after the shortened copy is
  fully written - and the note is then re-transcribed and re-summarized from the
  shorter audio, so the summary no longer includes the after-meeting noise.

### [0.35.0] - 2026-07-03

#### Fixed
- **Compress button no longer appears while a meeting is still processing.** Because
  compression is the last pipeline step (transcribe → summarize → compress), a long
  meeting's note showed a Compress button for the minutes before its audio was
  compressed - making it look like auto-compression hadn't run. It now shows only
  when a meeting is idle and still has uncompressed WAVs (a genuinely interrupted or
  failed recording); normal processing compresses at the end as before, with the
  progress bar reporting it.

### [0.34.0] - 2026-07-02

#### Changed
- **Meeting-detected prompt is now a desktop card, not an in-app banner.** When
  another app starts using your microphone, a floating "Are you in a meeting?" card
  (Start meeting notes / Not now) now appears at the **top-center of your screen**,
  over whatever app you're in - so you actually see it during the call instead of
  only inside this app's window. It doesn't steal focus and auto-dismisses if
  ignored. Detection remains microphone-based (a real call uses your mic), which
  avoids false alarms from things like a YouTube video.

### [0.33.0] - 2026-06-30

#### Fixed
- **Re-generate no longer wipes a good summary when summarization fails.** If the
  summary step errored or returned nothing - e.g. a local model timing out while the
  CPU was overloaded - Re-generate used to overwrite the note with an *empty* summary
  and still report "✅ Re-generated", silently losing the previous summary. Now a
  failed summary is reported honestly ("⚠️ summary failed…") and the note keeps its
  existing summary instead of being cleared; only the transcript is refreshed. New
  recordings likewise surface the failure ("⚠️ Saved … - summary failed. Re-generate
  to retry.") instead of a false success. An empty model response is treated as a
  failure too, not a valid (blank) summary.

### [0.32.0] - 2026-06-30

#### Added
- **Notion-style floating meeting prompt.** When a meeting is detected while you're
  in another app, a small floating card now appears over your screen - "Are you in a
  meeting?" with **Start meeting notes** / **Not now** - instead of a plain system
  notification. It's non-intrusive (doesn't steal focus) and auto-dismisses if
  ignored. The in-app banner still covers the case where this app is in front.
- **Optional calendar confirmation (EventKit).** New Settings → Recording toggle,
  "Use my calendar to confirm meetings" (off by default). When on, the prompt only
  fires during a real scheduled event and names it in the card ("'Standup' is on your
  calendar right now") - cutting false "are you in a meeting?" nudges from incidental
  mic use. Calendar access is requested only when you turn this on.

### [0.31.0] - 2026-06-29

#### Added
- **Auto-stop a recording you forgot to stop.** A recording no longer runs forever
  if you end the meeting but forget to click Stop. It stops on its own - and then
  transcribes/summarizes as usual - when the call goes silent (both tracks quiet) for
  a configurable number of minutes (default 10), when your Mac sleeps or the screen
  locks, or after a 4-hour safety cap. A notification tells you when it happened. The
  whole behavior is a single checkbox in Settings → Recording ("Auto-stop a recording
  I forgot to stop"), with the silence window adjustable; turn it off for fully manual
  recording.

### [0.30.0] - 2026-06-26

#### Added
- **Built-in meeting audio player.** Listen to a recording without juggling its two
  files - the mic ("You") and system ("Them") tracks are mixed into one timeline and
  played through a single transport in the meeting detail view: play/pause (Space),
  back-to-start, jump ±15 s, and a clickable position bar you can scrub to any second.
  A speed menu offers 0.5×, 1×, 1.5×, 2×, 3×, and 5× with pitch correction so voices
  stay intelligible. Works with both the original WAVs and compressed m4a tracks.

### [0.29.0] - 2026-06-26

#### Added
- **More meeting languages in the record-panel picker.** Added Polish, Croatian, and
  Spanish (Argentina) alongside Auto-detect, English, and Ukrainian. As with any
  non-English language, transcription needs a multilingual model (not the `.en`
  variant).
- **`model:` recorded in note frontmatter.** Each transcribed note now records which
  whisper model produced it (e.g. `model: large-v3-turbo`), so a garbled transcript
  is traceable to the model used rather than a mystery.

#### Fixed
- **Cross-track echo removed from transcripts.** In-person and speakerphone meetings
  capture the same room on both the mic ("You") and system ("Them") tracks, so every
  utterance was transcribed twice and the merged transcript came out doubled and
  mislabeled. Near-duplicate segments that overlap in time are now collapsed to the
  fullest copy. The pass is conservative - it only drops words already carried by a
  kept segment, so no content is lost, and genuine remote meetings (different audio
  per track) are unaffected.
- **Per-language model override now applies under Auto-detect.** When the meeting
  language was left at `auto`, a configured override (e.g. large-v3-turbo for
  Ukrainian) was silently ignored and transcription fell back to the weaker default
  model - producing garbled, hallucinated transcripts on non-English audio. With a
  single override configured, it's now honored for `auto` too.

### [0.28.0] - 2026-06-25

#### Added
- **Native macOS notification on meeting detection.** When another app (Zoom,
  Teams, Meet, FaceTime…) starts using your mic while AI Meeting Notes is in the
  background or hidden, you now get a system notification ("Meeting detected") with
  a **Record** action that starts capture directly. Foreground keeps the existing
  in-app nudge (no double-alert). Respects the "Suggest recording when a meeting is
  detected" toggle, asks for notification permission on first use, and fires once
  per meeting.
- **First-run onboarding in the main window.** Before a notes folder is set, the
  main (detail) area now shows a "Welcome to AI Meeting Notes" prompt with an
  **Open Settings to set up** button, instead of the unhelpful "No meeting
  selected". (The record panel already showed a smaller "choose a folder" banner;
  this makes the central area guide first-time users too.)

### [0.27.1] - 2026-06-24

#### Added
- **"Compress audio" button** on a meeting whose recording is still uncompressed
  WAV. It transcodes the tracks to AAC `.m4a` in place and updates the note's audio
  embeds - **without re-transcribing** (fast, and the transcript is untouched). A
  direct way to shrink older, high-quality recordings. Re-generate is now purely
  re-transcription and never changes the audio.

### [0.27.0] - 2026-06-24

#### Added
- **Audio storage options after transcription.** A new Settings → Recording
  control - **Audio after transcription**: *Compressed (recommended, default)*,
  *Best quality (keep original WAV)*, or *Delete (text only)*. Compressed transcodes
  the two tracks to small AAC `.m4a` files (~10× smaller) via afconvert and updates
  the note's audio embeds; Delete removes the audio and notes "_Audio removed after
  transcription_" in the meeting. Re-generate and the meeting list keep working with
  either format; only Delete forgoes re-listen/Re-generate (it's an explicit opt-in).
  Audio-only recordings (transcription off) are never touched.
- **Ollama: detect state, guide setup, and download models in-app.** The Summary
  tab now checks whether Ollama is **running**, **installed but not running**, or
  **not installed**, and shows the right next step for each: a **Download Ollama**
  link (ollama.com) when absent, an **Open Ollama** button when it's installed but
  stopped, or the model controls when it's running. You can now **download a model
  from inside the app** - a model picker (recommended size for your Mac first) + a
  Download button with a progress bar, mirroring the whisper-model download in the
  Transcription tab - instead of running `ollama pull` in a terminal. The
  summarize-time error also now
  distinguishes "not installed" from "not running" instead of always saying
  "install it".
- **Update notifications.** The app checks GitHub Releases on launch (throttled to
  once a day) for a newer macOS version and, when one exists, shows a slim
  "Version X is available - Download" bar at the top of the window (dismissible
  until the next version). Settings → About also has a manual **Check for updates**
  button. Privacy-safe: a single outbound request to the public GitHub API, no
  telemetry, and nothing auto-installs - the Download button just opens the
  release page.

#### Fixed
- **No silent failure when no notes folder is set.** If you click Record before
  choosing a notes folder, the record panel now shows a clear "Choose a notes
  folder to start" banner with an **Open Settings** button, and the Record button
  is disabled until a folder is set - instead of doing nothing with only a small
  status line. Also reworded the prompt away from "Obsidian vault" (any folder
  works; Obsidian is optional).

#### Changed
- **Each process owns its Settings tab.** The on/off toggle for transcription now
  lives on the **Transcription** tab and the summary toggle on the **Summary** tab,
  each next to that process's own settings - instead of both being bundled in a
  shared "Processing steps" section under General. Cleaner separation; no behavior
  change.
- **Accurate "time left" on the first run.** The processing ETA now extrapolates
  from live transcription progress once it's underway, instead of relying only on
  the per-model estimate (which isn't calibrated until you've processed at least
  one meeting). Previously a first-run transcription could show "finishing…" for
  minutes; now it shows a real, shrinking estimate from the start.
- **Removed "Obsidian" wording from Settings.** The Storage section, folder field,
  and folder-picker no longer say "Obsidian vault" - they just refer to a notes
  folder (any folder works), with a one-line hint that meetings are saved as
  Markdown there. Existing saved folders are unaffected.

### [0.26.1] - 2026-06-24

#### Added
- **One-command release.** `scripts/make-dmg.sh --release` now publishes a
  GitHub Release (tag `v<VERSION>`) with the notarized DMG attached under the
  stable name `AI-Meeting-Notes.dmg` - the filename the landing page's download
  button points at via `/releases/latest/`. Refuses to release a non-notarized
  DMG; updates the asset in place if the release tag already exists.

### [0.26.0] - 2026-06-21

#### Changed
- **Feature-flag system for experiments.** Experimental features are now driven
  by a small catalog of flags (`FeatureFlag`) instead of one-off booleans. Each
  flag's on/off state lives in `featureFlags` and only takes effect when
  Experimental mode is on; the Settings UI renders a toggle (with description and
  a dependency/availability note) for every flag automatically. Adding a new
  experiment is now one enum case. Speaker recognition is the first flag, and its
  on/off moved to General → Experimental features (its speaker-count config stays
  in the Transcription tab). The legacy `recognizeSpeakers` setting is migrated
  automatically.
- **Refactor: summary prompts extracted.** The baked-in per-model summary prompts
  moved out of `AppSettings` into a dedicated `SummaryPrompts` file, leaving the
  settings type focused on persisted state.
- **About: trimmed personal links.** The About tab now shows only the project
  GitHub link; the personal Website and LinkedIn links were removed.

### [0.25.0] - 2026-06-21

#### Added
- **Experimental mode.** A master switch in Settings → General → "Experimental
  features" that gates new, in-development R&D features. Off by default, so the
  regular experience is unchanged; speaker recognition (and future experiments)
  only appear and run when it's on.
- **Per-meeting speaker count.** When speaker recognition is on, you can set how
  many remote speakers are on the call instead of relying on auto-detection
  (which is unreliable on real, mixed/compressed meeting audio - verified on a
  real daily sync where auto-detect found 70+ "speakers"). The count is stored
  per meeting in the note's `speakers:` frontmatter, can be set before recording
  (record panel) or corrected on an existing meeting and applied via
  Re-generate, and is passed to sherpa-onnx as a fixed cluster count.

#### Changed
- Speaker recognition is now gated behind Experimental mode (it was previously
  always visible in the Transcription tab).

### [0.24.0] - 2026-06-21

#### Added
- **Per-stage processing controls.** Settings → General → "Processing steps" now
  has explicit toggles for each step after a recording stops: **Transcribe
  meetings** and **Generate summary & action items**. Audio is always saved; you
  can keep audio-only, transcript-only, or the full transcript + summary.
- **Availability gating with notes.** Each toggle is disabled when its
  dependency is missing, with an inline explanation - e.g. transcription is
  unavailable until a whisper model is downloaded, and summary generation is
  unavailable (and noted) when no local Ollama model is selected or no Claude API
  key is set. The summary step also requires transcription to be on.

#### Changed
- Removed the summary engine **"None"** option; turning summaries off now lives
  in the new Processing steps section (existing "None" setups are migrated to the
  toggle automatically).

### [0.23.0] - 2026-06-21

#### Added
- **Recognize speakers (experimental).** Optionally splits the remote side of a
  call into separate speakers - "Them 1", "Them 2", … - instead of a single
  "Them". Runs sherpa-onnx speaker diarization (segmentation + speaker
  embeddings + clustering, all native/offline) on the **system-audio track**
  only; your own mic stays cleanly "You". Whisper's system-track segments are
  relabeled by time overlap with the detected speaker spans. Off by default;
  enable it under Settings → Transcription. The toggle stays disabled until the
  binary + models are installed via `scripts/setup-diarization.sh`. Accuracy
  varies with audio quality and overlapping speech, and it adds processing time.

#### Fixed
- **Map-reduce was triggering too early and hurting coverage.** The char→token
  estimate was off (Cyrillic ≈ 3.4 chars/token), so meetings that fit a single
  pass were being chunked, which dropped content. Raised the threshold to ~90k
  chars (genuinely long meetings only) and enlarged chunks. Also pinned summary
  section headings to English so localized headings don't break section rendering.

### [0.22.0] - 2026-06-20

#### Added
- **Map-reduce summarization for long meetings.** Transcripts over ~40k chars are
  chunked (~24k each), summarized per chunk, then combined into the final summary
  - so coverage stays even on long meetings and smaller models can handle them.
  The model stays loaded between chunks and unloads after the final pass.

### [0.21.4] - 2026-06-20

#### Changed
- **Clear message when Ollama isn't installed/running.** Recording and
  transcription work without Ollama (only the AI summary needs it); if Ollama is
  unreachable, the summary is skipped with an actionable message (install from
  ollama.com + `ollama pull …`, or switch the Summary engine to Claude/None)
  instead of a raw network error.

### [0.21.3] - 2026-06-20

#### Changed
- **Free the summary model after use.** The Ollama request now sends
  `keep_alive: 0`, so the model is unloaded from memory right after summarizing
  instead of staying resident (Ollama's 5-minute default) - less idle RAM/heat
  between meetings.

### [0.21.2] - 2026-06-20

#### Changed
- **Record panel shows which meeting is processing.** During transcription/
  summarization the sidebar panel now displays the meeting's name above the
  progress bar, so it's clear what's being (re)generated.

### [0.21.1] - 2026-06-19

#### Fixed
- **Processing bar showed on the wrong meeting.** While one meeting was
  regenerating, selecting a different meeting also displayed the progress bar.
  The busy state is now scoped to the meeting actually being processed
  (`controller.activeID == meeting.id`).

### [0.21.0] - 2026-06-19

#### Added
- **Hardware-based model recommendations.** Settings now suggests a whisper model
  (Transcription) and a local summary model (Summary) sized to your Mac's RAM -
  e.g. `large-v3` + `qwen2.5:14b` on 32 GB, `large-v3-turbo` + `qwen2.5:7b` on
  16 GB - with the `ollama pull` command to copy. On low-RAM Macs it points to
  Claude for best quality without local memory limits.

### [0.20.2] - 2026-06-19

#### Fixed
- **Prompt improvements had no effect for some users.** A legacy `summaryPrompt`
  setting was migrated onto the active model on every launch, silently shadowing
  the (much-improved) built-in prompts - so summaries stayed 2-section/English no
  matter what. Removed the legacy migration and the stale key; per-model prompts
  now come from the baked defaults unless you explicitly edit one in Settings.

### [0.20.1] - 2026-06-19

#### Fixed
- **Summaries dropping "Topics discussed" / writing in the wrong language.** The
  Qwen prompt now forces every heading (including Topics discussed, with 2-5
  sentences per topic) and the summary language is injected explicitly
  (`{{language}}`) - generic "same language" let the model default to English.
  `noteQualityBaseline` bumped to 0.20.1.

### [0.20.0] - 2026-06-19

#### Fixed
- **Summaries only covered the end of long meetings.** Ollama defaults to a tiny
  context window (~2k tokens) and silently truncates the prompt to its end, so
  long transcripts lost their beginning (and key early decisions/action items).
  We now size `num_ctx` to fit the whole transcript. Verified: a 9.4k-token
  meeting that previously dropped the early "token economy / $250 limit" topic
  now surfaces it, with the right action items.

#### Changed
- Strengthened the Qwen summary prompt: cover the whole meeting evenly, preserve
  amounts/limits/dates/owners, keep names exactly as spoken, and never invent
  dates/numbers (only include a deadline if explicitly stated).

### [0.19.0] - 2026-06-19

#### Changed
- **Better processing time estimate.** The "time left" is now an up-front
  estimate from the audio length × a learned per-model rate (self-calibrating),
  shown counting down from the start - and it covers the summary phase too. This
  replaces the 0.18.0 progress-based ETA, which sat near the end during the
  (opaque) summary step.

### [0.18.0] - 2026-06-19

#### Added
- **Live transcription ETA.** During processing the app now shows an estimated
  time remaining (e.g. `~2m 10s left`), extrapolated from progress and refined
  each second - in the record panel and the meeting's processing bar.

### [0.17.2] - 2026-06-19

#### Changed
- **Copy button is now tab-aware.** On the Summary tab it copies just the
  summary, on Transcript it copies the transcript, on Markdown the full note -
  so you can grab the summary text even when in-place selection is awkward.

### [0.17.1] - 2026-06-19

#### Fixed
- **Empty Summary tab regression from 0.17.0.** The new `## Audio` section
  defeated the fallback that surfaces a heading-less summary, so summaries the
  model wrote under `###`/plain text vanished. The fallback now ignores the
  Audio (and Transcript) sections. Also render `####` headings and numbered
  lists in summaries instead of raw Markdown.

### [0.17.0] - 2026-06-19

#### Added
- **Inline audio in Obsidian.** Notes now embed both tracks in an Audio section
  (`![[… .mic.wav]]` / `… .system.wav`), so Obsidian shows playable audio
  players. The app hides this section (it accesses recordings directly).
- **`tags: [meeting]` frontmatter** for Obsidian tag/Dataview queries (alongside
  the existing `type: meeting`).

#### Changed
- `noteQualityBaseline` bumped to `0.17.0` so notes without the audio embeds/tags
  surface the re-generate prompt.

### [0.16.1] - 2026-06-19

#### Changed
- **`noteQualityBaseline` bumped to 0.15.0.** Notes generated before the VAD
  (0.13), paragraph (0.14), and timeline (0.15) improvements now show the
  "Generated with an older version - Re-generate" prompt.

### [0.16.0] - 2026-06-19

#### Added
- **Search** the meetings list by title or content (sidebar search field).

#### Changed
- **Stable ordering by meeting date/time** (from the note's frontmatter) instead
  of file modification time, so re-transcribing a meeting no longer moves it to
  the top of the list.

### [0.15.0] - 2026-06-19

#### Added
- **Transcript timeline.** Each turn/paragraph is now timestamped (`[m:ss]` from
  the meeting start), so you can see when - and who - said something. The app
  shows the times in a left gutter beside the speaker; the markdown note carries
  them inline. Applies to new transcripts and re-generations.

### [0.14.0] - 2026-06-19

#### Changed
- **Readable transcripts.** Long monologues are now broken into paragraphs (on
  speech pauses and at sentence boundaries) instead of one giant block. In the
  app, continuation paragraphs are indented under the speaker. Applies to new
  transcripts and re-generations.

### [0.13.1] - 2026-06-19

#### Fixed
- **Deleting a meeting no longer removes audio another note still uses.** Audio
  tracks are deleted only when no remaining note references that recording -
  preventing data loss when an older duplicate note shared the same audio.

### [0.13.0] - 2026-06-19

#### Added
- **Voice Activity Detection (VAD).** A small Silero VAD model is now bundled and
  used during transcription, plus `--suppress-nst`. This skips non-speech regions
  so whisper no longer hallucinates phrases like "Дякую за перегляд!" on silence,
  and it noticeably improves real transcription quality.
- **Default model is now a dropdown** of downloaded models (like the per-language
  setting), instead of a free-text path field.

#### Fixed
- **Renaming a meeting while recording created a duplicate note.** On finish, the
  recording now updates the (possibly renamed) note by matching its audio link,
  instead of recreating the original filename.

### [0.12.1] - 2026-06-19

#### Fixed
- **Empty Summary tab when the model skipped section headings.** If a summary
  came back as plain text without `## ` headings, the Summary tab showed nothing
  (while the Markdown tab showed the text). That leading content is now surfaced
  as a Summary section so it's always visible.

### [0.12.0] - 2026-06-19

#### Added
- **"Best quality for Ukrainian" preset** (Settings → Transcription → Quick
  setup). One click sets the language to Ukrainian and pins the `large-v3` model
  for it, downloading large-v3 first if it isn't present.

### [0.11.0] - 2026-06-19

#### Added
- **Vocabulary hint for transcription.** A new optional field (Settings →
  Transcription) is passed to whisper as an initial prompt (carried across the
  whole recording) to improve spelling of participant names, product/company
  names, jargon, and to reinforce the spoken language - especially helpful for
  Ukrainian.

### [0.10.0] - 2026-06-19

#### Added
- **Tuned Qwen prompt.** Qwen models (`qwen2.5` / `qwen3`) now get a dedicated
  strict prompt instead of the generic fallback. On messy speech-recognition
  transcripts the generic prompt made Qwen refuse or go chatty; the tuned prompt
  forbids that and enforces the four-section format with unchecked action-item
  boxes.

#### Fixed
- Generic fallback prompt said "three sections" but listed four; corrected to
  four, and hardened against refusals/preamble.

### [0.9.0] - 2026-06-18

#### Added
- **Menu bar item.** A status-bar icon reflects state at a glance (idle /
  recording / processing / meeting-detected) and its menu offers one-click
  Start/Stop, the "meeting detected" nudge, Open window, and Quit - so you can
  control recording even when the main window is closed or behind your call.

### [0.8.0] - 2026-06-18

#### Added
- **"Meeting detected" suggestion.** When another app (Zoom, Teams, Google
  Meet, FaceTime…) starts using your microphone, the record panel shows a
  gentle "Start recording?" nudge with Record / dismiss buttons. Detection uses
  Core Audio (`kAudioDevicePropertyDeviceIsRunningSomewhere`) - no new
  permissions - and **never records on its own**. Toggle in Settings → General
  (on by default).

### [0.7.1] - 2026-06-18

#### Changed
- **Tuned the default Llama prompt.** Replaced the placeholder `llamaPrompt`
  with a proper plain-instruction prompt (fixed "three"→"four" sections, You/Them
  roles, stronger no-preamble and no-invention rules) so Llama-family models
  reliably produce all four sections.

### [0.7.0] - 2026-06-18

#### Added
- **Bundled whisper.cpp** - the app now ships a self-contained, native
  `whisper-cli` inside the bundle (`Contents/Resources/whisper-cli`), so there's
  no longer any need to `brew install whisper-cpp`. Built statically and signed
  by `scripts/build-whisper.sh` (pinned to whisper.cpp v1.8.6); the transcriber
  prefers the bundled binary and only falls back to Homebrew/system paths for
  CLI and dev use.

### [0.6.1] - 2026-06-18

#### Added
- **Website link** (sergb.com) in the About tab, alongside GitHub and LinkedIn.

### [0.6.0] - 2026-06-18

#### Added
- **Model descriptions** under the download picker: size, speed/accuracy, and
  whether each model is multilingual or English-only (`.en`).
- **About tab links** to the project's GitHub and to the author's LinkedIn.

#### Changed
- **Taller summary-prompt editor** (min 300pt) so long prompts are easier to edit.

### [0.5.0] - 2026-06-18

#### Added
- **Per-language model is now a dropdown** of the whisper models you've
  downloaded (scanned from `~/models`), instead of typing a file path. A
  not-downloaded path still shows, marked "(missing)".

#### Changed
- **Settings is now tabbed** - General, Transcription, Summary, and About -
  instead of one long scrolling form.

### [0.4.2] - 2026-06-18

#### Changed
- Language picker limited to **Auto-detect, English, and Ukrainian** (also
  narrows the per-language model override options in Settings to match).

### [0.4.1] - 2026-06-18

#### Fixed
- **Missing summary sections** (e.g. *Topics discussed* not appearing): Ollama
  summarization now runs at `temperature: 0`, so the model deterministically
  emits every required section instead of occasionally dropping one.

### [0.4.0] - 2026-06-18

#### Added
- **Note version stamping**: each meeting note records the app version that
  generated it (`app_version` in the frontmatter).
- **Outdated-note prompts**: when a note was generated by a version older than
  the current quality baseline (`noteQualityBaseline`), the meeting shows a
  "Generated with an older version" banner with a one-click **Re-generate**
  action, and a ✨ marker appears on its row in the list. Bump
  `noteQualityBaseline` in a release whenever generated-note output changes.

### [0.3.2] - 2026-06-18

#### Changed
- **Topics discussed** now renders each topic as a larger, clearly separated
  block - numbered badge, prominent heading, accent bar, and a tinted
  background - so topics stand apart from the summary prose.

### [0.3.1] - 2026-06-18

#### Changed
- Meeting duration is now shown in plain words (e.g. `10 min 10 sec`,
  `1 hr 5 min 0 sec`) instead of a `mm:ss` clock format.

### [0.3.0] - 2026-06-18

#### Added
- **Per-language whisper models**: assign a specific model to a language (e.g.
  `large-v3` for Ukrainian) in Settings. Meetings in that language use the
  assigned model; all others fall back to the default model path.
- **`large-v3`** added to the in-app downloadable model list (full large model,
  alongside `large-v3-turbo`).

### [0.2.0] - 2026-06-18

#### Added
- **Meeting-language picker** on the record panel for better transcription
  quality; whisper is pinned to the chosen language instead of auto-detecting.
- **Topic blocks** in the summary: *Topics discussed* now renders each topic as
  an accent-barred block with a heading and 1-3 paragraphs/bullets.
- **Total meeting duration** stored in the note frontmatter and shown in the
  meetings list and meeting header.
- **State-aware row icons** distinguishing recording, processing, and idle
  meetings.

#### Changed
- Clicking **Record** now creates and selects a new meeting in the list
  immediately, so it's no longer confused with a previously highlighted note.
- Russian removed from the language options.

### [0.1.0] - 2026-06-18

First release of the standalone macOS app.

#### Added
- **Zero-setup capture** of system audio **and** microphone via Core Audio
  process taps - no virtual audio device or Multi-Output Device. The two sides are
  recorded as **separate tracks** (works with Bluetooth output).
- **Local transcription** via `whisper.cpp`, with **automatic language detection**
  using a multilingual model.
- **"You vs. Them" diarization** derived from the separate tracks (no model).
- **AI summary** with four sections - *Short summary*, *Summary*,
  *Topics discussed*, *Action items* - via a local **Ollama** model or the
  **Claude API**, with **per-model prompts**.
- **Meetings library**: sidebar list + tabbed detail (**Summary / Transcript /
  Markdown**), written into your **Obsidian vault**.
- **Rename**, **re-generate**, and **delete** meetings; **copy** a note as Markdown.
- Live **System/Mic level meters**, a determinate **progress bar** + elapsed time,
  and **stop/cancel** processing (cancelled recordings stay re-generatable).
- **In-app whisper model download**; configurable storage folder, model, language,
  and summary engine/prompt.
- App **icon** and a signed **`.dmg`** build with Developer ID + notarization hooks.

---

## Windows app

### [0.21.0] - 2026-12-29

#### Added
- **Recognize speakers (experimental).** Tells the other participants apart by voice:
  `Them 1`, `Them 2`… instead of one `Them`. Switch it on in **Settings → Advanced**, which
  downloads two models (46 MB). Everything runs on this PC, after the transcription.
- **Name the speakers.** The **Speakers** button on a meeting shows who said what and takes
  their names. A name replaces the label in the transcript and the summary, is added to the
  participants, and stays when you re-generate. If voices were split wrongly, say how many
  people there were and re-generate.
- **Remember voices**, a separate switch, off by default. Tick a person when naming them, and
  other meetings, new and old, suggest them: "Them 1 sounds like Olena". **Yes** puts the name
  in the transcript, the summary and the participants. **Settings → Advanced** lists the people
  remembered: **Rename** also changes the meetings where they speak, **Forget** removes the voice.
  A voice print can identify somebody, so ask for their consent. Prints are kept only for people
  you ticked, on this PC, encrypted for your Windows account.

#### Changed
- **Transcribe on the graphics card** can be clicked right away. It was greyed out until you had
  run **Test this PC**, which looked broken. Now switching it on tests the card first, with
  a spinner and progress, then turns it on or says why the card can't be used.

### [0.20.0] - 2026-12-29

#### Added
- **Transcribe on the graphics card (experimental).** Works with NVIDIA, AMD and Intel
  cards and makes the most accurate model, `large-v3`, practical on a powerful laptop. Off
  by default, and available only after the test below has seen your card recognize speech
  correctly; then **Use these models** or **Settings → Advanced** switches it on. On a
  laptop with two graphics chips the stronger one is used. If the card fails or returns
  nothing, the processor transcribes the meeting instead, and the app says so.
- **Test this PC**, in Settings. Times speech recognition with and without the graphics
  card, and your summary model if Ollama has it, then recommends models and says how long an
  hour's meeting should take. **Use these models** selects them; **Copy report** copies the
  hardware and speeds (nothing about your meetings) to send along with feedback.
- The time an hour's meeting takes starts as an estimate from a small model. After real
  meetings the test goes by how long those took.

#### Changed
- After the test, the summary model is recommended by the graphics card's memory, not
  just the PC's.

### [0.19.0] - 2026-12-29

#### Changed
- **Settings are much shorter.** Everything needed day to day is on one page: notes folder,
  microphone, recording, speech model and summary. The rest is under **Advanced** at the
  bottom: subfolder, model per language, vocabulary hint, summary prompt, theme, smart
  search and the diagnostic log.
- **One list for models.** Speech and summary models are picked from a single list, with a
  **Download** button next to a model you don't have yet.

#### Removed
- The **Transcribe recordings** switch: recordings are always transcribed.
- The number of minutes for auto-stop: it's always 10 minutes of silence.
- The **Ollama URL**: the app uses Ollama on this PC. If yours runs on another computer,
  summaries need Ollama here or Claude.

### [0.18.0] - 2026-12-29

#### Added
- **Choose participants from a list.** The arrow next to the Participants field lists
  everyone from your other meetings: tick names instead of typing them again. It works
  while recording, under a meeting's title and when importing audio.

#### Fixed
- **Transcription works again after updating from 0.17.2 or earlier.** It failed with
  "An error occurred trying to start process ... whisper-cli.exe": since 0.17.3 the app
  installs in a different folder, but Settings still pointed to the old one. The app now
  always uses the copy it comes with. Recordings that failed this way are kept: select the
  meeting and click **Re-generate**.
- **Transcription works on PCs without the Microsoft Visual C++ runtime.** The app now
  comes with the files `whisper-cli.exe` needs from it.

#### Changed
- If the speech recognition program is missing or blocked, for example by an antivirus,
  the message now says so and what to do.

#### Removed
- **The `whisper-cli.exe` path in Settings.** There is nothing to set up there any more.

### [0.17.5] - 2026-12-28

#### Changed
- **The portable zip's file name now includes its version**, for example
  `AI-Meeting-Notes-Windows-0.17.5.zip`, the same as the installer.

### [0.17.4] - 2026-12-28

#### Changed
- **The installer's file name now includes its version**, for example
  `AI-Meeting-Notes-Setup-0.17.4.exe`. A new download no longer ends up as
  `AI-Meeting-Notes-Setup (1).exe` next to an older copy, so it's clear which one to run.

### [0.17.3] - 2026-12-28

#### Fixed
- **Setup no longer stops at the start with "Internal error: ShellExecuteEx returned
  hProcess=0".** It now installs for the current user only, in
  `%LOCALAPPDATA%\Programs\AI Meeting Notes`, so it doesn't need administrator rights.
  If an earlier version is installed in Program Files, Setup removes it first. Windows
  asks for administrator rights once for that. Settings, models and notes stay as they are.
  To install for all users, run Setup with `/ALLUSERS`.

### [0.17.2] - 2026-12-23

#### Fixed
- **Setup no longer shows "Internal error: CallSpawnServer: Unexpected response: $0"**
  when it finishes with **Launch AI Meeting Notes** ticked. The app now opens normally
  after installing, without administrator rights.

### [0.17.1] - 2026-12-23

#### Fixed
- **Re-generate no longer erases text it doesn't replace.** With Transcribe or Summarize
  switched off, or no summary engine set up, the note lost the transcript or summary it
  already had. The same happened when no speech was recognized. Now the existing text stays,
  with the name of the model that wrote it, and the status line says what was kept.

### [0.17.0] - 2026-12-23

#### Added
- **Smart search (experimental, off by default).** Finds meetings by meaning as well as by
  words: "budget cuts" also finds the meeting where you reduced marketing spend, even in
  another language. Such meetings are listed under **Related by meaning**, each with the
  passage that fits. Switch it on in Settings → General → Experimental. It uses a small model
  (240 MB download) in Ollama on your computer: about 300 MB of memory, only while reading
  or searching. Each meeting is read once in the background, with pauses, and never while
  recording or processing. Nothing leaves your computer.

### [0.16.0] - 2026-12-22

#### Added
- **Search by participant from the search box.** Typing a name suggests matching
  participants; pick one to see only their meetings. `@ann` finds meetings Ann took part
  in, not ones where she was only mentioned, and can be mixed with other words.

#### Changed
- Search finds notes with all the words you type, in any order, in the title, folder,
  participants, your tags and the note's text. The note's technical properties no longer
  match, so "meeting" doesn't find everything. It also says when nothing was found.

### [0.15.0] - 2026-12-22

#### Added
- **Find meetings by participant.** The people button above the meetings list shows only
  meetings with one person, in the list or in folders; so does clicking a name under a
  meeting's title. It can be combined with search, and works for existing meetings.
- **Participants are also tags**: `person/Bob-Smith` next to `meeting` in the note's
  properties, so Obsidian can search (`tag:#person/Bob-Smith`) and group by them. The tags
  follow the participants. Existing notes get them when you save the participants again
  or re-generate.

#### Fixed
- Re-generating a meeting keeps the tags you added to its note yourself.

### [0.14.0] - 2026-12-22

#### Added
- **Folders for meetings.** Group meetings by client, project or topic, with folders
  inside folders. Switch the sidebar between **List** and **Folders** (a tree), and move
  a meeting by dragging it, from its right-click menu, or with the folder button under
  its title. They are real folders in your notes folder, so Obsidian shows the same
  structure; recordings stay in `recordings/`. The list shows each meeting's folder.
- Meeting notes already in subfolders are now listed. Other notes there are ignored.

#### Fixed
- The Settings window is no longer see-through, and its tabs fit on one row.
- The selected meeting is readable in the list, and Summary / Transcript start at the top.
- The version is shown without the long commit hash after it, also in new notes.

### [0.13.0] - 2026-12-22

Settings catch up with macOS.

#### Added
- **Ollama setup in Settings**: whether it's installed and running, a list of the
  models you have, downloading new ones, and a recommendation for your PC's memory.
- **Help choosing a speech model**: what each one is good for, a recommendation, and
  **Best quality for Ukrainian** (downloads large-v3 and uses it for Ukrainian).
- **The built-in summary prompt is shown and editable**, with **Reset to default**.
- **Subfolder for meetings** inside the notes folder. New installs use `Meetings`;
  after an update your notes stay where they are.
- **Check for updates** and version info under Settings → About.

#### Changed
- Settings are split into General, Transcription, Summary and About, and are saved
  when you close them.
- **Defaults for new installs match macOS**: summaries with Ollama on, audio
  compressed after transcription, auto-stop after 10 minutes. Existing settings are
  kept.
- The Summary engine "None" is gone; turn off **Summarize transcripts** instead.

### [0.12.0] - 2026-12-22

#### Added
- **Formatted Summary and Transcript tabs**: sections, topics, checkboxes, links and
  speaker labels instead of raw Markdown.
- **The meeting list shows what's going on**: a new recording appears at once, with
  its state, duration, and a mark on notes made by an older version.
- **Tray icon shows recording and processing**, and its menu can stop a recording.
- **Live transcription progress**, and a time estimate that learns how fast your PC is.
- **First-run guidance**: what to set up before the first recording.

#### Changed
- **Closing the window keeps the app in the tray** while meeting detection is on, or
  while something is being recorded or processed. Quit from the tray menu.
- Starting the app again brings up the one already running.

### [0.11.1] - 2026-12-22

#### Added
- **A floating "Are you in a meeting?" card** over other windows when a call starts,
  with **Start meeting notes** and **Not now**.

#### Fixed
- **Meeting detection never worked.** An error in it was silently ignored, so neither
  the notification nor the banner ever appeared.
- **Stopping or failing to process a recording no longer loses the meeting.** Its note
  stays in the list, ready to re-generate.
- **Closing the window while recording** no longer ends the app without saving the
  meeting; quitting asks first.
- **Renaming a meeting while it's recorded or processed** no longer leaves two notes.
- **Re-generating and trimming never compress or delete the audio** any more.
- Re-generate, Trim, Compress and Delete can't interfere with a recording in progress.
- **The Claude API key and the Transcribe / Summarize switches are remembered.** The
  key is encrypted for your Windows account.
- The update banner is visible without selecting a meeting.

### [0.11.0] - 2026-12-19

Brings over what only the macOS app had, and fixes compressed recordings.

#### Added
- **Silence is skipped (voice detection).** The Silero VAD model is now bundled and
  used for transcription: faster, and less text invented over silent stretches.
- **Whisper model per language** (Settings) - e.g. large-v3 for Ukrainian and a
  smaller model for the rest. With a single override, auto-detect uses it too.
- **Summary prompt per model.** Built-in prompts are now tuned for Qwen, Llama and
  gpt-oss, and your own prompt is kept separately for each model. An existing custom
  prompt stays with the model you're using.
- **Compress audio** for an existing meeting (toolbar and right-click), without
  re-transcribing.
- **Notes record which speech model made the transcript** (`model:`), as on macOS.

#### Fixed
- **Compressed (M4A) recordings can be re-generated and trimmed.** whisper can't
  read M4A, so re-generating one failed, and trimming refused it. They are now
  decoded first, and the note keeps its `.m4a` links.
- **A failed summary no longer erases the previous one.** Re-generating while the
  summary model is down keeps the old summary and the model credited for it.
- **Audio whisper can't read is reported as an error** instead of quietly becoming
  an empty transcript.
- **Stop processing really stops whisper**, which used to keep running in the
  background.
- Transcribing no longer leaves `.json` files in the recordings folder.

### [0.10.0] - 2026-12-17

#### Added
- **Import an existing audio file** - same as macOS 0.43.0: **Import audio…**
  under the Record button, in the tray menu, or Ctrl+O; MP3, M4A, WAV, AAC, FLAC
  decoded with Media Foundation; the same short form (title, date and time,
  language, participants); byte-identical notes (`source: import`, **Speaker**
  lines, one **Recording** embed). The audio-retention setting applies as usual.

#### Fixed (tests)
- The integration suite's stub summary server no longer fails at random on
  macOS/Linux when test classes run in parallel (`HttpListener.Close` threw
  "Address already in use" during teardown).

### [0.9.0] - 2026-12-17

#### Added
- **Participants** - same as macOS 0.42.0, byte-identical `people:` frontmatter.
  A field under the meeting title, and one in the record panel while recording
  (Enter or leaving the field saves; the note is created right away). Kept on
  re-generate and trim, added to whisper's prompt, given to the summary model.

### [0.8.0] - 2026-12-17

#### Added
- **Personal notes during a meeting** - the port of macOS 0.40.0. While
  recording, a field under **Record** takes a line at a time (Enter adds it); each
  is stamped with the meeting clock (`- [12:04] ask about the budget`) and written
  straight into the note's `## My notes` section, so nothing is lost if the app
  crashes mid-meeting. The tray menu gets **Add a Note…** while recording. A new
  **My notes** tab on each meeting makes the section editable afterwards - for
  your own notes, participants, links or anything else.
  The section is **never** rewritten by the app: re-generating (and trimming)
  carries it across untouched, including a note written on macOS. It's handed to
  the summary model as your own emphasis. Format is byte-identical to macOS (see
  [NOTE-FORMAT.md](NOTE-FORMAT.md)).
- **Vocabulary hint** (Settings) - the port of macOS 0.41.0. Names, products and
  jargon are passed to whisper as an initial prompt (`--prompt`,
  `--carry-initial-prompt`) and to the summary model as the correct spellings
  (single pass, map and reduce).

### [0.7.0] - 2026-08-14

#### Added
- **Notes record which model wrote the summary** (`summary_model:` frontmatter,
  `provider/model`) - the port of the macOS 0.39.0 change, emitting the same value
  byte for byte so notes stay interchangeable. See
  [NOTE-FORMAT.md](NOTE-FORMAT.md).

### [0.6.0] - 2026-08-04

#### Fixed
- **Stopping a long recording no longer hangs on "Stopping…" forever.** Stopping
  waited unconditionally for each capture's `RecordingStopped` event, but a capture
  whose device had already gone away (headset reconnecting, another app switching the
  default endpoint, resume from sleep) had ended its thread long before and would
  never raise that event again - the app waited on it for good, with **Stop & Process**
  greyed out and no way back except a restart. Stopping now skips a capture already
  known to be dead and, for anything else, gives up after 5 seconds and keeps the
  audio. The same fix covers the second half of the symptom: a dead device stops
  feeding level meters, so the silence watchdog fired after 5 minutes and walked
  straight into the hang.
- **The window no longer freezes while a long recording is converted.** Resampling
  both tracks to whisper's 16 kHz ran on the UI thread - well over a minute for a long
  meeting, which Windows paints as "Not Responding". It now runs off the UI thread
  behind a "Converting audio…" status.
- **A track that cannot be resampled no longer costs the other one.** One unreadable
  capture file is logged and skipped instead of failing the whole stop.
- **A very long recording no longer destroys its own audio.** Tracks are held in the
  device's format until the recording stops (system audio ≈ 1.4 GB/hour), and a WAV's
  RIFF header cannot address past 4 GiB - so the file silently became unreadable
  somewhere in the third hour. The only guard was a 4-hour cap that arrived *after*
  that point and, being part of the auto-stop option, did not apply at all when
  auto-stop was switched off. Recording now stops at a safe margin below the format's
  limit and at the 4-hour mark whatever the auto-stop setting says, with a one-time
  warning ("stops automatically in about N min") beforehand.
- **Stop can only run once.** Button, tray, watchdog, sleep and screen-lock could all
  fire a stop at the same recorder; a second entry now returns immediately instead of
  running against a disposed capture.

#### Added
- **Devices that drop out mid-meeting are detected and reported.** When a capture
  ends unexpectedly the recorder makes one attempt to reconnect it into the same
  track (possible when the new endpoint's format matches) and shows a banner plus a
  toast either way - so a dead microphone surfaces during the meeting instead of as
  an empty transcript afterwards. If both tracks are gone, the recording stops and
  saves what was captured, whatever the auto-stop setting says.
- **Auto-stop tells silence apart from a stalled device.** A live mic delivers
  buffers even in a quiet room, so "no audio from the capture device for N minutes"
  and "silent for N minutes" are now reported as the different problems they are.
- **An opt-in diagnostic log** (Settings → "Write diagnostic log", **off by default**).
  Records device formats, capture losses and restarts, stop and resample steps,
  pipeline stages and every caught exception - no audio, no transcript, no note
  contents - to `%APPDATA%/MeetingNotes/logs/`, self-rotating with one backup (~4 MB
  cap). **Open log folder** and **Clear log** sit next to the checkbox. Until now a
  remote user's problem left no trace at all.

### [0.5.1] - 2026-07-27

#### Fixed
- **Re-generating or trimming an already-compressed meeting no longer deletes its
  audio.** With audio retention set to "Compress (M4A)", running the pipeline again
  on a meeting whose tracks were already converted made the compressor try to encode
  each `.m4a` onto itself: the WAV reader rejected the file and the failure cleanup
  removed it, wiping both tracks. Already-compressed tracks are now skipped, the
  encoder refuses to write onto its own source, and failure cleanup only ever removes
  a file it created itself.
- **The Summary pane no longer repeats the meeting title.** Reading a note's summary
  started from the top of the body instead of the first `## ` heading, so the `# Title`
  line was shown as part of the summary (and a note with no summary showed just the
  title).
- **Stopping a run now stops it even between stages.** The pipeline only checked for
  cancellation inside the steps that shell out, so a cancelled run could still write
  its note; it now checks before starting and before saving.

#### Added
- **Unit tests for the audio and pipeline paths.** A new `MeetingNotes.Audio.Tests`
  suite (Windows/CI only - Media Foundation) covers the retention policy and the trim
  waveform, and the Core suite gains coverage for the note sections, the pipeline,
  duration bookkeeping, the summary-engine guards, and version comparison.
- **Integration tests for the whole flow** (`MeetingNotes.Integration.Tests`): a
  recording goes through the real pipeline - launch whisper, parse its JSON, merge
  the tracks, POST to the summary engine, write the note, apply retention, rewrite
  the embeds - with only the model and the LLM substituted (a real child process and
  a real local HTTP server). Includes the compress → re-generate → trim lifecycle
  that lost audio in 0.5.0. Core coverage is now 84%.
- **A release checklist** (`docs/RELEASE-CHECKLIST.md`) covering what no test can:
  the installer, real capture devices, the tray, and cross-platform note compatibility.

#### Changed
- **The audio-retention step moved into Core** (`AudioRetention`), with the Windows-only
  encoder injected. The policy, the track lookup and the note rewrite the app runs are
  now the same code the tests drive, instead of living inside the window class where
  nothing could reach them.

### [0.5.0] - 2026-07-24

#### Added
- **Visual trim with start *and* end handles.** Trimming a recording now opens a
  window with a loudness waveform: drag a green start handle and a red end handle to
  choose exactly what to keep, preview with the player (click the waveform to seek,
  or use "Set start/end to playhead"), then trim. Both the head and the tail can be
  cut - the old flow only kept "the first N seconds" typed into a box. Both tracks
  are shortened to the chosen range and the note is re-transcribed and summarized.

### [0.4.3] - 2026-07-24

#### Changed
- **The installer now cleans a previous version before installing.** It carries a
  stable app identity, so upgrades are recognised, the old version is uninstalled
  silently first (no orphaned files from older builds), and it reinstalls into the
  same folder. Your settings, downloaded models and notes are untouched - they live
  outside the program folder - so an upgrade comes back fully configured.

### [0.4.2] - 2026-07-24

#### Added
- **A green "Saved" confirmation appears in Settings when you save.** Saving
  previously only updated the small status line by the level meters, which was easy
  to miss; the Settings pane now shows a success bar that fades after a few seconds.

### [0.4.1] - 2026-07-24

#### Fixed
- **The "Stop processing" button works on every run, not just the first.** After
  cancelling once (or on the second and later recordings) the button stayed greyed
  out; it is now re-enabled each time processing starts.

### [0.4.0] - 2026-07-22

#### Changed
- **Redesigned the window to match the macOS app.** The sidebar is now a
  searchable list of meetings with richer rows (icon, title, date) and pins the
  Record panel - language picker, Record button, live level meters, and status -
  to the bottom. The detail pane gained a prominent title, an icon toolbar (copy,
  re-generate, trim, rename, delete), and a "no meeting selected" empty state.
  Settings moved out of the always-open sidebar into a dedicated panel opened from
  a gear button in the sidebar footer.

### [0.3.1] - 2026-07-22

#### Fixed
- **Compressed/deleted audio no longer breaks the note's audio links.** When a
  recording is compressed to M4A or removed after transcription, the note's embeds
  are rewritten to match (they previously kept pointing at the now-missing `.wav`
  files, or showed dead links instead of the "audio removed" note).
- **A silent track no longer fails the whole note.** If one track has no speech
  (you were muted, or nothing played through system audio), it's treated as "no
  speech" and the other track still transcribes - matching the macOS app - instead
  of failing note creation.
- **Renaming a meeting updates the note's `#` heading too**, so the old
  `Meeting <timestamp>` title no longer lingers in the body or leaks into a
  re-generated note.
- **The in-app player now stops at the end of playback**, and speed playback no
  longer clicks or drops samples.
- **The meeting detector no longer misses a meeting** that starts while the app is
  still busy processing the previous one.
- **A failure while stopping a recording can no longer crash the app** or leave the
  UI stuck with the Record button disabled.
- The update check is time-bounded (10s) and records its timestamp even on failure,
  so a rate-limited or offline launch no longer re-hits GitHub every startup; the
  installer now closes a running instance during in-place upgrades.

### [0.3.0] - 2026-07-22

#### Added
- **In-app audio player** for recordings - play/pause, seek, and playback speed.
- **Trim** a recording's trailing end and update its stored duration.
- **Audio retention options** - compress recordings to M4A or delete them after
  transcription to save space.
- **Automatic meeting detection** - suggests recording when another app (Zoom,
  Teams, Meet, …) starts using the microphone.
- **Update checker** - notifies when a newer Windows build is published.

#### Changed
- **Dark Fluent theme.**
- **Whisper: disable context conditioning (`-mc 0`)** to prevent repetition loops
  on long recordings (port of the macOS 0.37.1 fix).

### [0.2.0] - 2026-06-25

#### Changed
- **Modern Fluent UI.** Adopted the WPF-UI design kit for a native Windows 11
  look - a Mica window with an integrated title bar, Fluent-styled controls,
  accent-colored Record button, card surfaces, and proper typography (replaces the
  plain default WPF chrome). Same layout and features, just much nicer.

### [0.1.1] - 2026-06-25

#### Fixed
- **Microphone capture is now resilient.** If the mic can't start (no device, in
  use, or blocked), the recording no longer aborts - system audio is still captured
  and a clear warning is shown. After a recording, a flat/empty mic track is
  detected and surfaced ("No microphone audio captured - check Windows mic
  permissions…").

#### Added
- **Microphone picker in Settings.** Choose a specific input device (or Default);
  the choice is saved. Helps when the default capture endpoint isn't your mic.

### [0.1.0] - 2026-06-24

#### Added
- **Initial Windows build (beta).** Native .NET 8 / WPF port: WASAPI loopback +
  mic capture as two tracks, whisper.cpp transcription, Ollama/Claude summarization,
  Markdown notes, in-app whisper-model download, self-contained installer + zip.

## Obsidian plugin

> 🪦 **Retired (2026-07-17).** No longer maintained and fully superseded by the
> macOS app, which writes the same Markdown notes into any folder (including an
> Obsidian vault) with no loopback-device setup. The source under
> `packages/ai-meeting-notes` is kept for the record only.

### [0.1.0] - 2026-06-12

#### Added
- Record microphone + system audio (via a loopback device) via the Web Audio API, kept as a stereo split (mic left, system right) to preserve speaker separation.
- In-browser resampling to 16 kHz mono WAV via `OfflineAudioContext` (no `ffmpeg`).
- Local transcription by shelling out to a `whisper.cpp` binary (`whisper-cli`).
- Transcript written to a timestamped Markdown note with frontmatter; optional saved audio.
- Settings tab: device pickers, whisper binary/model paths, language, output folders.
- Ribbon icon, status-bar recording indicator, and start/stop/toggle commands.
- Optional AI summary & action items via a local Ollama LLM (opt-in, off by default).
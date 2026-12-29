# Open-source credits & licenses

AI Meeting Notes is built on excellent open-source software. This page lists what
powers the app and the licenses behind each part, so you know exactly what's
running on your machine.

The app itself is free and open source under the **MIT license**
([LICENSE](LICENSE)). Everything below runs **locally** unless you choose the
Claude cloud option for summaries.

## What's inside

| What it does | Project | License |
|---|---|---|
| Turns speech into text | [whisper.cpp](https://github.com/ggml-org/whisper.cpp) + OpenAI Whisper models | MIT |
| Speech for the PC speed test (Windows) | `jfk.wav` from whisper.cpp's samples: John F. Kennedy's 1961 inaugural address | Public domain |
| Runs the speech-to-text program (Windows) | Microsoft Visual C++ runtime (`msvcp140`, `vcruntime140`, `vcomp140`) | Microsoft Visual Studio redistributable terms |
| Skips silent parts | [Silero VAD](https://github.com/snakers4/silero-vad) | MIT |
| Records your audio (Windows) | [NAudio](https://github.com/naudio/NAudio) | MIT |
| Runs the Windows app | [.NET](https://github.com/dotnet/runtime) | MIT |
| Local AI summaries (optional) | [Ollama](https://github.com/ollama/ollama) + the model you choose | MIT (Ollama); model licenses vary |
| Cloud AI summaries (optional) | [Anthropic Claude API](https://www.anthropic.com) | Anthropic's terms, with your own key |
| Faster speech-to-text engine (macOS, experimental) | [whisper.cpp](https://github.com/ggml-org/whisper.cpp) (`parakeet.h`, VAD segmenter) + [NVIDIA Parakeet TDT 0.6B v3](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3) (downloaded on request, GGML conversion from [ggml-org/parakeet-GGUF](https://huggingface.co/ggml-org/parakeet-GGUF)) | MIT (whisper.cpp); CC BY 4.0 (model) |
| Recognizes different speakers (experimental) | [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) and [ONNX Runtime](https://github.com/microsoft/onnxruntime) | Apache-2.0; MIT |
| Speaker models (downloaded on request) | [pyannote segmentation 3.0](https://huggingface.co/pyannote/segmentation-3.0) (CNRS) and [NVIDIA TitaNet Small](https://catalog.ngc.nvidia.com/orgs/nvidia/teams/nemo/models/titanet_small) (NeMo), both as ONNX conversions from sherpa-onnx | MIT; Apache-2.0 (NeMo Toolkit's license) |

All of these are permissively licensed, so they ship inside the app with their
credits preserved - nothing here limits how you use AI Meeting Notes.

## A note on the optional pieces

- **AI summaries are optional.** Transcription happens fully on your device. You
  only get summaries if you turn them on - either with **Ollama** (a separate
  local app you install, also free and open source) or the **Claude API** (the one
  case where transcript text is sent to a cloud service, using your own API key).
- **The summary model is your choice.** When you use Ollama you pick which model
  to download, and each model comes with its own license - most defaults (like
  Qwen2.5) are permissive, while a few (like Meta's Llama) have extra usage terms.
  The app suggests a permissive default; which model you run, and under what terms,
  is up to you.
- **Loopback devices (Obsidian plugin only).** The macOS and Windows apps capture
  system audio with no extra setup. The older Obsidian-plugin route instead lets
  you pick a loopback (virtual audio) input device you already have. Such a device
  is never bundled with or required by the app - it's simply one you can select.

## Your privacy

Recording, transcription, and (with Ollama) summarizing all happen on your
computer. The only time anything leaves your machine is if you deliberately choose
the Claude summary option, which sends the transcript text to Anthropic. A
local-only setup makes no network requests except when you ask it to download a
model.

---

*Licenses are summarized here for convenience and reflect the versions the app
ships. Each linked project carries the authoritative license text.*
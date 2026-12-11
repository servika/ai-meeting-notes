// parakeet-json: Parakeet TDT over a batch of audio files, loading the model
// once, writing <file>.json next to each input:
//
//   {"duration": 12.3, "text": "...", "tokens": [{"text": "▁Hello", "start": 0.08, "end": 0.24, "logprob": -0.01}, ...]}
//
// Like whisper.cpp's parakeet-cli, plus what it doesn't print: per-token times
// and log-probabilities. AI Meeting Notes uses the log-probabilities to notice
// when Parakeet is reading a language (or a sound) it doesn't know, and hands
// that audio to whisper instead (MeetingEngineCore/ParakeetTranscriber.swift).
//
// Built inside the pinned whisper.cpp tree by scripts/build-parakeet.sh, as
// examples/parakeet-json. Approach after Yogurt's parakeet-server (MIT).
//
//   parakeet-json -m MODEL [-t THREADS] [-ng] FILE...
#include "common-whisper.h"
#include "parakeet.h"
#include "json.hpp"

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <fstream>
#include <string>
#include <vector>

using json = nlohmann::ordered_json;

int main(int argc, char ** argv) {
    std::string model;
    int threads = 4;
    bool gpu = true;
    std::vector<std::string> files;
    for (int i = 1; i < argc; i++) {
        const std::string a = argv[i];
        const bool more = i + 1 < argc;
        if ((a == "-m" || a == "--model") && more) model = argv[++i];
        else if ((a == "-t" || a == "--threads") && more) threads = std::atoi(argv[++i]);
        else if (a == "-ng" || a == "--no-gpu") gpu = false;
        else if (a == "-h" || a == "--help") { fprintf(stderr, "usage: %s -m MODEL [-t THREADS] [-ng] FILE...\n", argv[0]); return 0; }
        else if (!a.empty() && a[0] == '-') { fprintf(stderr, "unknown argument: %s\n", a.c_str()); return 2; }
        else files.push_back(a);
    }
    if (model.empty() || files.empty()) { fprintf(stderr, "a model (-m) and at least one file are needed\n"); return 2; }
    if (threads < 1) threads = 1;

    struct parakeet_context_params cp = parakeet_context_default_params();
    cp.use_gpu = gpu;
    struct parakeet_context * ctx = parakeet_init_from_file_with_params(model.c_str(), cp);
    if (!ctx) { fprintf(stderr, "parakeet-json: could not load the model '%s'\n", model.c_str()); return 1; }

    int failures = 0;
    for (const auto & f : files) {
        std::vector<float> pcm;
        std::vector<std::vector<float>> stereo;
        if (!read_audio_data(f, pcm, stereo, false)) { fprintf(stderr, "parakeet-json: can't read '%s'\n", f.c_str()); failures++; continue; }

        json out;
        out["duration"] = pcm.size() / (double) PARAKEET_SAMPLE_RATE;
        std::string text;
        json tokens = json::array();
        // under a tenth of a second there is nothing to read (and nothing for the mel spectrogram to work on)
        if (pcm.size() >= PARAKEET_SAMPLE_RATE / 10) {
            struct parakeet_full_params fp = parakeet_full_default_params(PARAKEET_SAMPLING_GREEDY);
            fp.n_threads = threads;
            fp.no_context = true;
            if (parakeet_full(ctx, fp, pcm.data(), (int) pcm.size()) != 0) {
                fprintf(stderr, "parakeet-json: failed on '%s'\n", f.c_str()); failures++; continue;
            }
            for (int i = 0; i < parakeet_full_n_segments(ctx); i++) {
                text += parakeet_full_get_segment_text(ctx, i);
                for (int j = 0; j < parakeet_full_n_tokens(ctx, i); j++) {
                    const parakeet_token_data d = parakeet_full_get_token_data(ctx, i, j);
                    const char * s = parakeet_token_to_str(ctx, d.id);
                    // times are in mel frames (10 ms)
                    tokens.push_back({{"text", s ? s : ""}, {"start", d.t0 / 100.0}, {"end", d.t1 / 100.0},
                                      {"logprob", std::log(std::max(d.p, 1e-9f))}});
                }
            }
        }
        out["text"] = text;
        out["tokens"] = tokens;
        std::ofstream o(f + ".json");
        o << out.dump(-1, ' ', false, json::error_handler_t::replace);
        if (!o) { fprintf(stderr, "parakeet-json: can't write '%s.json'\n", f.c_str()); failures++; }
    }
    parakeet_free(ctx);
    return failures == (int) files.size() ? 1 : 0;
}

#!/usr/bin/env bash
# Build the experimental Parakeet engine's two helpers from whisper.cpp, to bundle
# in the app:
#   - parakeet-json                 NVIDIA Parakeet TDT inference (parakeet.h) over a
#                                   batch of files, writing text + per-token
#                                   log-probabilities as JSON (our own small tool,
#                                   native/parakeet-json, added to the tree as an
#                                   example - whisper.cpp's parakeet-cli prints text only)
#   - whisper-vad-speech-segments   Silero VAD -> speech segments, used to cut each
#                                   track into <=15 s pieces (Parakeet drops
#                                   sentences on longer input and has no VAD).
#
# Parakeet landed in whisper.cpp after the version our whisper-cli is pinned to,
# so these come from their own, newer checkout - the main whisper-cli build is
# untouched. Same static, embedded-Metal, deployment-target rules as
# build-whisper.sh (see the notes there). Cached in vendor/.
#
# Usage: scripts/build-parakeet.sh [--force]
set -euo pipefail

# Pinned whisper.cpp version for the Parakeet helpers (bump deliberately).
PARAKEET_REF="v1.9.5"
DEPLOYMENT_TARGET="14.4"
REPO="https://github.com/ggml-org/whisper.cpp.git"
TARGETS=(parakeet-json whisper-vad-speech-segments)

cd "$(dirname "$0")/.."          # packages/meeting-engine
ROOT="$(pwd)"
SRC="$ROOT/.build/parakeet-src"
BUILD="$ROOT/.build/parakeet-build"

check_minos() {
  local got
  got="$(otool -l "$1" | awk '/LC_BUILD_VERSION/{f=1} f&&/minos/{print $2; exit}')"
  if [[ "$got" != "$DEPLOYMENT_TARGET" ]]; then
    echo "ERROR: $1 targets macOS ${got:-?}, expected ${DEPLOYMENT_TARGET}." >&2
    return 1
  fi
}

if [[ "${1:-}" != "--force" ]]; then
  cached=1
  for t in "${TARGETS[@]}"; do
    [[ -x "$ROOT/vendor/$t" ]] && check_minos "$ROOT/vendor/$t" || cached=0
  done
  # our own tool: rebuild when its source is newer than the cached binary
  for f in "$ROOT"/native/parakeet-json/*; do
    [[ "$ROOT/vendor/parakeet-json" -nt "$f" ]] || cached=0
  done
  if [[ $cached == 1 ]]; then
    echo "parakeet helpers already built in vendor/ (use --force to rebuild)"
    exit 0
  fi
fi

if [[ ! -d "$SRC/.git" ]]; then
  echo "Cloning whisper.cpp ${PARAKEET_REF}..."
  rm -rf "$SRC"
  git clone --depth 1 --branch "$PARAKEET_REF" "$REPO" "$SRC"
else
  echo "Reusing whisper.cpp source at $SRC"
  git -C "$SRC" fetch --depth 1 origin tag "$PARAKEET_REF" >/dev/null 2>&1 || true
  git -C "$SRC" checkout -q "$PARAKEET_REF" 2>/dev/null || true
fi

# Our parakeet-json is one more example in the same tree.
rm -rf "$SRC/examples/parakeet-json"
cp -R "$ROOT/native/parakeet-json" "$SRC/examples/parakeet-json"
grep -q "add_subdirectory(parakeet-json)" "$SRC/examples/CMakeLists.txt" || \
  printf '\nadd_subdirectory(parakeet-json)\n' >> "$SRC/examples/CMakeLists.txt"

ARCH="$(uname -m)"
echo "Building ${TARGETS[*]} (static, ${ARCH}, macOS ${DEPLOYMENT_TARGET}+)..."
cmake -S "$SRC" -B "$BUILD" \
  -DCMAKE_BUILD_TYPE=Release \
  -DBUILD_SHARED_LIBS=OFF \
  -DGGML_NATIVE=OFF \
  -DGGML_METAL=ON \
  -DGGML_METAL_EMBED_LIBRARY=ON \
  -DWHISPER_BUILD_TESTS=OFF \
  -DWHISPER_BUILD_SERVER=OFF \
  -DWHISPER_SDL2=OFF \
  -DCMAKE_OSX_ARCHITECTURES="$ARCH" \
  -DCMAKE_OSX_DEPLOYMENT_TARGET="$DEPLOYMENT_TARGET" \
  >/dev/null
cmake --build "$BUILD" --config Release --target "${TARGETS[@]}" -j "$(sysctl -n hw.ncpu)" >/dev/null

mkdir -p "$ROOT/vendor"
for t in "${TARGETS[@]}"; do
  BIN="$(find "$BUILD" -name "$t" -type f -perm -111 | head -1)"
  if [[ -z "$BIN" ]]; then echo "ERROR: $t not produced"; exit 1; fi
  cp "$BIN" "$ROOT/vendor/$t"
  chmod +x "$ROOT/vendor/$t"
  check_minos "$ROOT/vendor/$t"
  echo "built: vendor/$t"
  otool -L "$ROOT/vendor/$t" | tail -n +2 | grep -v '/usr/lib/\|/System/' | sed 's/^/  ⚠️  /' || echo "  (no non-system dylibs)"
done

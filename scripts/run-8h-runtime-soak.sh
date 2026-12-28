#!/usr/bin/env bash
# Launches a SINGLE UNINTERRUPTED 8-hour (28,800s = 576,000 ticks @ 20 Hz) Runtime-Only soak
# (Hydronom Runtime + HydRust Host, ZERO GPU renderer, ZERO Studio/Avalonia) on local Linux or self-hosted runner.
# NOTE: GitHub-hosted runners cap single jobs at 6h (sil-render.yml timeout-minutes: 215 is 3h CI smoke only).
# Chunked/restarted runs are NOT equivalent to this uninterrupted single-process acceptance run.
set -euo pipefail

DURATION_SECONDS="${1:-28800}"
STAMP="$(date -u +%Y%m%d_%H%M%S)"
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
OUTPUT_DIR="${2:-$REPO_ROOT/artifacts/runtime_only_soak_${DURATION_SECONDS}s_${STAMP}}"

[[ "$DURATION_SECONDS" =~ ^[1-9][0-9]{1,5}$ ]] && ((DURATION_SECONDS >= 60 && DURATION_SECONDS <= 604800)) || {
  echo "Invalid duration: $DURATION_SECONDS (expected 60..604800 seconds)" >&2
  exit 2
}

cd "$REPO_ROOT"
mkdir -p "$OUTPUT_DIR"

echo "[8H-SOAK] Building Hydronom.Autonomy.AcceptanceTests (Release -warnaserror) and hydrust-host..."
dotnet build tests/Hydronom.Autonomy.AcceptanceTests/Hydronom.Autonomy.AcceptanceTests.csproj -c Release -warnaserror -m:1 -nodeReuse:false -p:UseSharedCompilation=false
cargo build --release --locked --manifest-path hydrust/Cargo.toml --bin hydrust-host

export HYDRONOM_RUNTIME_ONLY_SOAK_OUTPUT="$OUTPUT_DIR"
export HYDRONOM_SOAK_SECONDS="$DURATION_SECONDS"
export HYDRONOM_SOAK_USE_HYDRUST="1"

echo "[8H-SOAK] Starting SINGLE UNINTERRUPTED Runtime-Only soak (${DURATION_SECONDS}s = $((DURATION_SECONDS * 20)) ticks @ 20 Hz, NO renderer/Studio)..."
echo "[8H-SOAK] Artifacts directory: $OUTPUT_DIR"
dotnet test tests/Hydronom.Autonomy.AcceptanceTests/Hydronom.Autonomy.AcceptanceTests.csproj \
  -c Release --no-build -m:1 --logger "console;verbosity=normal" \
  --filter "FullyQualifiedName~RuntimeOnly_UninterruptedSoakMeasurement"

echo "[8H-SOAK] Completed cleanly. Summary:"
cat "$OUTPUT_DIR/runtime_only_summary.json"

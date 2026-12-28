#!/usr/bin/env bash
# Runs the HYD-AC-20 V2.2 5-family x 3-arm x 3-ADT-mode real multi-process campaign.
# Usage: bash scripts/run-ac20-campaign.sh [seeds=10] [output_dir]
set -euo pipefail

SEEDS="${1:-10}"
OUT_DIR="${2:-artifacts/ac20_campaign_${SEEDS}seeds_$(date -u +%Y%m%d_%H%M%S)}"
mkdir -p "$OUT_DIR"

dotnet build Hydronom.sln -c Release -warnaserror -m:1
cargo build --release --locked --manifest-path hydrust/Cargo.toml --bin hydrust-host

export HYDRONOM_AC20_SEEDS="$SEEDS"
export HYDRONOM_AC20_OUTPUT="$(realpath "$OUT_DIR")"
dotnet test tests/Hydronom.Autonomy.AcceptanceTests/Hydronom.Autonomy.AcceptanceTests.csproj \
  -c Release --no-build -m:1 --logger "console;verbosity=detailed" \
  --filter "FullyQualifiedName~HydAc20_FiveFamilies_45Cell"
echo "[AC-20] Campaign completed ($((SEEDS * 45)) cells). Output: $HYDRONOM_AC20_OUTPUT"

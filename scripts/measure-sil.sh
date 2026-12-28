#!/usr/bin/env bash
# Release builds required. Retain raw samples even when a gate fails.
set -euo pipefail
export EGL_PLATFORM=surfaceless
export HYDRONOM_SOAK_OUTPUT="${1:?new measurement directory required}"
export HYDRONOM_SOAK_SECONDS="${2:-28800}"
unset HYDRONOM_SOAK_THROUGHPUT
[[ "$HYDRONOM_SOAK_SECONDS" =~ ^[1-9][0-9]{1,5}$ ]] && ((HYDRONOM_SOAK_SECONDS >= 60 && HYDRONOM_SOAK_SECONDS <= 604800)) || exit 2
mkdir -- "$HYDRONOM_SOAK_OUTPUT"
export HYDRONOM_SOAK_OUTPUT="$(realpath "$HYDRONOM_SOAK_OUTPUT")"
dotnet test tests/Hydronom.Autonomy.AcceptanceTests -c Release --no-build --filter RuntimeShadow_PacedMeasurement &
runtime=$!
visualization/target/release/examples/measure "$HYDRONOM_SOAK_OUTPUT" "$((HYDRONOM_SOAK_SECONDS + 90))" > "$HYDRONOM_SOAK_OUTPUT/render.txt" &
renderer=$!
trap 'kill "$renderer" "$runtime" 2>/dev/null || true' EXIT
status=0
wait "$runtime" || status=$?
if [[ ! -s "$HYDRONOM_SOAK_OUTPUT/summary.json" ]]; then exit 1; fi
wait "$renderer" || status=1
trap - EXIT
cat "$HYDRONOM_SOAK_OUTPUT"/{summary.json,render.txt}
test -s "$HYDRONOM_SOAK_OUTPUT/render.txt"
exit "$status"

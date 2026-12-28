#!/usr/bin/env bash
# Run from repository root on Linux after the Release builds of Runtime, tests and visualization.
set -euo pipefail
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
export HYDRONOM_SCENE_CAPTURE="$work/scene.ndjson"
export EGL_PLATFORM=surfaceless
dotnet test tests/Hydronom.Autonomy.AcceptanceTests --no-build -c Release --filter StudioRoute_DrivesIsolatedRuntime
test "$(wc -l < "$HYDRONOM_SCENE_CAPTURE")" -eq 101
worker="$PWD/visualization/target/release/hydronom-viz-worker"
"$worker" "$HYDRONOM_SCENE_CAPTURE" "$work/video" mp4
test "$(find "$work/video" -name '*.ppm' | wc -l)" -eq 150
# Decode with a different demuxer and H.264 implementation. Require all five seconds.
gst-launch-1.0 -q filesrc location="$work/video/replay.mp4" ! qtdemux ! h264parse ! openh264dec ! video/x-raw,format=I420,width=960,height=540 ! filesink location="$work/decoded.i420"
test "$(stat -c %s "$work/decoded.i420")" -eq $((960*540*3/2*150))
dd if="$work/decoded.i420" bs=777600 count=1 status=none > "$work/start"
dd if="$work/decoded.i420" bs=777600 skip=149 count=1 status=none > "$work/end"
if cmp -s "$work/start" "$work/end"; then echo "Frozen SIL replay" >&2; exit 1; fi
head -2 "$HYDRONOM_SCENE_CAPTURE" > "$work/short.ndjson"
if PATH="$work" "$worker" "$work/short.ndjson" "$work/no-encoder" mp4; then
    echo "Export unexpectedly succeeded without encoder" >&2
    exit 1
fi
test -s "$work/no-encoder/frame_00000.ppm"
test ! -e "$work/no-encoder/replay.mp4"

#!/bin/sh
# Echte Testmedien für e2e/playback-media.spec.ts (Nachzug M3): je ein Film für Direct Play, Remux und Transcode, erzeugt
# mit lavfi (keine Binärdateien im Repo, wie TestMedia in den Integrationstests). 320x180, Keyframe alle 2 s, 30 s, nur der
# Transcode 120 s: länger als der Anfangs-Burst der Drossel (SegmentsAhead × 6 s), sonst ist der Prozess beim Blick auf
# die Aktivität schon beendet und die Spalte Encoder leer (ITranscodeManager.EncoderOf: nur laufende Prozesse).
# Aufruf: make-media.sh <ffmpeg> <Zielordner>. Lokal ruft playwright.config.ts es mit dem ffmpeg aus dem PATH auf, die CI im
# App-Container mit jellyfin-ffmpeg (`docker exec -u 0 -i … sh -s -- … < make-media.sh`).
# - Direct Play: MP4 (faststart) mit H.264 High + AAC, das kann jeder Browser direkt.
# - Remux: dieselben Spuren in MKV (MKV meldet der Browser nie, web/src/player/deviceProfile.ts).
# - Transcode: MPEG-4 Part 2 + AAC in MKV (kein Browser dekodiert mpeg4).
set -eu
ffmpeg=$1
target=$2

make() {
  dir="$target/$1"
  file="$dir/$1.$2"
  seconds=$3
  shift 3
  mkdir -p "$dir"
  "$ffmpeg" -hide_banner -nostdin -loglevel error -y -threads 2 \
    -f lavfi -i testsrc2=size=320x180:rate=24:duration=$seconds \
    -f lavfi -i sine=frequency=440:sample_rate=48000:duration=$seconds \
    -map 0:v -map 1:a -metadata:s:a:0 language=eng "$@" -c:a aac -ac 2 -b:a 96k "$file"
  test -s "$file"
}

h264="-c:v libx264 -preset ultrafast -profile:v high -pix_fmt yuv420p -g 48 -keyint_min 48 -sc_threshold 0"
# shellcheck disable=SC2086 # $h264 sind mehrere Argumente
make "Direct Probe (2021)" mp4 30 $h264 -movflags +faststart
# shellcheck disable=SC2086
make "Remux Probe (2022)" mkv 30 $h264
make "Transcode Probe (2023)" mkv 120 -c:v mpeg4 -q:v 5 -g 48
echo "e2e media in $target"

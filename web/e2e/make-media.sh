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
# - Open GOP (plan player-playback-fixes): HEVC and H.264 in MKV, 90 s, keyframes at the irregular times of $keyframes
#   with leading pictures before each of them (WebKit stalled on such remux fragments).
# - Two audio tracks: H.264 MKV with AAC `eng` (default) and `ger` plus an SRT track (audio change and subtitles).
# A missing encoder skips only its own file; the spec skips the tests of a missing file.
set -eu
# Silent audio: the players autoplay before a test can mute them, a tone was audible on the machine running E2E.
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
    -f lavfi -t "$seconds" -i anullsrc=channel_layout=stereo:sample_rate=48000 \
    -map 0:v -map 1:a -metadata:s:a:0 language=eng "$@" -c:a aac -ac 2 -b:a 96k "$file"
  test -s "$file"
}

has_encoder() {
  "$ffmpeg" -hide_banner -encoders 2>/dev/null | grep -q " $1 "
}

h264="-c:v libx264 -preset ultrafast -profile:v high -pix_fmt yuv420p -g 48 -keyint_min 48 -sc_threshold 0"
# shellcheck disable=SC2086 # $h264 sind mehrere Argumente
make "Direct Probe (2021)" mp4 30 $h264 -movflags +faststart
# shellcheck disable=SC2086
make "Remux Probe (2022)" mkv 30 $h264
make "Transcode Probe (2023)" mkv 120 -c:v mpeg4 -q:v 5 -g 48

# Gaps of 1.5 to 6 s; keep in sync with openGopKeyframes in playback-media.spec.ts.
keyframes=0,2.5,4,10,12,16,17.5,22.5,25,26.5,32.5,34.5,38.5,40,45,47.5,49,55,57,61,62.5,67.5,70,71.5,77.5,79.5,83.5,85
if has_encoder libx265; then
  make "Open GOP HEVC (2024)" mkv 90 -c:v libx265 -preset ultrafast -pix_fmt yuv420p -force_key_frames "$keyframes" \
    -x265-params open-gop=1:keyint=200:min-keyint=24:bframes=4:scenecut=0:log-level=error
else
  echo "make-media.sh: no libx265 in $ffmpeg, Open GOP HEVC skipped" >&2
fi
if has_encoder libx264; then
  make "Open GOP H264 (2025)" mkv 90 -c:v libx264 -preset ultrafast -profile:v high -pix_fmt yuv420p -force_key_frames "$keyframes" \
    -g 200 -keyint_min 24 -sc_threshold 0 -bf 4 -x264-params open_gop=1

  dir="$target/Two Audio Probe (2026)"
  mkdir -p "$dir"
  # Not beside the film: the scanner would take an .srt there as an external subtitle.
  srt=$(mktemp)
  printf '1\n00:00:00,500 --> 00:00:29,500\nSubtitle probe line\n' >"$srt"
  # shellcheck disable=SC2086
  "$ffmpeg" -hide_banner -nostdin -loglevel error -y -threads 2 \
    -f lavfi -i testsrc2=size=320x180:rate=24:duration=30 \
    -f lavfi -t 30 -i anullsrc=channel_layout=stereo:sample_rate=48000 \
    -f lavfi -t 30 -i anullsrc=channel_layout=stereo:sample_rate=48000 \
    -f srt -i "$srt" \
    -map 0:v -map 1:a -map 2:a -map 3:s $h264 -c:a aac -ac 2 -b:a 96k -c:s srt \
    -metadata:s:a:0 language=eng -metadata:s:a:1 language=ger -metadata:s:s:0 language=eng \
    -disposition:a:0 default -disposition:a:1 0 -disposition:s:0 0 \
    "$dir/Two Audio Probe (2026).mkv"
  rm -f "$srt"
  test -s "$dir/Two Audio Probe (2026).mkv"
else
  echo "make-media.sh: no libx264 in $ffmpeg, Open GOP H264 and Two Audio Probe skipped" >&2
fi
echo "e2e media in $target"

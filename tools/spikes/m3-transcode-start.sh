#!/usr/bin/env bash
# Nachzug M3 „Transcode-Start mit NVENC“ (ROADMAP M3 Ausstiegskriterium „Transcode-Start < 3 s mit NVENC“, Ergebnis in
# docs/features/PLAYBACK.md › „Transcode-Start mit NVENC“).
#
#   tools/spikes/m3-transcode-start.sh [VARIANTE…]   Standard: libx264 h264_nvenc
#
# Variante = Encoder mit optionalen Zusätzen: `:scalefirst` skaliert vor tonemapx statt danach, `:nvdec` dekodiert per
# NVDEC (`-hwaccel cuda`, Bilder zurück in den Speicher, Filter auf der CPU) und skaliert ebenfalls zuerst
# (Nachzug 2026-11-24, z. B. `libx264:scalefirst h264_nvenc:nvdec`).
#
# Misst die Wandzeit vom Start von FFmpeg bis zum ersten fertigen Segment (f*.m4s, per -hls_flags temp_file erst nach dem
# Schließen sichtbar). Beim Transcode ist ein Fragment ein Segment (Keyframes nur an den 6-s-Grenzen, D86), das erste
# Segment ist also fertig, sobald 6 s Medienzeit kodiert sind. Die Kommandozeile entspricht HlsCommand.Build (seit 2026-11-24
# dort: NVENC = Variante `:nvdec`, Software = `:scalefirst`; ohne Zusatz der Stand davor, Encoder je Familie, -copyts, -readrate 2 mit Burst 30 s, force_key_frames, HLS-fMP4), ohne den Teil im Server
# davor (decide, ffprobe der Quelle, Prozessstart aus .NET).
#
# Fälle: A = 1080p H.264 8 Mbit/s + AAC stereo → H.264 1080p 4 Mbit/s + AAC (Bitrate senken),
#        B = 2160p HEVC Main10 HDR10 40 Mbit/s + E-AC-3 5.1 → H.264 1080p SDR (tonemapx) 8 Mbit/s + AAC stereo (schwerster Fall),
#        C = 1080p H.264 High 10 (kann NVDEC nicht) → H.264 1080p 8 Bit 4 Mbit/s: zeigt, ob `:nvdec` auf Software zurückfällt.
# Je Fall ab 0 und ab Segment 5 (Seek auf 30 s), je RUNS Läufe (Median, Min, Max).
#
# Umgebung: WORK (Arbeitsordner, Standard $TMPDIR/snugshelf-m3-start), RUNS (5), SECONDS_LEN (Länge der Quellen, 60),
# FFMPEG (Standard: jellyfin-ffmpeg, sonst ffmpeg im PATH), COMMIT (Kopfzeile, ohne git-Checkout). Die Quellen sind synthetisch (testsrc2 + Rauschen).
set -euo pipefail

if [[ -z ${FFMPEG:-} ]]; then
  if [[ -x /usr/lib/jellyfin-ffmpeg/ffmpeg ]]; then FFMPEG=/usr/lib/jellyfin-ffmpeg/ffmpeg; else FFMPEG=ffmpeg; fi
fi
WORK=${WORK:-${TMPDIR:-/tmp}/snugshelf-m3-start}
RUNS=${RUNS:-5}
SECONDS_LEN=${SECONDS_LEN:-60}
ENCODERS=("$@")
[[ ${#ENCODERS[@]} -eq 0 ]] && ENCODERS=(libx264 h264_nvenc)
mkdir -p "$WORK"

now() { date +%s.%N; }

SRC_A="$WORK/a-1080p-h264-${SECONDS_LEN}s.mkv"
SRC_B="$WORK/b-2160p-hevc10-hdr-${SECONDS_LEN}s.mkv"
SRC_C="$WORK/c-1080p-h264-high10-${SECONDS_LEN}s.mkv"

make_sources() {
  if [[ ! -s $SRC_A ]]; then
    echo "Erzeuge Quelle A (einmalig) …" >&2
    "$FFMPEG" -hide_banner -loglevel error -y \
      -f lavfi -i "testsrc2=size=1920x1080:rate=24000/1001,noise=alls=10:allf=t+u,format=yuv420p" \
      -f lavfi -i "anoisesrc=color=pink:sample_rate=48000,pan=stereo|c0=c0|c1=c0" \
      -t "$SECONDS_LEN" -map 0:v -map 1:a \
      -c:v libx264 -preset veryfast -b:v 8M -maxrate 8M -bufsize 16M -g 48 \
      -c:a aac -b:a 192k "$SRC_A"
  fi
  if [[ ! -s $SRC_B ]]; then
    echo "Erzeuge Quelle B (einmalig, dauert) …" >&2
    "$FFMPEG" -hide_banner -loglevel error -y \
      -f lavfi -i "testsrc2=size=3840x2160:rate=24000/1001,noise=alls=12:allf=t+u,format=yuv420p10le" \
      -f lavfi -i "anoisesrc=color=pink:sample_rate=48000,pan=5.1|c0=c0|c1=c0|c2=c0|c3=c0|c4=c0|c5=c0" \
      -t "$SECONDS_LEN" -map 0:v -map 1:a \
      -c:v libx265 -preset ultrafast \
      -x265-params "log-level=error:bitrate=40000:vbv-maxrate=40000:vbv-bufsize=80000:keyint=48:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc" \
      -color_primaries bt2020 -color_trc smpte2084 -colorspace bt2020nc \
      -c:a eac3 -b:a 640k "$SRC_B"
  fi
  if [[ ! -s $SRC_C ]]; then
    echo "Erzeuge Quelle C (einmalig) …" >&2
    "$FFMPEG" -hide_banner -loglevel error -y \
      -f lavfi -i "testsrc2=size=1920x1080:rate=24000/1001,noise=alls=10:allf=t+u,format=yuv420p10le" \
      -f lavfi -i "anoisesrc=color=pink:sample_rate=48000,pan=stereo|c0=c0|c1=c0" \
      -t "$SECONDS_LEN" -map 0:v -map 1:a \
      -c:v libx264 -preset veryfast -profile:v high10 -b:v 8M -maxrate 8M -bufsize 16M -g 48 \
      -c:a aac -b:a 192k "$SRC_C"
  fi
}

# Grenzen fest alle 6 s ab der Startgrenze (HlsPlan.ForcedKeyframes, Quelle beginnt bei 0).
forced_keyframes() { # $1 erstes Segment
  local s out=""
  for ((s = $1 * 6; s < SECONDS_LEN; s += 6)); do out+="${out:+,}$s"; done
  printf '%s' "$out"
}

# Video-Encoding wie HlsCommand.VideoEncoding mit gesetzter MaxBitrate (Video = Gesamt − Audio 192k).
video_args() { # $1 Encoder, $2 Videobitrate
  local b=$2
  case $1 in
    *_nvenc) printf '%s\n' -c:v "$1" -preset p4 -forced-idr 1 -no-scenecut 1 -g 999999 -rc vbr -b:v "$b" -maxrate "$b" -bufsize $((b * 2)) ;;
    libx264) printf '%s\n' -c:v libx264 -preset veryfast -g 999999 -keyint_min 1 -sc_threshold 0 -profile:v high -b:v "$b" -maxrate "$b" -bufsize $((b * 2)) ;;
    *) echo "unbekannter Encoder $1" >&2; exit 2 ;;
  esac
}

# Ein Lauf; gibt die Sekunden bis zum ersten fertigen Segment aus (oder FEHLER).
run_one() { # $1 Quelle, $2 Filter, $3 Variante, $4 Videobitrate, $5 Startsegment, $6 Ordner
  local src=$1 filter=$2 enc=${3%%:*} bitrate=$4 seg=$5 dir=$6 seek=$(($5 * 6))
  rm -rf "$dir"; mkdir -p "$dir"
  local -a args=(-hide_banner -nostdin -loglevel error -y)
  # Ohne -hwaccel_output_format bleiben die Bilder nicht auf der GPU; kann NVDEC das Profil nicht, dekodiert FFmpeg selbst.
  [[ $3 == *:nvdec* ]] && args+=(-hwaccel cuda)
  args+=(-copyts)
  ((seek > 0)) && args+=(-ss "$seek")
  args+=(-readrate 2 -readrate_initial_burst 30 -i "$src"
    -filter_complex "[0:0]${filter}[v]" -map "[v]" -map 0:1 -sn -dn -map_metadata -1 -map_chapters -1)
  mapfile -t venc < <(video_args "$enc" "$bitrate")
  args+=("${venc[@]}" -force_key_frames "$(forced_keyframes "$seg")"
    -c:a aac -b:a 192000 -ac 2
    -output_ts_offset 1 -max_muxing_queue_size 2048
    -f hls -hls_time 0 -hls_list_size 0 -hls_segment_type fmp4 -hls_fmp4_init_filename init.mp4
    -hls_segment_options movflags=+frag_discont -hls_flags temp_file -start_number "$seg"
    -hls_segment_filename "$dir/f%06d.m4s" "$dir/ffmpeg.m3u8")
  local first t0 t1 pid
  first=$(printf '%s/f%06d.m4s' "$dir" "$seg")
  t0=$(now)
  "$FFMPEG" "${args[@]}" 2>"$dir/stderr.txt" &
  pid=$!
  while [[ ! -e $first ]]; do
    if ! kill -0 "$pid" 2>/dev/null; then
      wait "$pid" || true
      [[ -e $first ]] && break
      echo "FEHLER($(tail -n 1 "$dir/stderr.txt" | tr -d '\n'))"
      return
    fi
    sleep 0.005
  done
  t1=$(now)
  kill "$pid" 2>/dev/null || true
  wait "$pid" 2>/dev/null || true
  awk -v a="$t0" -v b="$t1" 'BEGIN{printf "%.3f", b-a}'
}

# Filter je Variante: $1 Variante, $2 Filter (Skalieren danach), $3 Filter (Skalieren zuerst, leer = wie $2).
variant_filter() {
  if [[ -n $3 && ( $1 == *:scalefirst* || $1 == *:nvdec* ) ]]; then printf '%s' "$3"; else printf '%s' "$2"; fi
}

stats() { # Werte auf stdin → "Median x  Min y  Max z"
  sort -n | awk '{v[NR]=$1} END{
    if (NR == 0) { print "keine Werte"; exit }
    m = (NR % 2) ? v[(NR + 1) / 2] : (v[NR / 2] + v[NR / 2 + 1]) / 2
    printf "Median %6.3f s  Min %6.3f s  Max %6.3f s  (n=%d)", m, v[1], v[NR], NR }'
}

measure() { # $1 Name, $2 Quelle, $3 Filter, $4 Videobitrate, $5 Filter mit Skalieren zuerst (optional)
  local enc seg i r vals filter
  for enc in "${ENCODERS[@]}"; do
    filter=$(variant_filter "$enc" "$3" "${5:-}")
    for seg in 0 5; do
      vals=""
      for ((i = 1; i <= RUNS; i++)); do
        r=$(run_one "$2" "$filter" "$enc" "$4" "$seg" "$WORK/out-$1-${enc//:/-}-$seg")
        if [[ $r == FEHLER* ]]; then echo "  $1 $enc ab Segment $seg: $r"; vals=""; break; fi
        vals+="$r"$'\n'
      done
      [[ -n $vals ]] && printf '  %-2s %-22s ab Segment %d (%2d s): %s  [%s]\n' "$1" "$enc" "$seg" $((seg * 6)) \
        "$(printf '%s' "$vals" | stats)" "$(printf '%s' "$vals" | tr '\n' ' ' | sed 's/ $//')"
    done
  done
}

echo "# m3-transcode-start $(date -u +%FT%TZ) commit ${COMMIT:-$(git -C "$(dirname "$0")" rev-parse --short HEAD 2>/dev/null || echo ?)}"
echo "# $("$FFMPEG" -hide_banner -version | head -n 1)"
echo "# CPU $(nproc 2>/dev/null || getconf _NPROCESSORS_ONLN) sichtbar, cgroup cpu.max $(cat /sys/fs/cgroup/cpu.max 2>/dev/null || echo ?), RUNS=$RUNS, Quellen ${SECONDS_LEN} s"
if command -v nvidia-smi >/dev/null; then
  echo "# GPU $(nvidia-smi --query-gpu=name,driver_version,encoder.stats.sessionCount --format=csv,noheader 2>&1 | head -n 1) (Treiber, laufende Encoder-Sessions)"
fi
make_sources
measure A "$SRC_A" "format=yuv420p" 3808000
TONEMAP="tonemapx=tonemap=bt2390:transfer=bt709:matrix=bt709:primaries=bt709:range=tv:format=yuv420p"
measure B "$SRC_B" "$TONEMAP,scale=-2:1080,format=yuv420p" 7808000 "scale=-2:1080,$TONEMAP,format=yuv420p"
measure C "$SRC_C" "format=yuv420p" 3808000
if command -v nvidia-smi >/dev/null; then
  echo "# GPU danach: $(nvidia-smi --query-gpu=encoder.stats.sessionCount --format=csv,noheader 2>&1 | head -n 1) Encoder-Sessions"
fi

#!/usr/bin/env bash
# Spike M3 „Durchsatz Direct Play / 4K-Remux“ (ROADMAP M3, Ergebnis in docs/features/PLAYBACK.md › „Messwerte Remux und Direct Play“).
#
#   tools/spikes/m3-throughput.sh remux  [N…]        N parallele Remux-Läufe nach HLS-fMP4 (ohne und mit Echtzeit-Drossel)
#   tools/spikes/m3-throughput.sh direct <URL> [N…]  N parallele Downloads derselben Datei (Direct Play, z. B. hinter einem Proxy)
#
# Umgebung: WORK (Arbeitsordner, Standard $TMPDIR/snugshelf-m3-spike, gehört auf die Platte von /transcode),
# SECONDS_LEN (Länge der Quelle, 90), BITRATE (Videobitrate der Quelle in kbit/s, 80000 ≈ UHD-Blu-ray-Remux),
# FFMPEG (Standard: ffmpeg im PATH), BURST=0 (nur die Läufe mit Echtzeit-Drossel). Die Quelle ist synthetisch (testsrc2 + Rauschen, damit die Bitrate wirklich
# erreicht wird), HEVC Main10 3840x2160 24 fps + E-AC-3 5.1 in MKV. Remux kopiert nur, der Codec bestimmt die Last kaum.
set -euo pipefail

FFMPEG=${FFMPEG:-ffmpeg}
WORK=${WORK:-${TMPDIR:-/tmp}/snugshelf-m3-spike}
SECONDS_LEN=${SECONDS_LEN:-90}
BITRATE=${BITRATE:-80000}
SRC="$WORK/source-${BITRATE}k-${SECONDS_LEN}s.mkv"
CORES=$(getconf _NPROCESSORS_ONLN)
mkdir -p "$WORK"

kib() { du -sk "$1" | awk '{print $1}'; }

make_source() {
  [[ -s "$SRC" ]] && return
  echo "Erzeuge Quelle $SRC (einmalig) …" >&2
  "$FFMPEG" -hide_banner -loglevel error -y \
    -f lavfi -i "testsrc2=size=3840x2160:rate=24000/1001,noise=alls=12:allf=t+u,format=yuv420p10le" \
    -f lavfi -i "anoisesrc=color=pink:sample_rate=48000,pan=5.1|c0=c0|c1=c0|c2=c0|c3=c0|c4=c0|c5=c0" \
    -t "$SECONDS_LEN" -map 0:v -map 1:a \
    -c:v libx265 -preset ultrafast -x265-params "log-level=error:bitrate=$BITRATE:vbv-maxrate=$BITRATE:vbv-bufsize=$((BITRATE * 2)):keyint=48" \
    -c:a eac3 -b:a 640k "$SRC"
}

# Ein Remux wie im Server: Video und Audio kopieren, HLS-fMP4 mit 6-s-Segmenten.
remux_one() { # $1 Zielordner, $2 Zusatzoptionen vor -i
  mkdir -p "$1"
  # shellcheck disable=SC2086
  "$FFMPEG" -hide_banner -loglevel error -nostdin $2 -i "$SRC" -map 0:v:0 -map 0:a:0 -c copy \
    -f hls -hls_time 6 -hls_playlist_type vod -hls_segment_type fmp4 \
    -hls_fmp4_init_filename init.mp4 -hls_segment_filename "$1/seg%05d.m4s" "$1/index.m3u8"
}

run_remux() { # $1 N, $2 Modus (burst|realtime)
  local n=$1 mode=$2 opts="" dir="$WORK/out-$2-$1"
  [[ $mode == realtime ]] && opts="-readrate 1"
  rm -rf "$dir"; mkdir -p "$dir"
  local t0 t1 u0 s0 u1 s1
  child_cpu; u0=$CPU_U s0=$CPU_S
  t0=$(now)
  for i in $(seq 1 "$n"); do remux_one "$dir/s$i" "$opts" & done
  wait
  t1=$(now)
  child_cpu; u1=$CPU_U s1=$CPU_S
  local wall cpu kb
  wall=$(awk -v a="$t0" -v b="$t1" 'BEGIN{printf "%.2f", b-a}')
  cpu=$(awk -v a="$u0" -v b="$s0" -v c="$u1" -v d="$s1" 'BEGIN{printf "%.2f", (c+d)-(a+b)}')
  kb=$(kib "$dir")
  awk -v n="$n" -v m="$mode" -v w="$wall" -v c="$cpu" -v kb="$kb" -v cores="$CORES" -v len="$SECONDS_LEN" 'BEGIN{
    printf "%-8s N=%-3d Wand %7.1f s  CPU %7.1f s (%5.1f %% von %d Kernen, %.3f Kern je Session)  geschrieben %7.0f MiB  %7.1f MiB/s  je Session %.2fx Echtzeit\n",
      m, n, w, c, 100*c/w/cores, cores, c/w/n, kb/1024, kb/1024/w, len/w }'
  rm -rf "$dir"
}

now() { local t; t=$(date +%s.%N); [[ $t == *N ]] && t=$(perl -MTime::HiRes=time -e 'printf "%.3f\n", time'); echo "$t"; }
# Summe user/sys aller beendeten Kindprozesse dieser Shell (Sekunden).
# times muss in dieser Shell laufen (in einer Subshell zählt es deren Kinder), deshalb über eine Datei.
child_cpu() {
  times > "$WORK/times"
  read -r CPU_U CPU_S < <(awk 'NR==2{ gsub(",", ".", $0); split($1,u,"m"); split($2,s,"m"); printf "%.3f %.3f\n", u[1]*60+u[2], s[1]*60+s[2] }' "$WORK/times")
}

case "${1:-}" in
  remux)
    shift
    make_source
    ls -l "$SRC" >&2
    echo "Kerne $CORES, Quelle $(kib "$SRC") KiB, $SECONDS_LEN s, Video ${BITRATE} kbit/s, Ziel $WORK"
    if (($#)); then burst=("$@"); rt=("$@"); else burst=(1 2 4 8); rt=(4 8 16); fi
    [[ ${BURST:-1} == 1 ]] && for n in "${burst[@]}"; do run_remux "$n" burst; done
    for n in "${rt[@]}"; do run_remux "$n" realtime; done
    ;;
  direct)
    url=$2; shift 2
    if (($#)); then ns=("$@"); else ns=(1 4 8); fi
    for n in "${ns[@]}"; do
      t0=$(now)
      for i in $(seq 1 "$n"); do curl -s -o /dev/null -w '%{size_download}\n' "$url" > "$WORK/curl-$i" & done
      wait
      t1=$(now)
      bytes=$(cat "$WORK"/curl-* | awk '{s+=$1} END{print s}')
      rm -f "$WORK"/curl-*
      awk -v n="$n" -v b="$bytes" -v a="$t0" -v c="$t1" 'BEGIN{ w=c-a; printf "direct N=%-3d %8.1f MiB in %6.2f s = %7.1f MiB/s gesamt, %6.1f MiB/s je Client (%.0f Mbit/s)\n", n, b/1048576, w, b/1048576/w, b/1048576/w/n, b*8/w/n/1e6 }'
    done
    ;;
  *) sed -n '2,10p' "$0"; exit 2 ;;
esac

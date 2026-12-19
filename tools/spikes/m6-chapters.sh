#!/usr/bin/env bash
# Spike M6 S4 "Chapters": chapter coverage of a media folder (result and context: tools/spikes/m6-chapters.md).
#
# Usage:   tools/spikes/m6-chapters.sh <folder>
# Setup:   ffprobe on PATH (or FFPROBE=/path/to/ffprobe, e.g. jellyfin-ffmpeg), perl (for millisecond timing),
#          bash 3.2 or newer, macOS or Linux. Nothing is installed or written into the folder.
# Runtime: one ffprobe call per video file; about 20 to 100 ms per file on a local disk, minutes for a large
#          library on a cold network share. Runs single-threaded and read-only.
#
# Walks <folder> recursively, probes every video file with -show_chapters only (the file name is never printed)
# and prints totals: files per container, files with chapters, histogram of chapter counts, probe time (total,
# median, p95). Paste only this output into the result file, never file names or folder names.
set -euo pipefail

if [ $# -ne 1 ] || [ ! -d "$1" ]; then
  echo "usage: $0 <folder>" >&2
  exit 2
fi
FFPROBE=${FFPROBE:-ffprobe}
command -v "$FFPROBE" >/dev/null 2>&1 || { echo "ffprobe not found (set FFPROBE)" >&2; exit 2; }
command -v perl >/dev/null 2>&1 || { echo "perl not found (needed for ms timing)" >&2; exit 2; }

TMP=$(mktemp -d "${TMPDIR:-/tmp}/m6-chapters.XXXXXX")
trap 'rm -rf "$TMP"' EXIT
ROWS="$TMP/rows"
: > "$ROWS"

# Prints "<ms> <chapter count> <exit code>" for one file; the path stays an argument, never shell-parsed.
probe_one() {
  perl -MTime::HiRes=time -e '
    my ($bin, $file) = @ARGV;
    my $t = time;
    my $pid = open(my $fh, "-|") // die;
    if (!$pid) { open(STDERR, ">", "/dev/null"); exec($bin, "-v", "error", "-show_entries", "chapter=id", "-of", "csv=p=0", "--", $file) or exit 127; }
    my $n = 0; $n++ while (<$fh>);
    close($fh);
    printf("%.1f %d %d\n", (time - $t) * 1000, $n, $? >> 8);
  ' "$FFPROBE" "$1"
}

while IFS= read -r -d '' file; do
  base=${file##*/}
  ext=$(printf '%s' "${base##*.}" | tr '[:upper:]' '[:lower:]')
  result=$(probe_one "$file")
  printf '%s %s\n' "$ext" "$result" >> "$ROWS"
done < <(find "$1" -type f \( -iname '*.mkv' -o -iname '*.mp4' -o -iname '*.m4v' -o -iname '*.avi' -o -iname '*.mov' \
  -o -iname '*.ts' -o -iname '*.m2ts' -o -iname '*.wmv' -o -iname '*.webm' -o -iname '*.mpg' -o -iname '*.mpeg' \
  -o -iname '*.flv' \) -print0)

LC_ALL=C awk '
function bucket(n) { return n == 0 ? "0" : n == 1 ? "1" : n <= 5 ? "2-5" : n <= 10 ? "6-10" : n <= 20 ? "11-20" : n <= 50 ? "21-50" : "51+" }
function sortms(   i, j, t) { for (i = 2; i <= ok; i++) { t = ms[i]; for (j = i - 1; j >= 1 && ms[j] > t; j--) ms[j + 1] = ms[j]; ms[j + 1] = t } }
{
  files++
  ext[$1]++
  if ($4 != 0) { failed++; next }
  ok++
  ms[ok] = $2 + 0; total += $2
  c = $3 + 0
  hist[bucket(c)]++
  if (c > 0) { with++; sum += c; if (c > max) max = c; withExt[$1]++ }
}
END {
  printf "files total:            %d\n", files
  printf "probe failed:           %d\n", failed
  printf "files with chapters:    %d", with
  if (ok > 0) printf " (%.1f %%)", 100 * with / ok
  printf "\nchapters total:         %d (max per file %d)\n", sum, max
  print "per container (files / with chapters):"
  for (e in ext) printf "  %-6s %6d / %d\n", e, ext[e], withExt[e]
  print "chapter count histogram (files):"
  n = split("0 1 2-5 6-10 11-20 21-50 51+", order, " ")
  for (i = 1; i <= n; i++) printf "  %-6s %6d\n", order[i], hist[order[i]]
  if (ok > 0) {
    sortms()
    med = (ok % 2) ? ms[(ok + 1) / 2] : (ms[ok / 2] + ms[ok / 2 + 1]) / 2
    p95 = ms[int(0.95 * ok + 0.999999)]
    printf "probe time: total %.2f s, median %.1f ms, p95 %.1f ms\n", total / 1000, med, p95
  }
}' "$ROWS"

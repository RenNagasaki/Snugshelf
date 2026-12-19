#!/usr/bin/env bash
# Installiert jellyfin-ffmpeg aus repo.jellyfin.org (Spike b, DEPLOYMENT): Runtime-Image und CI-Testjobs nutzen
# dasselbe Paket, sonst weichen HLS-fMP4-Flags und Tonemapping ab. Nur Ubuntu 24.04 „noble“ (aspnet/sdk:10.0), amd64 und arm64.
# Ergebnis: /usr/lib/jellyfin-ffmpeg/{ffmpeg,ffprobe,vainfo}. Die Version ist gepinnt, die „Über“-Seite nennt ihren Quell-Tag (GPL).
set -euo pipefail
source "$(dirname "$0")/lib/apt-repo.sh"

# Einzige Stelle der Version. Quell-Tag dazu: v${JELLYFIN_FFMPEG_VERSION%-noble} (tools/check-licenses.mjs liest diese Zeile).
JELLYFIN_FFMPEG_VERSION="${JELLYFIN_FFMPEG_VERSION:-8.1.3-2-noble}"

apt_require_noble install-jellyfin-ffmpeg
arch="$(dpkg --print-architecture)"
case "$arch" in
  amd64|arm64) ;;
  *) echo "install-jellyfin-ffmpeg: unsupported architecture '$arch'" >&2; exit 1 ;;
esac

apt_begin
apt_add_repo jellyfin "https://repo.jellyfin.org/jellyfin_team.gpg.key" https://repo.jellyfin.org/ubuntu noble main "$arch"
apt-get install -y --no-install-recommends "jellyfin-ffmpeg8=${JELLYFIN_FFMPEG_VERSION}"
apt_end

/usr/lib/jellyfin-ffmpeg/ffmpeg -hide_banner -version | head -n 1

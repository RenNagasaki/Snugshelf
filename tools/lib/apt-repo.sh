# Gemeinsame Teile der apt-Installskripte (install-jellyfin-ffmpeg.sh, install-postgresql-client.sh).
# Nur zum Einbinden per `source`. Ubuntu noble.

# Bricht ab, wenn das System nicht Ubuntu noble ist. $1 = Name des aufrufenden Skripts.
apt_require_noble() {
  . /etc/os-release
  if [ "${VERSION_CODENAME:-}" != "noble" ]; then
    echo "$1: needs Ubuntu noble, found '${VERSION_CODENAME:-unknown}'" >&2
    exit 1
  fi
}

# apt-get update und curl/gnupg/ca-certificates, soweit sie fehlen. Was hier dazukommt, merkt sich APT_TEMP_PACKAGES.
apt_begin() {
  export DEBIAN_FRONTEND=noninteractive
  apt-get update
  APT_TEMP_PACKAGES=()
  local p
  for p in curl gnupg ca-certificates; do
    dpkg -s "$p" >/dev/null 2>&1 || APT_TEMP_PACKAGES+=("$p")
  done
  if [ "${#APT_TEMP_PACKAGES[@]}" -gt 0 ]; then
    apt-get install -y --no-install-recommends "${APT_TEMP_PACKAGES[@]}"
  fi
}

# Legt Schlüssel und deb822-Quelle an und liest die Paketlisten neu.
# $1 Name, $2 Schlüssel-URL (ASCII-armored), $3 URIs, $4 Suites, $5 Components, $6 Architectures (optional)
apt_add_repo() {
  local name="$1" key_url="$2" uris="$3" suites="$4" components="$5" arch="${6:-}"
  local keyring="/etc/apt/keyrings/$name.gpg"
  install -d -m 0755 /etc/apt/keyrings
  curl -fsSL "$key_url" | gpg --dearmor --yes -o "$keyring"
  chmod 0644 "$keyring"
  {
    echo "Types: deb"
    echo "URIs: $uris"
    echo "Suites: $suites"
    echo "Components: $components"
    [ -z "$arch" ] || echo "Architectures: $arch"
    echo "Signed-By: $keyring"
  } > "/etc/apt/sources.list.d/$name.sources"
  apt-get update
}

# Entfernt curl und gnupg wieder, wenn apt_begin sie installiert hat. ca-certificates bleibt (HTTPS zu TMDB, *arr, Plex).
apt_end() {
  local remove=() p
  for p in "${APT_TEMP_PACKAGES[@]}"; do
    [ "$p" = "ca-certificates" ] || remove+=("$p")
  done
  if [ "${#remove[@]}" -gt 0 ]; then
    apt-get purge -y --auto-remove "${remove[@]}"
  fi
  rm -rf /var/lib/apt/lists/*
}

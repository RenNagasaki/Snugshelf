#!/usr/bin/env bash
# Node 24 (D58) in ein Image ohne Node, z. B. dotnet/sdk für license:check. Lädt das aktuelle v24-Release von
# nodejs.org und prüft es gegen SHASUMS256.txt. Nur Linux amd64/arm64.
set -euo pipefail
MAJOR="${NODE_MAJOR:-24}"
base="https://nodejs.org/dist/latest-v${MAJOR}.x"
case "$(uname -m)" in
  x86_64) arch=x64 ;;
  aarch64|arm64) arch=arm64 ;;
  *) echo "install-node: unsupported architecture $(uname -m)" >&2; exit 1 ;;
esac
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
curl -fsSL "$base/SHASUMS256.txt" -o "$tmp/SHASUMS256.txt"
file="$(grep -oE "node-v[0-9.]+-linux-${arch}\.tar\.gz" "$tmp/SHASUMS256.txt" | head -n 1)"
curl -fsSL "$base/$file" -o "$tmp/$file"
(cd "$tmp" && grep " $file\$" SHASUMS256.txt | sha256sum -c -)
tar -xzf "$tmp/$file" -C /usr/local --strip-components=1 --exclude='*.md' --exclude=LICENSE
node --version

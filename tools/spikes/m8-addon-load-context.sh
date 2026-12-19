#!/usr/bin/env bash
# Spike M8 "Addon load context" (result and context: tools/spikes/m8-addon-load-context.md, ADDONS.md section 4.2).
#
# Usage:   tools/spikes/m8-addon-load-context.sh
# Setup:   .NET SDK of global.json on PATH, git, tar, network for the NuGet restore. No Docker.
# Runtime: about one to three minutes (restore and five small builds), single run.
#
# Copies the inputs (tracked and untracked, not ignored) into a temp folder and builds and runs everything there, so
# nothing is written into the checkout. Publishes the fixture addons old, new, future and leaky, builds the host and
# runs the checks C1 to C8. Exit 0 all PASS, 1 any FAIL, 2 setup error. Only the host's lines are meant for the
# result file: build output can contain local paths.
set -euo pipefail

if [ $# -ne 0 ]; then
  echo "usage: $0" >&2
  exit 2
fi
command -v dotnet >/dev/null 2>&1 || { echo "dotnet not found" >&2; exit 2; }
REPO=$(git -C "$(dirname "$0")" rev-parse --show-toplevel) || exit 2

CORES=$(nproc 2>/dev/null || sysctl -n hw.ncpu)
CAP=$(( CORES * 8 / 10 ))
[ "$CAP" -ge 1 ] || CAP=1

TMP=$(mktemp -d "${TMPDIR:-/tmp}/m8-addon-load-context.XXXXXX")
trap 'rm -rf "$TMP"' EXIT
# The physical path: on macOS the temp folder sits behind a symlink, and MSBuild then sees projects under two paths.
TMP=$(cd "$TMP" && pwd -P)
mkdir -p "$TMP/repo" "$TMP/addons"

( cd "$REPO" && git ls-files -z --cached --others --exclude-standard -- \
    src/Snugshelf.Core src/Snugshelf.Data src/Snugshelf.Data.Sqlite \
    Directory.Build.props Directory.Packages.props nuget.config global.json \
    tools/spikes/m8-addon-load-context \
  | tar --null -T - -cf - ) | tar -xf - -C "$TMP/repo" || { echo "setup: copy failed" >&2; exit 2; }

SPIKE="$TMP/repo/tools/spikes/m8-addon-load-context"
build() {
  dotnet "$@" -c Release -nologo -v q "-maxcpucount:$CAP" >"$TMP/build.log" 2>&1 || {
    echo "setup: dotnet $1 $2 failed (log below)" >&2
    cat "$TMP/build.log" >&2
    exit 2
  }
}
for addon in old new future leaky; do
  project="Spike.Addon.$(printf '%s' "${addon:0:1}" | tr '[:lower:]' '[:upper:]')${addon:1}"
  build publish "$SPIKE/$project" -o "$TMP/addons/$addon"
done
# No -o for the host: it would redirect the referenced src projects as well.
build build "$SPIKE/Spike.Host"

set +e
dotnet "$SPIKE/Spike.Host/bin/Release/net10.0/Spike.Host.dll" --addons "$TMP/addons" --db "$TMP/spike.db"
code=$?
set -e
exit "$code"

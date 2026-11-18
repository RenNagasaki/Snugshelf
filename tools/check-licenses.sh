#!/usr/bin/env bash
# Lizenzen aller ausgelieferten NuGet- und npm-Abhängigkeiten gegen die Allowlist (D14), erzeugt THIRD-PARTY-NOTICES.md.
# Braucht dotnet (global.json) und Node 24, web/node_modules muss installiert sein (npm ci).
# Aufruf: tools/check-licenses.sh [Ausgabedatei, Standard THIRD-PARTY-NOTICES.md]
set -euo pipefail
cd "$(dirname "$0")/.."
exec node tools/check-licenses.mjs "$@"

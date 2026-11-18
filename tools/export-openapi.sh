#!/usr/bin/env bash
# Schreibt docs/api/openapi.json aus dem Server (M0 T5). Der Debug-Build erzeugt die Datei selbst
# (Microsoft.Extensions.ApiDescription.Server, siehe Snugshelf.Server.csproj), dieses Skript ist nur der Einstieg dafür.
# CI (openapi:check): danach `git diff --exit-code docs/api/openapi.json`. Web-Typen danach: cd web && npm run api:generate
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet build src/Snugshelf.Server/Snugshelf.Server.csproj -c Debug --nologo -v q
test -s docs/api/openapi.json
echo "export-openapi: docs/api/openapi.json"

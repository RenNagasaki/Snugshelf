#!/usr/bin/env bash
# Erzeugt eine EF-Migration in BEIDEN Provider-Projekten im selben Schritt (DATABASE.md „Migrationen“).
# Aufruf: tools/add-migration.sh <Name>     (aus dem Repo-Wurzelverzeichnis oder von überall)
# Danach: tools/check-migrations.sh, beide Migrationen einchecken.
set -euo pipefail

name="${1:-}"
if [[ ! "$name" =~ ^[A-Z][A-Za-z0-9]+$ ]]; then
  echo "usage: tools/add-migration.sh <Name>   (PascalCase, z. B. AddLibraries)" >&2
  exit 64
fi

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"
dotnet tool restore >/dev/null
dotnet build Snugshelf.slnx --nologo -v q

for provider in Postgres Sqlite; do
  project="src/Snugshelf.Data.$provider"
  echo "== $provider"
  dotnet ef migrations add "$name" --no-build --project "$project" --startup-project "$project" \
    --context SnugshelfDbContext --output-dir Migrations
done

"$root/tools/check-migrations.sh"

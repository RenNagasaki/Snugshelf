#!/usr/bin/env bash
# CI-Prüfung migrations:check (DATABASE.md, M0 T6), auch lokal:
# 1) Je Provider: hat das Modell Änderungen ohne Migration? (dotnet ef migrations has-pending-model-changes)
# 2) Beide Provider haben dieselben Migrationen in derselben Reihenfolge (Namen ohne Zeitstempel).
# Exit 0 = in Ordnung.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"
dotnet tool restore >/dev/null
dotnet build Snugshelf.slnx --nologo -v q

names() {
  # Migrations/<Zeitstempel>_<Name>.cs ohne Designer- und Snapshot-Dateien
  find "src/Snugshelf.Data.$1/Migrations" -maxdepth 1 -name '[0-9]*_*.cs' ! -name '*.Designer.cs' -exec basename {} .cs \; \
    | sort | sed 's/^[0-9]*_//'
}

status=0
for provider in Postgres Sqlite; do
  project="src/Snugshelf.Data.$provider"
  echo "== $provider: has-pending-model-changes"
  if ! dotnet ef migrations has-pending-model-changes --no-build --project "$project" --startup-project "$project" --context SnugshelfDbContext; then
    echo "$provider: Modell geändert ohne Migration. tools/add-migration.sh <Name> ausführen." >&2
    status=1
  fi
done

echo "== beide Provider, gleiche Migrationen"
if ! diff <(names Postgres) <(names Sqlite); then
  echo "Postgres und SQLite haben unterschiedliche Migrationen (links Postgres, rechts SQLite). Immer tools/add-migration.sh nutzen." >&2
  status=1
fi

exit $status

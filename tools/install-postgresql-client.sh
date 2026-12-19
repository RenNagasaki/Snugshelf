#!/usr/bin/env bash
# postgresql-client für ALLE unterstützten Postgres-Majors (D25) aus dem PGDG-Repo: Backup und Restore wählen den
# Client passend zum Server (DATABASE). Nur Ubuntu noble.
# Seit der GA von PG 19 (19.11.2026) liegt postgresql-client-19 in „main“, die Vorab-Komponente „19“ braucht es nicht mehr.
set -euo pipefail
source "$(dirname "$0")/lib/apt-repo.sh"

PG_CLIENT_MAJORS="${PG_CLIENT_MAJORS:-18 19}"
PGDG_COMPONENTS="${PGDG_COMPONENTS:-main}"

apt_require_noble install-postgresql-client
apt_begin
apt_add_repo pgdg "https://www.postgresql.org/media/keys/ACCC4CF8.asc" https://apt.postgresql.org/pub/repos/apt noble-pgdg "$PGDG_COMPONENTS"
packages=()
for major in $PG_CLIENT_MAJORS; do
  packages+=("postgresql-client-$major")
done
apt-get install -y --no-install-recommends "${packages[@]}"
apt_end

for major in $PG_CLIENT_MAJORS; do
  "/usr/lib/postgresql/$major/bin/pg_dump" --version
done

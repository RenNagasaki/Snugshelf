#!/usr/bin/env bash
# Benchmarks der Ausstiegskriterien (ROADMAP M1, Anleitung docs/DEPLOYMENT.md "Benchmarks (Referenz-Hardware)").
# Startet alle Tests mit dem Trait Category=Benchmark nacheinander (Release, eine Testklasse zur Zeit, die Läufe brauchen
# viel Speicher) und hängt die Messwerte an bench-results/<datum>-<host>.txt an.
#
#   tools/bench.sh                                   alle Benchmarks
#   tools/bench.sh --filter-class '*ImageBenchmark'  weitere Argumente gehen an dotnet test (Microsoft.Testing.Platform)
#
# Umgebung: SNUGSHELF_TEST_PG (Postgres auf der gemessenen Platte, sonst Testcontainers), SNUGSHELF_BENCHMARK_COMPARE=1
# (Postgres-Vergleich für die reinen SQLite-Kriterien), SNUGSHELF_BENCHMARK_MEDIA[_TYPE] (reale Dateien für ffprobe),
# TMPDIR (Temp-Ordner auf der gemessenen Platte), DOTNET_PROCESSOR_COUNT (Kerne auf die Referenz begrenzen).
set -euo pipefail

cd "$(dirname "$0")/.."
mkdir -p bench-results
out="$PWD/bench-results/$(date +%F)-$(hostname -s).txt"

cpus=$(getconf _NPROCESSORS_ONLN 2>/dev/null || echo "?")
{
  echo "# $(date -u +%FT%TZ) $(hostname -s) $(uname -sm), CPUs ${cpus}, DOTNET_PROCESSOR_COUNT=${DOTNET_PROCESSOR_COUNT:-unset}," \
    "TMPDIR=${TMPDIR:-unset}, Postgres $([ -n "${SNUGSHELF_TEST_PG:-}" ] && echo "SNUGSHELF_TEST_PG" || echo "Testcontainers")," \
    "commit $(git rev-parse --short HEAD 2>/dev/null || echo "?")"
} >>"$out"

export SNUGSHELF_BENCHMARK=1
export SNUGSHELF_BENCHMARK_OUT="$out"

dotnet build tests/Snugshelf.IntegrationTests/Snugshelf.IntegrationTests.csproj -c Release -m:4 --nologo -v quiet
status=0
dotnet test --project tests/Snugshelf.IntegrationTests/Snugshelf.IntegrationTests.csproj -c Release --no-build \
  --filter-trait "Category=Benchmark" --parallel none --show-live-output on "$@" || status=$?

echo "Messwerte: $out"
grep -v '^#' "$out" | tail -n 40 || true
exit "$status"

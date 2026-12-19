#!/bin/sh
# Baut den Snapshot für den GitHub-Mirror (DEPLOYMENT „Veröffentlichung“): Branch `snapshot` ohne Eltern-Commit mit
# dem Baum dieses Checkouts, ohne die CLAUDE.md-Dateien. Dasselbe Skript läuft in `privacy-gate` (prüft danach den
# Baum von HEAD) und in `mirror:github` (pusht ihn), beide sehen also genau denselben Stand.
# Prüft den Index und bricht mit exit 1 ab, wenn darin noch etwas liegt, das nicht nach GitHub gehört:
# eine CLAUDE.md, eine Datei unter .claude/ außer verify.js oder der Hostname der GitLab-Instanz bzw. ihrer Registry
# (kommen aus CI_SERVER_HOST/CI_REGISTRY, stehen also nirgends im Repo).
set -eu

: "${CI_SERVER_HOST:?CI_SERVER_HOST fehlt (nur in der CI oder von Hand gesetzt)}"
registry_host="${CI_REGISTRY:-}"
registry_host="${registry_host%%:*}"

git checkout -q --orphan snapshot
# --orphan behält den Index: ohne `git add` bleibt der Baum genau der des Pipeline-Commits.
git ls-files -z -- '*CLAUDE.md' | xargs -0 -r git rm --cached -q --

fail=0
claude_md="$(git ls-files -- '*CLAUDE.md')"
if [ -n "$claude_md" ]; then
  echo "ERROR: CLAUDE.md im Snapshot:"; echo "$claude_md"; fail=1
fi
dot_claude="$(git ls-files -- .claude | grep -v -x '.claude/verify.js' || true)"
if [ -n "$dot_claude" ]; then
  echo "ERROR: Dateien unter .claude/ im Snapshot (erlaubt ist nur .claude/verify.js):"; echo "$dot_claude"; fail=1
fi
set -- -e "$CI_SERVER_HOST"
[ -n "$registry_host" ] && [ "$registry_host" != "$CI_SERVER_HOST" ] && set -- "$@" -e "$registry_host"
hosts="$(git grep --cached -I -l -i -F "$@" || true)"
if [ -n "$hosts" ]; then
  echo "ERROR: Hostname der GitLab-Instanz oder Registry im Snapshot:"; echo "$hosts"; fail=1
fi
[ "$fail" = 0 ] || exit 1

git -c user.name="${GITLAB_USER_NAME:-snapshot}" -c user.email="${GITLAB_USER_EMAIL:-snapshot@example.org}" \
  commit -q -m "Snugshelf ${CI_COMMIT_TAG:-${CI_COMMIT_SHORT_SHA:-snapshot}}"
echo "snapshot $(git rev-parse HEAD): $(git ls-files | wc -l) Dateien"

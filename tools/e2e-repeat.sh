#!/usr/bin/env bash
# Runs named Playwright e2e projects CI-like (job `e2e` in .gitlab-ci.yml) in a loop on the configured Docker endpoint
# and keeps the evidence of every failing iteration. Usage: tools/e2e-repeat.sh --help
set -euo pipefail

usage() {
  cat <<'EOF'
Usage: tools/e2e-repeat.sh --project <name> [--project <name> ...] [options]
       tools/e2e-repeat.sh --cleanup <run id>

Iteration 1 runs the projects with their dependency chain; iterations 2..N run them with --no-deps against
the same servers. Iteration 1 is reported apart (chain) from 2..N.

Options:
  --project <name>       Playwright project (repeatable), e.g. prefix-livetv-webkit
  --grep <regex>         Playwright --grep for the named projects (dependency projects always run in full)
  --repeat <n>           total iterations including the chain run (default 1)
  --image <ref>          app image to test (default: build the working tree's Dockerfile for linux/amd64)
  --web-build            build web/ locally and swap it into the app containers (default)
  --no-web-build         test the web build inside the image
  --lan                  also start the lan server like CI (needed for lan-* projects)
  --env <KEY=VALUE>      extra environment for iterations 2..N (repeatable); the chain runs as in CI
  --out <dir>            evidence directory (default web/e2e-results/repeat-<run id>)
  --keep-image           keep the image built from the working tree and print its tag (reuse it with --image)
  --expect-endpoint <n>  abort unless `docker info --format '{{.Name}}'` prints <n>
  --cleanup <run id>     remove containers, networks and the built image left by an aborted run
  -h, --help             this text

Exit codes: 0 all iterations passed or skipped, 1 an iteration failed, 2 the dependency chain failed,
3 setup failed (Docker, build, served web build), 64 usage error.
EOF
}

die_usage() { echo "e2e-repeat: $*" >&2; echo "see tools/e2e-repeat.sh --help" >&2; exit 64; }
die() { echo "e2e-repeat: ERROR: $*" >&2; exit 3; }
log() { echo "e2e-repeat: $*"; }

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
LABEL_KEY=snugshelf.e2e-repeat.run
PLATFORM=linux/amd64
LAN_PLACEHOLDER=http://192.0.2.1:9/

PROJECTS=()
GREP=
REPEAT=1
IMAGE=
WEB_BUILD=1
LAN=0
EXTRA_ENV=()
OUT=
KEEP_IMAGE=0
EXPECT_ENDPOINT=
CLEANUP_ID=

need_value() { [ "$#" -ge 2 ] && [ -n "$2" ] || die_usage "$1 needs a value"; }
while [ "$#" -gt 0 ]; do
  case "$1" in
    --project) need_value "$@"; PROJECTS+=("$2"); shift 2 ;;
    --grep) need_value "$@"; GREP="$2"; shift 2 ;;
    --repeat) need_value "$@"; REPEAT="$2"; shift 2 ;;
    --image) need_value "$@"; IMAGE="$2"; shift 2 ;;
    --web-build) WEB_BUILD=1; shift ;;
    --no-web-build) WEB_BUILD=0; shift ;;
    --lan) LAN=1; shift ;;
    --env) need_value "$@"; case "$2" in [A-Za-z_]*=*) EXTRA_ENV+=("$2") ;; *) die_usage "--env expects KEY=VALUE, got '$2'" ;; esac; shift 2 ;;
    --out) need_value "$@"; OUT="$2"; shift 2 ;;
    --keep-image) KEEP_IMAGE=1; shift ;;
    --expect-endpoint) need_value "$@"; EXPECT_ENDPOINT="$2"; shift 2 ;;
    --cleanup) need_value "$@"; CLEANUP_ID="$2"; shift 2 ;;
    -h|--help) usage; exit 0 ;;
    *) die_usage "unknown argument '$1'" ;;
  esac
done

valid_run_id() { [[ "$1" =~ ^[a-z0-9][a-z0-9-]*$ ]]; }

check_endpoint() {
  local name
  name="$(docker info --format '{{.Name}}')" || die "docker info failed (no Docker endpoint)"
  log "docker endpoint: $name"
  if [ -n "$EXPECT_ENDPOINT" ] && [ "$name" != "$EXPECT_ENDPOINT" ]; then
    die "endpoint is '$name', expected '$EXPECT_ENDPOINT'; nothing started"
  fi
}

remove_run() {
  local id="$1" ids
  ids="$(docker ps -aq --filter "label=$LABEL_KEY=$id")" || true
  # shellcheck disable=SC2086
  [ -z "$ids" ] || docker rm -f -v $ids >/dev/null || true
  ids="$(docker network ls -q --filter "label=$LABEL_KEY=$id")" || true
  # shellcheck disable=SC2086
  [ -z "$ids" ] || docker network rm $ids >/dev/null || true
  if [ "${2:-remove-image}" = remove-image ]; then
    ids="$(docker image ls -q --filter "label=$LABEL_KEY=$id" | sort -u)" || true
    # shellcheck disable=SC2086
    [ -z "$ids" ] || docker rmi -f $ids >/dev/null || true
  fi
}

if [ -n "$CLEANUP_ID" ]; then
  valid_run_id "$CLEANUP_ID" || die_usage "invalid run id '$CLEANUP_ID'"
  check_endpoint
  remove_run "$CLEANUP_ID"
  log "removed the leftovers of run $CLEANUP_ID"
  exit 0
fi

[ "${#PROJECTS[@]}" -gt 0 ] || die_usage "at least one --project is required"
[[ "$REPEAT" =~ ^[1-9][0-9]*$ ]] || die_usage "--repeat must be a positive integer"
for p in "${PROJECTS[@]}"; do
  case "$p" in
    prefix|prefix-*) ;;
    lan|lan-*) [ "$LAN" = 1 ] || die_usage "project '$p' needs --lan" ;;
    *) die_usage "project '$p' is neither a prefix nor a lan project" ;;
  esac
done
grep -q '"node_modules/@playwright/test"' "$ROOT/web/package-lock.json" || die "no @playwright/test in web/package-lock.json"

RUN="$(date +%Y%m%d%H%M%S)-$$"
OUT="${OUT:-$ROOT/web/e2e-results/repeat-$RUN}"
mkdir -p "$OUT"
OUT="$(cd "$OUT" && pwd)"
NET="e2e-repeat-$RUN"
APP_PREFIX="e2e-repeat-$RUN-prefix"
APP_LAN="e2e-repeat-$RUN-lan"
RUNNER="e2e-repeat-$RUN-runner"
SETUP_TOKEN="e2e-setup-token-$RUN"
BUILT_IMAGE=
APPS=("$APP_PREFIX")
[ "$LAN" = 0 ] || APPS+=("$APP_LAN")
LABELS=(--label "$LABEL_KEY=$RUN" --label docker-host.keep=true)

cleanup() {
  local code=$?
  trap - EXIT INT TERM
  for app in "${APPS[@]}"; do
    docker logs --timestamps "$app" > "$OUT/${app##*-}.log" 2>&1 || true
  done
  if [ "$KEEP_IMAGE" = 1 ] && [ -n "$BUILT_IMAGE" ]; then
    remove_run "$RUN" keep-image
    log "kept image $BUILT_IMAGE (reuse with --image $BUILT_IMAGE, remove with --cleanup $RUN)"
  else
    remove_run "$RUN"
  fi
  log "run $RUN cleaned up, evidence in $OUT"
  exit "$code"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

log "run id $RUN (leftovers after a hard abort: tools/e2e-repeat.sh --cleanup $RUN)"
check_endpoint

if [ "$WEB_BUILD" = 1 ]; then
  log "building web/ locally"
  [ -d "$ROOT/web/node_modules" ] || (cd "$ROOT/web" && npm ci --no-audit --no-fund)
  (cd "$ROOT/web" && npm run build) || die "npm run build failed"
  ENTRY="$(grep -o 'assets/index-[A-Za-z0-9_-]*\.js' "$ROOT/src/Snugshelf.Server/wwwroot/index.html" | head -n 1)" || true
  [ -n "$ENTRY" ] || die "no hashed entry asset in the local wwwroot/index.html"
  log "local web build entry: $ENTRY"
fi

if [ -z "$IMAGE" ]; then
  BUILT_IMAGE="snugshelf-e2e-repeat:$RUN"
  log "building $BUILT_IMAGE ($PLATFORM) from the working tree"
  docker build --platform "$PLATFORM" --label "$LABEL_KEY=$RUN" -t "$BUILT_IMAGE" "$ROOT" || die "image build failed"
  IMAGE="$BUILT_IMAGE"
fi

docker network create "${LABELS[@]}" "$NET" >/dev/null

APP_ENV=(
  -e SNUGSHELF__Database__Provider=sqlite
  -e SNUGSHELF__Import__TestSource=true
  -e SNUGSHELF__Http__RateLimits__Auth__PermitLimit=1000
  -e SNUGSHELF__Http__RateLimits__Api__PermitLimit=100000
  -e SNUGSHELF__LiveTv__Profiles__0__Key=1080p
  -e SNUGSHELF__LiveTv__Profiles__0__Width=320
  -e SNUGSHELF__LiveTv__Profiles__0__Height=180
  -e SNUGSHELF__LiveTv__Profiles__0__Fps=25
  -e SNUGSHELF__LiveTv__Profiles__0__VideoBitrate=600000
  -e SNUGSHELF__LiveTv__Profiles__1__Key=720p
  -e SNUGSHELF__LiveTv__Profiles__1__Width=256
  -e SNUGSHELF__LiveTv__Profiles__1__Height=144
  -e SNUGSHELF__LiveTv__Profiles__1__Fps=25
  -e SNUGSHELF__LiveTv__Profiles__1__VideoBitrate=300000
  -e SNUGSHELF__LiveTv__MaxActiveChannels=2
  -e "SNUGSHELF__Setup__Token=$SETUP_TOKEN"
)

wait_healthy() {
  local i
  for i in $(seq 90); do
    if docker exec "$1" snugshelf healthcheck >/dev/null 2>&1; then return 0; fi
    sleep 2
  done
  docker exec "$1" snugshelf healthcheck || die "$1 not healthy after 90 attempts"
}

base_path() { if [ "$1" = "$APP_PREFIX" ]; then echo /snug/; else echo /; fi; }

fetch_in() {
  docker run --rm --network "container:$1" busybox:1.37.0 wget -q -O- "http://127.0.0.1:8420$2"
}

log "starting app containers from $IMAGE"
docker run -d --name "$APP_PREFIX" "${LABELS[@]}" --platform "$PLATFORM" --network "$NET" -p 0:8420 \
  "${APP_ENV[@]}" -e SNUGSHELF__Http__BaseUrl=/snug "$IMAGE" >/dev/null
if [ "$LAN" = 1 ]; then
  docker run -d --name "$APP_LAN" "${LABELS[@]}" --platform "$PLATFORM" --network "$NET" -p 0:8420 \
    "${APP_ENV[@]}" "$IMAGE" >/dev/null
fi
for app in "${APPS[@]}"; do
  arch="$(docker image inspect --format '{{.Os}}/{{.Architecture}}' "$(docker inspect --format '{{.Image}}' "$app")")"
  [ "$arch" = "$PLATFORM" ] || die "$app runs $arch, expected $PLATFORM"
  docker cp "$ROOT/web/e2e/fixtures/media/." "$app:/media"
  docker exec -u 0 "$app" chown -R 1000:1000 /media/cleanup
  docker exec -u 1000:1000 "$app" sh -c 'test -w /media/cleanup/prefix && test -w /media/cleanup/lan' \
    || die "/media/cleanup in $app not writable"
  docker exec -u 0 -i "$app" sh -s -- /usr/lib/jellyfin-ffmpeg/ffmpeg /media/playback < "$ROOT/web/e2e/make-media.sh"
  docker exec -u 0 -i "$app" sh -s -- /usr/lib/jellyfin-ffmpeg/ffmpeg /media-livetv < "$ROOT/web/e2e/make-media.sh"
done
for app in "${APPS[@]}"; do wait_healthy "$app"; done

if [ "$WEB_BUILD" = 1 ]; then
  for app in "${APPS[@]}"; do
    docker exec -u 0 "$app" sh -c 'rm -rf /app/wwwroot && mkdir /app/wwwroot'
    docker cp "$ROOT/src/Snugshelf.Server/wwwroot/." "$app:/app/wwwroot"
    docker exec -u 0 "$app" chmod -R a+rX /app/wwwroot
    # SpaIndex renders index.html once per process, only a restart serves the new build.
    docker restart "$app" >/dev/null
  done
  for app in "${APPS[@]}"; do
    wait_healthy "$app"
    path="$(base_path "$app")"
    served="$(fetch_in "$app" "$path" | grep -o 'assets/index-[A-Za-z0-9_-]*\.js' | head -n 1)" || true
    [ "$served" = "$ENTRY" ] || die "$app serves '${served:-no entry asset}' at $path, local build is '$ENTRY'"
    fetch_in "$app" "$path$ENTRY" >/dev/null || die "$app does not serve $path$ENTRY"
    log "$app serves the local web build ($ENTRY)"
  done
fi

port_of() { docker port "$1" 8420/tcp | head -n 1 | sed 's/.*://'; }
PREFIX_URL="http://127.0.0.1:$(port_of "$APP_PREFIX")/snug/"
LAN_URL="$LAN_PLACEHOLDER"
if [ "$LAN" = 1 ]; then
  lan_ip="$(docker inspect --format "{{(index .NetworkSettings.Networks \"$NET\").IPAddress}}" "$APP_LAN")"
  [ -n "$lan_ip" ] || die "no address of $APP_LAN on $NET"
  LAN_URL="http://$lan_ip:8420/"
fi
PW="$(grep -A1 '"node_modules/@playwright/test"' "$ROOT/web/package-lock.json" | sed -n 's/.*"version": "\(.*\)".*/\1/p')"
log "prefix $PREFIX_URL, lan $LAN_URL, playwright $PW"

RUNNER_ENV=(
  -e CI=1 -e "E2E_SETUP_TOKEN=$SETUP_TOKEN" -e E2E_MEDIA_PATH=/media -e E2E_MEDIA_GENERATED=1
  -e "E2E_PREFIX_URL=$PREFIX_URL" -e "E2E_LAN_URL=$LAN_URL"
)
ITER_ENV=()
for kv in ${EXTRA_ENV[@]+"${EXTRA_ENV[@]}"}; do ITER_ENV+=(-e "$kv"); done
# Host network like CI: the prefix URL stays on loopback (secure context) and the lan app is reached on its bridge address.
docker run -d --name "$RUNNER" "${LABELS[@]}" --network host --ipc host --cpus 4 --memory 8g -w /e2e/web \
  "${RUNNER_ENV[@]}" "mcr.microsoft.com/playwright:v$PW-noble" sleep infinity >/dev/null

tar_flags=()
if tar --version 2>/dev/null | grep -q bsdtar; then tar_flags=(--no-mac-metadata --no-xattrs); fi
COPYFILE_DISABLE=1 tar ${tar_flags[@]+"${tar_flags[@]}"} -C "$ROOT/web" --exclude=./node_modules --exclude=./e2e-results -cf - . \
  | docker exec -i "$RUNNER" sh -c 'mkdir -p /e2e/web && tar -C /e2e/web -xf - 2>/dev/null'
docker exec "$RUNNER" npm ci --no-audit --no-fund --ignore-scripts > "$OUT/npm-ci.log" 2>&1 \
  || die "npm ci in the Playwright container failed, see $OUT/npm-ci.log"

reach() { docker exec "$RUNNER" node -e 'fetch(process.argv[1]).then((r) => process.exit(r.ok ? 0 : 1), () => process.exit(1))' "$1"; }
reach "${PREFIX_URL%/snug/}/health/live" || die "the Playwright container cannot reach $PREFIX_URL"
if [ "$LAN" = 1 ]; then reach "${LAN_URL}health/live" || die "the Playwright container cannot reach $LAN_URL"; fi

# Prints "<tests> <failed> <skipped> <dependency tests> <dependency failed>" from a Playwright JUnit file
# (testsuite hostname = project name).
junit_counts() {
  # shellcheck disable=SC2016
  node -e '
    const [file, list] = process.argv.slice(1);
    const targets = new Set(list.split(","));
    const xml = require("node:fs").readFileSync(file, "utf8");
    const n = { t: 0, f: 0, s: 0, dt: 0, df: 0 };
    for (const m of xml.matchAll(/<testsuite\s([^>]*)>/g)) {
      const a = Object.fromEntries([...m[1].matchAll(/(\w+)="([^"]*)"/g)].map((x) => [x[1], x[2]]));
      const tests = Number(a.tests ?? 0), failed = Number(a.failures ?? 0) + Number(a.errors ?? 0);
      if (targets.has(a.hostname)) { n.t += tests; n.f += failed; n.s += Number(a.skipped ?? 0); }
      else { n.dt += tests; n.df += failed; }
    }
    console.log(`${n.t} ${n.f} ${n.s} ${n.dt} ${n.df}`);
  ' "$1" "$2"
}

PROJECT_ARGS=()
for p in "${PROJECTS[@]}"; do PROJECT_ARGS+=("--project=$p"); done
PROJECT_LIST="$(IFS=,; echo "${PROJECTS[*]}")"
GREP_ARGS=()
[ -z "$GREP" ] || GREP_ARGS=(--grep "$GREP")

PASSED=0 FAILED=0 SKIPPED=0 ANY_FAILED=0 CHAIN_LINE=
for n in $(seq 1 "$REPEAT"); do
  dir="$OUT/iter-$n"
  mkdir -p "$dir"
  deps=() env_args=()
  [ "$n" = 1 ] || { deps=(--no-deps); env_args=(${ITER_ENV[@]+"${ITER_ENV[@]}"}); }
  started=$SECONDS
  set +e
  docker exec -e "PLAYWRIGHT_JUNIT_OUTPUT_FILE=/e2e/web/e2e-results/junit-iter-$n.xml" ${env_args[@]+"${env_args[@]}"} "$RUNNER" \
    npx playwright test "${PROJECT_ARGS[@]}" ${deps[@]+"${deps[@]}"} ${GREP_ARGS[@]+"${GREP_ARGS[@]}"} \
    "--output=e2e-results/iter-$n" > "$dir/playwright.log" 2>&1
  code=$?
  set -e
  seconds=$((SECONDS - started))

  status=passed
  counts="0 0 0 0 0"
  junit=yes
  if docker cp "$RUNNER:/e2e/web/e2e-results/junit-iter-$n.xml" "$dir/junit.xml" >/dev/null 2>&1; then
    counts="$(junit_counts "$dir/junit.xml" "$PROJECT_LIST")"
  else
    status=failed junit=no
  fi
  read -r tests failed skipped dep_tests dep_failed <<<"$counts"
  if [ "$status" = failed ] || [ "$failed" -gt 0 ] || [ "$dep_failed" -gt 0 ]; then status=failed
  elif [ "$tests" = 0 ] || [ "$skipped" -gt 0 ]; then status=skipped
  elif [ "$code" != 0 ]; then status=failed
  fi
  detail="tests $tests, failed $failed, skipped $skipped, playwright exit $code, ${seconds} s"

  if [ "$status" = failed ] || [ "$n" = 1 ]; then
    docker cp "$RUNNER:/e2e/web/e2e-results/iter-$n/." "$dir/" >/dev/null 2>&1 || true
    for app in "${APPS[@]}"; do docker logs --timestamps "$app" > "$dir/${app##*-}.log" 2>&1 || true; done
  fi
  docker exec "$RUNNER" rm -rf "/e2e/web/e2e-results/iter-$n" || true

  if [ "$n" = 1 ]; then
    missing=
    for p in "${PROJECTS[@]}"; do
      case "$p" in *livetv*)
        run="${p%%-*}"
        docker exec "$RUNNER" test -f "/e2e/web/e2e-results/livetv-setup-$run.json" || missing="$missing livetv-setup-$run.json" ;;
      esac
    done
    if [ "$junit" = no ] || [ "$dep_failed" -gt 0 ] || [ -n "$missing" ]; then
      echo "iteration 1 (chain): chain failed (JUnit $junit, dependency tests $dep_tests, failed $dep_failed${missing:+, missing$missing}; $detail)"
      echo "chain failed, evidence in $dir"
      exit 2
    fi
    CHAIN_LINE="iteration 1 (chain): $status (dependency tests $dep_tests; $detail)"
    echo "$CHAIN_LINE"
  else
    echo "iteration $n: $status ($detail)"
    case "$status" in passed) PASSED=$((PASSED + 1)) ;; failed) FAILED=$((FAILED + 1)) ;; skipped) SKIPPED=$((SKIPPED + 1)) ;; esac
  fi
  if [ "$status" = failed ]; then ANY_FAILED=1; echo "  evidence: $dir"; fi
done

echo "$CHAIN_LINE"
echo "$((REPEAT - 1)) iterations, $PASSED passed, $FAILED failed, $SKIPPED skipped"
[ "$ANY_FAILED" = 0 ] || exit 1

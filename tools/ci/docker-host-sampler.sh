#!/bin/sh
# Load samples of the machine behind $DOCKER_HOST, format "Docker host samples" in docs/plans/2026-12-02-pg18-diagnosis.md.
# Usage: docker-host-sampler.sh start <out-file> | stop <out-file>. Never fails the job: warns and exits 0.
# Engine API via curl (the SDK image has no docker CLI); without curl (docker:27 image) via the docker CLI.
set -u

IMAGE_NAME=busybox
IMAGE_TAG=1.37
NAME="diag-host-${CI_JOB_ID:-local}"
SAMPLE_INTERVAL=10
# Upper bound of the helper's life (2 h), in case `stop` never runs.
MAX_SAMPLES=720

warn() { echo "docker-host-sampler: $*" >&2; exit 0; }

# Runs inside the helper. One line without tabs: json_string escapes only backslashes and double quotes.
HELPER_SCRIPT='printf "utc\tload1\tload5\trunnable\tcpu_user\tcpu_nice\tcpu_system\tcpu_idle\tcpu_iowait\tcpu_irq\tcpu_softirq\tcpu_steal\tncpu\n"; i=0; while [ $i -lt '"$MAX_SAMPLES"' ]; do read l1 l5 x rq rest < /proc/loadavg; set -- $(head -n 1 /proc/stat); printf "%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\n" $(date -u +%Y-%m-%dT%H:%M:%SZ) $l1 $l5 ${rq%%/*} $2 $3 $4 $5 $6 $7 $8 $9 $(nproc); i=$((i + 1)); sleep '"$SAMPLE_INTERVAL"'; done'

api_setup() {
  [ -n "${DOCKER_HOST:-}" ] || return 1
  case "$DOCKER_HOST" in
    unix://*) API_SOCKET="${DOCKER_HOST#unix://}"; API_URL="http://localhost" ;;
    tcp://*)
      API_SOCKET=""
      if [ -n "${DOCKER_CERT_PATH:-}" ]; then API_URL="https://${DOCKER_HOST#tcp://}"; else API_URL="http://${DOCKER_HOST#tcp://}"; fi ;;
    *) return 1 ;;
  esac
}

# api <max-seconds> <method> <path> [curl args...]: body on stdout, fails on HTTP >= 400.
api() {
  max="$1"; method="$2"; path="$3"; shift 3
  if [ -n "$API_SOCKET" ]; then
    curl -fsS --max-time "$max" -X "$method" --unix-socket "$API_SOCKET" "$@" "$API_URL$path"
  elif [ -n "${DOCKER_CERT_PATH:-}" ]; then
    curl -fsS --max-time "$max" -X "$method" --cacert "$DOCKER_CERT_PATH/ca.pem" --cert "$DOCKER_CERT_PATH/cert.pem" \
      --key "$DOCKER_CERT_PATH/key.pem" "$@" "$API_URL$path"
  else
    curl -fsS --max-time "$max" -X "$method" "$@" "$API_URL$path"
  fi
}

json_string() {
  printf '%s' "$1" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g'
}

# Engine log stream without TTY: frames of an 8-byte header (byte 0 stream, bytes 4-7 big-endian size) plus payload.
demux() {
  od -An -v -tu1 | awk '
    { for (f = 1; f <= NF; f++) bytes[n++] = $f }
    END {
      p = 0
      while (p + 8 <= n) {
        size = ((bytes[p + 4] * 256 + bytes[p + 5]) * 256 + bytes[p + 6]) * 256 + bytes[p + 7]
        stream = bytes[p]; p += 8
        for (e = p + size; p < e && p < n; p++) if (stream == 1) printf "%c", bytes[p]
      }
    }'
}

start_api() {
  if ! api 10 GET "/images/$IMAGE_NAME:$IMAGE_TAG/json" -o /dev/null 2>/dev/null; then
    api 300 POST "/images/create?fromImage=$IMAGE_NAME&tag=$IMAGE_TAG" -o /dev/null || warn "pull of $IMAGE_NAME:$IMAGE_TAG failed"
    api 10 GET "/images/$IMAGE_NAME:$IMAGE_TAG/json" -o /dev/null 2>/dev/null || warn "$IMAGE_NAME:$IMAGE_TAG missing after the pull"
  fi
  api 10 DELETE "/containers/$NAME?force=1" -o /dev/null 2>/dev/null
  body="{\"Image\":\"$IMAGE_NAME:$IMAGE_TAG\",\"Cmd\":[\"sh\",\"-c\",\"$(json_string "$HELPER_SCRIPT")\"],\"Labels\":{\"snugshelf.diag\":\"1\"},\"HostConfig\":{\"NanoCpus\":100000000,\"Memory\":33554432,\"AutoRemove\":false}}"
  api 30 POST "/containers/create?name=$NAME" -H 'Content-Type: application/json' -d "$body" -o /dev/null || warn "create of $NAME failed"
  api 30 POST "/containers/$NAME/start" -o /dev/null || warn "start of $NAME failed"
}

stop_api() {
  api 10 GET "/containers/$NAME/json" -o /dev/null 2>/dev/null || warn "no helper container $NAME, nothing to stop"
  tmp="$out.part"
  if api 30 GET "/containers/$NAME/logs?stdout=1" -o "$tmp"; then
    demux <"$tmp" >"$out" || echo "docker-host-sampler: demultiplexing the logs of $NAME failed" >&2
  else
    echo "docker-host-sampler: no logs of $NAME" >&2
  fi
  rm -f "$tmp"
  api 30 DELETE "/containers/$NAME?force=1" -o /dev/null || warn "removing $NAME failed"
}

start_cli() {
  docker rm -f "$NAME" >/dev/null 2>&1
  docker run -d --name "$NAME" --label snugshelf.diag=1 --cpus 0.1 --memory 32m "$IMAGE_NAME:$IMAGE_TAG" sh -c "$HELPER_SCRIPT" >/dev/null \
    || warn "start of $NAME failed"
}

stop_cli() {
  docker inspect "$NAME" >/dev/null 2>&1 || warn "no helper container $NAME, nothing to stop"
  docker logs "$NAME" >"$out.part" 2>/dev/null && mv "$out.part" "$out" || { rm -f "$out.part"; echo "docker-host-sampler: no logs of $NAME" >&2; }
  docker rm -f "$NAME" >/dev/null 2>&1 || warn "removing $NAME failed"
}

command="${1:-}"
out="${2:-}"
case "$command" in start|stop) ;; *) warn "usage: docker-host-sampler.sh start|stop <out-file>" ;; esac
[ -n "$out" ] || warn "usage: docker-host-sampler.sh start|stop <out-file>"
mkdir -p "$(dirname "$out")" || warn "cannot create the directory of $out"

if command -v curl >/dev/null 2>&1; then
  api_setup || warn "DOCKER_HOST is not set or not tcp:// or unix://"
  "${command}_api"
elif command -v docker >/dev/null 2>&1; then
  "${command}_cli"
else
  warn "neither curl nor docker available"
fi
exit 0

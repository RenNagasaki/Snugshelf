#!/bin/sh
# Load samples of the machine behind $DOCKER_HOST, format "Docker host samples" in docs/plans/2026-12-02-pg18-diagnosis.md.
# Usage: docker-host-sampler.sh start <out-file> | stop <out-file>. Never fails the job: warns and exits 0.
# Engine API via curl (the SDK image has no docker CLI); without curl (docker:27 image) via the docker CLI.
set -u

IMAGE_NAME=busybox
IMAGE_TAG=1.37
NAME="diag-host-${CI_JOB_ID:-local}"
# Upper bound of the helper's life (2 h), in case `stop` never runs.
MAX_SAMPLES=720

warn() { echo "docker-host-sampler: $*" >&2; exit 0; }

TICK_SECONDS=0.5
TICKS_PER_SAMPLE=20
CGROUP_MOUNT=/host-cgroup
# Container cgroups on the endpoint: systemd driver (Docker host VM), cgroupfs driver (dind).
CGROUP_GLOBS="$CGROUP_MOUNT/system.slice/docker-*.scope $CGROUP_MOUNT/docker/*"

# Runs inside the helper. Every part is one line without tabs: json_string escapes only backslashes and double quotes.
# stdout: one host row per sample. stderr (fd 3): one row per container cgroup per sample (needs the cgroup bind mount).
# tick_gap_max_ms is the longest gap between /proc/uptime reads every TICK_SECONDS, so a freeze of the whole VM
# shorter than the sample interval still shows.
HELPER_PSI='psi() { set -- $(cat "$1" 2>/dev/null); ps=${5#total=}; pf=${10#total=}; }'
HELPER_HOST='host_row() { gap_ms=$1; psi /proc/pressure/cpu; hcs=$ps; psi /proc/pressure/memory; hms=$ps; hmf=$pf; psi /proc/pressure/io; his=$ps; hif=$pf; ma=; while read k v rest; do case $k in MemAvailable:) ma=$v;; esac; done < /proc/meminfo; mf=; as=0; while read k v; do case $k in pgmajfault) mf=$v;; allocstall_*) as=$((as + v));; esac; done < /proc/vmstat; read l1 l5 x rq rest < /proc/loadavg; set -- $(head -n 1 /proc/stat); printf "%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\n" $(date -u +%Y-%m-%dT%H:%M:%SZ) $l1 $l5 ${rq%%/*} $2 $3 $4 $5 $6 $7 $8 $9 $(nproc) "$gap_ms" "$hcs" "$hms" "$hmf" "$his" "$hif" "$ma" "$mf" "$as"; }'
HELPER_CONTAINERS='container_rows() { now=$(date -u +%Y-%m-%dT%H:%M:%SZ); for d in '"$CGROUP_GLOBS"'; do [ -r "$d/cpu.stat" ] || continue; id=${d##*/}; id=${id#docker-}; id=${id%.scope}; id=${id%"${id#????????????}"}; cu=; ct=; while read k v; do case $k in usage_usec) cu=$v;; throttled_usec) ct=$v;; esac; done < "$d/cpu.stat"; mc=; read mc < "$d/memory.current"; mh=; mx=; mo=; while read k v; do case $k in high) mh=$v;; max) mx=$v;; oom_kill) mo=$v;; esac; done < "$d/memory.events"; psi "$d/cpu.pressure"; ccs=$ps; psi "$d/memory.pressure"; cms=$ps; cmf=$pf; psi "$d/io.pressure"; printf "%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\n" "$now" "$id" "$cu" "$ct" "$mc" "$mh" "$mx" "$mo" "$ccs" "$cms" "$cmf" "$ps" "$pf" >&3; done 2>/dev/null; }'
HELPER_LOOP='printf "utc\tload1\tload5\trunnable\tcpu_user\tcpu_nice\tcpu_system\tcpu_idle\tcpu_iowait\tcpu_irq\tcpu_softirq\tcpu_steal\tncpu\ttick_gap_max_ms\tpsi_cpu_some_us\tpsi_mem_some_us\tpsi_mem_full_us\tpsi_io_some_us\tpsi_io_full_us\tmem_available_kb\tpgmajfault\tallocstall\n"; printf "utc\tid\tcpu_usage_us\tcpu_throttled_us\tmem_current\tmem_high_events\tmem_max_events\toom_kills\tpsi_cpu_some_us\tpsi_mem_some_us\tpsi_mem_full_us\tpsi_io_some_us\tpsi_io_full_us\n" >&2; exec 3>&2; host_row 0; container_rows; read u rest < /proc/uptime; prev=${u%.*}${u#*.}; i=0; while [ $i -lt '"$MAX_SAMPLES"' ]; do gap=0; n=0; while [ $n -lt '"$TICKS_PER_SAMPLE"' ]; do sleep '"$TICK_SECONDS"'; read u rest < /proc/uptime; t=${u%.*}${u#*.}; [ $((t - prev)) -gt $gap ] && gap=$((t - prev)); prev=$t; n=$((n + 1)); done; host_row $((gap * 10)); container_rows; i=$((i + 1)); done'
HELPER_SCRIPT="$HELPER_PSI; $HELPER_HOST; $HELPER_CONTAINERS; $HELPER_LOOP"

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
# demux <stream>: 1 = stdout, 2 = stderr.
demux() {
  od -An -v -tu1 | awk -v want="$1" '
    { for (f = 1; f <= NF; f++) bytes[n++] = $f }
    END {
      p = 0
      while (p + 8 <= n) {
        size = ((bytes[p + 4] * 256 + bytes[p + 5]) * 256 + bytes[p + 6]) * 256 + bytes[p + 7]
        stream = bytes[p]; p += 8
        for (e = p + size; p < e && p < n; p++) if (stream == want) printf "%c", bytes[p]
      }
    }'
}

start_api() {
  if ! api 10 GET "/images/$IMAGE_NAME:$IMAGE_TAG/json" -o /dev/null 2>/dev/null; then
    api 300 POST "/images/create?fromImage=$IMAGE_NAME&tag=$IMAGE_TAG" -o /dev/null || warn "pull of $IMAGE_NAME:$IMAGE_TAG failed"
    api 10 GET "/images/$IMAGE_NAME:$IMAGE_TAG/json" -o /dev/null 2>/dev/null || warn "$IMAGE_NAME:$IMAGE_TAG missing after the pull"
  fi
  api 10 DELETE "/containers/$NAME?force=1" -o /dev/null 2>/dev/null
  head="{\"Image\":\"$IMAGE_NAME:$IMAGE_TAG\",\"Cmd\":[\"sh\",\"-c\",\"$(json_string "$HELPER_SCRIPT")\"],\"Labels\":{\"snugshelf.diag\":\"1\"},\"HostConfig\":{\"NanoCpus\":100000000,\"Memory\":33554432,\"AutoRemove\":false"
  if ! api 30 POST "/containers/create?name=$NAME" -H 'Content-Type: application/json' -d "$head,\"Binds\":[\"/sys/fs/cgroup:$CGROUP_MOUNT:ro\"]}}" -o /dev/null; then
    echo "docker-host-sampler: create with the cgroup mount failed, host rows only" >&2
    api 30 POST "/containers/create?name=$NAME" -H 'Content-Type: application/json' -d "$head}}" -o /dev/null || warn "create of $NAME failed"
  fi
  api 30 POST "/containers/$NAME/start" -o /dev/null || warn "start of $NAME failed"
}

stop_api() {
  api 10 GET "/containers/$NAME/json" -o /dev/null 2>/dev/null || warn "no helper container $NAME, nothing to stop"
  tmp="$out.part"
  if api 30 GET "/containers/$NAME/logs?stdout=1&stderr=1" -o "$tmp"; then
    demux 1 <"$tmp" >"$out" && demux 2 <"$tmp" >"$containers_out" \
      || echo "docker-host-sampler: demultiplexing the logs of $NAME failed" >&2
  else
    echo "docker-host-sampler: no logs of $NAME" >&2
  fi
  rm -f "$tmp"
  # Containers still present, to name the ids of the container rows. The Engine lists "Id" right before "Names".
  { printf 'id\tname\n'; api 10 GET "/containers/json?all=1" | tr '{' '\n' \
      | sed -n "s/^\"Id\":\"\([0-9a-f]\{12\}\)[0-9a-f]*\",\"Names\":\[\"\/\([^\"]*\)\".*/\1$TAB\2/p"; } >"$names_out" \
    || echo "docker-host-sampler: listing the containers failed" >&2
  api 30 DELETE "/containers/$NAME?force=1" -o /dev/null || warn "removing $NAME failed"
}

start_cli() {
  docker rm -f "$NAME" >/dev/null 2>&1
  if ! docker run -d --name "$NAME" --label snugshelf.diag=1 --cpus 0.1 --memory 32m -v "/sys/fs/cgroup:$CGROUP_MOUNT:ro" \
    "$IMAGE_NAME:$IMAGE_TAG" sh -c "$HELPER_SCRIPT" >/dev/null; then
    echo "docker-host-sampler: start with the cgroup mount failed, host rows only" >&2
    docker rm -f "$NAME" >/dev/null 2>&1
    docker run -d --name "$NAME" --label snugshelf.diag=1 --cpus 0.1 --memory 32m "$IMAGE_NAME:$IMAGE_TAG" sh -c "$HELPER_SCRIPT" >/dev/null \
      || warn "start of $NAME failed"
  fi
}

stop_cli() {
  docker inspect "$NAME" >/dev/null 2>&1 || warn "no helper container $NAME, nothing to stop"
  docker logs "$NAME" >"$out.part" 2>"$containers_out" && mv "$out.part" "$out" || { rm -f "$out.part"; echo "docker-host-sampler: no logs of $NAME" >&2; }
  { printf 'id\tname\n'; docker ps -a --format '{{.ID}}\t{{.Names}}'; } >"$names_out" || echo "docker-host-sampler: listing the containers failed" >&2
  docker rm -f "$NAME" >/dev/null 2>&1 || warn "removing $NAME failed"
}

command="${1:-}"
out="${2:-}"
case "$command" in start|stop) ;; *) warn "usage: docker-host-sampler.sh start|stop <out-file>" ;; esac
[ -n "$out" ] || warn "usage: docker-host-sampler.sh start|stop <out-file>"
mkdir -p "$(dirname "$out")" || warn "cannot create the directory of $out"
containers_out="${out%.tsv}-containers.tsv"
names_out="${out%.tsv}-names.tsv"
TAB=$(printf '\t')

if command -v curl >/dev/null 2>&1; then
  api_setup || warn "DOCKER_HOST is not set or not tcp:// or unix://"
  "${command}_api"
elif command -v docker >/dev/null 2>&1; then
  "${command}_cli"
else
  warn "neither curl nor docker available"
fi
exit 0

#!/usr/bin/env bash
# Load samples of the CI test job, format "Load samples" in docs/plans/2026-12-02-pg18-diagnosis.md.
# Usage: test-load-sampler.sh <out-file> [interval-s]; runs until SIGTERM. Env: PG_HOST, PGPASSWORD, DOCKER_HOST, DOCKER_CERT_PATH.
set -u

out="${1:?usage: test-load-sampler.sh <out-file> [interval-s]}"
interval="${2:-10}"

trap 'exit 0' TERM INT

utc_now() {
  local now
  now="$(date -u +%Y-%m-%dT%H:%M:%S.%3NZ 2>/dev/null)"
  case "$now" in
    *N*|"") date -u +%Y-%m-%dT%H:%M:%S.000Z ;;
    *) printf '%s\n' "$now" ;;
  esac
}

with_timeout() {
  local seconds="$1"; shift
  if command -v timeout >/dev/null 2>&1; then timeout "$seconds" "$@"; else "$@"; fi
}

loadavg_fields() {
  local l1 l5 runq rest
  if read -r l1 l5 _ runq rest 2>/dev/null </proc/loadavg; then
    printf '%s\t%s\t%s' "$l1" "$l5" "${runq%%/*}"
  else
    printf '\t\t'
  fi
}

cpu_fields() {
  local label user nice system idle iowait irq softirq steal rest
  if read -r label user nice system idle iowait irq softirq steal rest 2>/dev/null </proc/stat && [ "$label" = cpu ]; then
    printf '%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s' "$user" "$nice" "$system" "$idle" "$iowait" "$irq" "$softirq" "$steal"
  else
    printf '\t\t\t\t\t\t\t'
  fi
}

cgroup_usage() {
  local key value
  if [ -r /sys/fs/cgroup/cpu.stat ]; then
    while read -r key value; do
      if [ "$key" = usage_usec ]; then printf '%s' "$value"; return; fi
    done </sys/fs/cgroup/cpu.stat
  fi
}

test_proc_fields() {
  if [ ! -r /proc/self/stat ]; then printf '\t\t\t'; return; fi
  local count=0 ticks=0 threads=0 rss_kb=0 dir cmd stat key value unit
  for dir in /proc/[0-9]*; do
    cmd="$(tr '\0' ' ' 2>/dev/null <"$dir/cmdline")" || continue
    case "$cmd" in *Snugshelf.*) ;; *) continue ;; esac
    case "$cmd" in *Tests*) ;; *) continue ;; esac
    stat="$(cat "$dir/stat" 2>/dev/null)" || continue
    # The comm field may contain spaces; utime and stime are fields 12 and 13 after it.
    set -- ${stat##*) }
    [ $# -ge 13 ] || continue
    count=$((count + 1))
    ticks=$((ticks + ${12} + ${13}))
    while read -r key value unit; do
      case "$key" in
        Threads:) threads=$((threads + value)) ;;
        VmRSS:) rss_kb=$((rss_kb + value)) ;;
      esac
    done 2>/dev/null <"$dir/status"
  done
  printf '%s\t%s\t%s\t%s' "$count" "$ticks" "$threads" "$(awk -v kb="$rss_kb" 'BEGIN { printf "%.1f", kb / 1024 }')"
}

pg_fields() {
  local row=""
  if [ -n "${PG_HOST:-}" ] && command -v psql >/dev/null 2>&1; then
    # The sampler's own connection is left out, it would count as an active client backend.
    row="$(PGCONNECT_TIMEOUT=2 with_timeout 2 psql -h "$PG_HOST" -U "${PGUSER:-postgres}" -d postgres -X -A -t -F $'\t' -c \
      "select (select count(*) from pg_database),
              count(*),
              count(*) filter (where state = 'active'),
              count(*) filter (where state = 'active' and wait_event is not null)
         from pg_stat_activity where backend_type = 'client backend' and pid <> pg_backend_pid()" 2>/dev/null)" || row=""
  fi
  case "$row" in
    *$'\t'*$'\t'*$'\t'*) printf '%s' "$row" ;;
    *) printf '\t\t\t' ;;
  esac
}

docker_containers() {
  [ -n "${DOCKER_HOST:-}" ] || return 0
  command -v curl >/dev/null 2>&1 || return 0
  local args=(-fsS --max-time 3) url body
  case "$DOCKER_HOST" in
    unix://*) args+=(--unix-socket "${DOCKER_HOST#unix://}"); url="http://localhost" ;;
    tcp://*)
      if [ -n "${DOCKER_CERT_PATH:-}" ]; then
        args+=(--cacert "$DOCKER_CERT_PATH/ca.pem" --cert "$DOCKER_CERT_PATH/cert.pem" --key "$DOCKER_CERT_PATH/key.pem")
        url="https://${DOCKER_HOST#tcp://}"
      else
        url="http://${DOCKER_HOST#tcp://}"
      fi ;;
    *) return 0 ;;
  esac
  body="$(curl "${args[@]}" "$url/containers/json" 2>/dev/null)" || return 0
  case "$body" in \[*) printf '%s' "$body" | grep -o '"Id":' | wc -l | tr -d ' ' ;; esac
}

# Runs one probe in a subshell; a failed or malformed probe yields <count> empty fields, so columns never shift.
probe() {
  local count="$1" value tabs empty=""
  value="$( ("$2") 2>/dev/null)" || value=""
  tabs="${value//[!$'\t']/}"
  if [ "${#tabs}" -ne $((count - 1)) ] || [[ "$value" == *$'\n'* ]]; then
    while [ "${#empty}" -lt $((count - 1)) ]; do empty+=$'\t'; done
    value="$empty"
  fi
  printf '%s' "$value"
}

mkdir -p "$(dirname "$out")"
printf 'utc\tload1\tload5\trunnable\tcpu_user\tcpu_nice\tcpu_system\tcpu_idle\tcpu_iowait\tcpu_irq\tcpu_softirq\tcpu_steal\tcgroup_usage_usec\ttest_procs\ttest_cpu_ticks\ttest_threads\ttest_rss_mb\tpg_dbs\tpg_conns\tpg_active\tpg_waiting\tdocker_containers\n' >"$out"

while :; do
  printf '%s\t%s\t%s\t%s\t%s\t%s\t%s\n' "$(utc_now)" "$(probe 3 loadavg_fields)" "$(probe 8 cpu_fields)" \
    "$(probe 1 cgroup_usage)" "$(probe 4 test_proc_fields)" "$(probe 4 pg_fields)" "$(probe 1 docker_containers)" >>"$out"
  # Sleep in the background so SIGTERM ends the sampler at once instead of after the interval.
  sleep "$interval" &
  wait $! 2>/dev/null
done

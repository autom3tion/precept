#!/usr/bin/env bash
# The dashboard's acceptance check (spec: Performance requirements). Not on CI: timing on shared
# agents is noise. Runs the 8-browser suite five times per condition and compares medians against
# the dashboard switched off.
set -euo pipefail
cd "$(dirname "$0")/.."

RUNS="${RUNS:-5}"
PORT="${PORT:-5399}"
root="eng/dashboard-benchmark"
work="$(mktemp -d)"
export PRECEPT_DASHBOARD_FILE="$work/dashboard.json"

dotnet build "$root/Benchmark.Tests/Benchmark.Tests.csproj" -c Release -v q -nologo
dotnet build "$root/Viewer/Viewer.csproj" -c Release -v q -nologo
dotnet build src/Precept.Dashboard/Precept.Dashboard.csproj -c Release -v q -nologo
suite="$root/Benchmark.Tests/bin/Release/net10.0/Benchmark.Tests"
viewer="$root/Viewer/bin/Release/net10.0/Viewer"
# The apphost is named after the assembly, not the tool command, so run the dll.
dashboard=(dotnet src/Precept.Dashboard/bin/Release/net10.0/Precept.Dashboard.dll)

# One untimed run: installs the browser if needed and warms the disk cache.
PRECEPT_DASHBOARD__ENABLED=false "$suite" >/dev/null || true

now() { python3 -c 'import time; print(time.time())'; }

# time_runs <label> -> prints the median seconds of RUNS runs
time_runs() {
  local times=()
  for _ in $(seq "$RUNS"); do
    local start end
    start=$(now)
    "$suite" >/dev/null
    end=$(now)
    times+=("$(python3 -c "print($end - $start)")")
  done
  printf '%s\n' "${times[@]}" | sort -n | sed -n "$(( (RUNS + 1) / 2 ))p"
}

pids=()
cleanup() { for p in "${pids[@]:-}"; do kill "$p" 2>/dev/null || true; done; rm -rf "$work"; }
trap cleanup EXIT

echo "baseline: dashboard switched off"
base=$(PRECEPT_DASHBOARD__ENABLED=false time_runs)

echo "condition 1: dashboard not running"
idle=$(time_runs)

echo "condition 2: dashboard running, no page"
"${dashboard[@]}" --no-browser --port "$PORT" >/dev/null & pids+=($!)
sleep 2
open_=$(time_runs)

echo "condition 3: thumbnails and one full view"
"$viewer" "$PORT" 2>"$work/viewer.log" & pids+=($!)
sleep 1
watched=$(time_runs)

report() { # label median limit%
  python3 - "$1" "$2" "$base" "$3" <<'EOF'
import sys
label, median, base, limit = sys.argv[1], float(sys.argv[2]), float(sys.argv[3]), float(sys.argv[4])
slow = (median / base - 1) * 100
print(f"{label:<40} {median:7.2f}s  {slow:+6.2f}%  (limit {limit:.0f}%)  {'PASS' if slow <= limit else 'FAIL'}")
EOF
}

echo
printf '%-40s %7.2fs\n' "switched off (baseline)" "$base"
report "not running" "$idle" 1
report "running, no page" "$open_" 2
report "thumbnails + one full view" "$watched" 5
echo "viewer: $(tail -n 1 "$work/viewer.log" 2>/dev/null || echo 'no frames reported')"

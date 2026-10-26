#!/usr/bin/env bash
# The dashboard's acceptance check (spec: Performance requirements). Not on CI: timing on shared
# agents is noise. Runs the 8-browser suite five times per condition and compares medians against a
# run that opens no pipe, as a run on a build agent does.
set -euo pipefail
cd "$(dirname "$0")/.."

RUNS="${RUNS:-5}"
PORT="${PORT:-5399}"
root="eng/dashboard-benchmark"
work="$(mktemp -d)"
export PRECEPT_DASHBOARD_FILE="$work/dashboard.json"

# The dashboard follows the runs of listed projects only. Its list is the file beside the address
# file; this lists the benchmark's own folder, so the dashboard finds the runs timed below.
bench_folder="$(cd "$root/Benchmark.Tests" && pwd)"
printf '{"folders":["%s"],"projects":[]}\n' "$bench_folder" > "$work/dashboard-projects.json"

dotnet build "$root/Benchmark.Tests/Benchmark.Tests.csproj" -c Release -v q -nologo
dotnet build "$root/Viewer/Viewer.csproj" -c Release -v q -nologo
dotnet build "$root/PageCheck/PageCheck.csproj" -c Release -v q -nologo
dotnet build src/Precept.Dashboard/Precept.Dashboard.csproj -c Release -v q -nologo
suite="$root/Benchmark.Tests/bin/Release/net10.0/Benchmark.Tests"
viewer="$root/Viewer/bin/Release/net10.0/Viewer"
pagecheck="$root/PageCheck/bin/Release/net10.0/PageCheck"
# The apphost is named after the assembly, not the tool command, so run the dll.
dashboard=(dotnet src/Precept.Dashboard/bin/Release/net10.0/Precept.Dashboard.dll)

# One untimed run: installs the browser if needed and warms the disk cache.
PRECEPT_ISCONTINUOUSINTEGRATION=true "$suite" >/dev/null || true

now() { python3 -c 'import time; print(time.time())'; }

# time_runs <label> -> prints "median min max" of RUNS runs, space separated
time_runs() {
  local times=()
  for _ in $(seq "$RUNS"); do
    local start end
    start=$(now)
    "$suite" >/dev/null
    end=$(now)
    times+=("$(python3 -c "print($end - $start)")")
  done
  printf '%s\n' "${times[@]}" | sort -n | python3 -c '
import sys
vals = [float(l) for l in sys.stdin]
vals.sort()
median = vals[(len(vals) - 1) // 2] if len(vals) % 2 else vals[len(vals) // 2]
print(median, vals[0], vals[-1])
'
}

pids=()
# `wait` blocks until the killed process has actually exited, so the work directory removal below
# never races a dashboard or viewer still holding a file open under it.
cleanup() { for p in "${pids[@]:-}"; do kill "$p" 2>/dev/null || true; wait "$p" 2>/dev/null || true; done; rm -rf "$work"; }
trap cleanup EXIT

echo "baseline: no pipe (as on a build agent)"
read -r base base_min base_max <<< "$(PRECEPT_ISCONTINUOUSINTEGRATION=true time_runs)"

echo "condition 1: dashboard not running"
read -r idle idle_min idle_max <<< "$(time_runs)"

echo "condition 2: dashboard running, no page"
"${dashboard[@]}" --no-browser --port "$PORT" >/dev/null & pids+=($!)
# Long enough for the dashboard to read the project with MSBuild and find its run folder.
sleep 20
read -r open_ open_min open_max <<< "$(time_runs)"

echo "condition 3: thumbnails and one full view"
"$viewer" "$PORT" 2>"$work/viewer.log" & viewer_pid=$!; pids+=("$viewer_pid")
sleep 1
read -r watched watched_min watched_max <<< "$(time_runs)"

echo "condition 4 (informational): stress, every test in full view"
# macOS ships bash 3.2, which has no negative array indices — track the viewer pid separately
# instead of popping it off pids, then replace it with the stress viewer for cleanup's own kill.
kill "$viewer_pid" 2>/dev/null || true
wait "$viewer_pid" 2>/dev/null || true
"$viewer" "$PORT" all-full 2>"$work/viewer-stress.log" & viewer_pid=$!; pids+=("$viewer_pid")
sleep 1
read -r stress stress_min stress_max <<< "$(time_runs)"

echo "page check (informational): the page's Grid, in headless Chromium, during one run"
# The Viewer measures what the dashboard costs a run; this measures the page itself, which no
# condition above loads. Nothing else watches meanwhile, so the page's own watches are the only ones.
kill "$viewer_pid" 2>/dev/null || true
wait "$viewer_pid" 2>/dev/null || true
"$pagecheck" "$PORT" 6 >>"$work/pages.log" 2>&1 & check_pid=$!; pids+=("$check_pid")
sleep 3
"$suite" >/dev/null || true
wait "$check_pid" || echo "page: the check failed" >>"$work/pages.log"

report() { # label median min max limit%
  python3 - "$1" "$2" "$3" "$4" "$base" "$5" <<'EOF'
import sys
label, median, lo, hi, base, limit = sys.argv[1], float(sys.argv[2]), float(sys.argv[3]), float(sys.argv[4]), float(sys.argv[5]), float(sys.argv[6])
slow = (median / base - 1) * 100
print(f"{label:<40} {median:7.2f}s  [{lo:.2f}-{hi:.2f}]  {slow:+6.2f}%  (limit {limit:.0f}%)  {'PASS' if slow <= limit else 'FAIL'}")
EOF
}

info() { # label median min max
  python3 - "$1" "$2" "$3" "$4" "$base" <<'EOF'
import sys
label, median, lo, hi, base = sys.argv[1], float(sys.argv[2]), float(sys.argv[3]), float(sys.argv[4]), float(sys.argv[5])
slow = (median / base - 1) * 100
print(f"{label:<40} {median:7.2f}s  [{lo:.2f}-{hi:.2f}]  {slow:+6.2f}%  (informational, no limit)")
EOF
}

echo
printf '%-40s %7.2fs  [%.2f-%.2f]\n' "no pipe (baseline)" "$base" "$base_min" "$base_max"
report "not running" "$idle" "$idle_min" "$idle_max" 1
report "running, no page" "$open_" "$open_min" "$open_max" 2
report "thumbnails + one full view" "$watched" "$watched_min" "$watched_max" 5
info "stress: every test in full view" "$stress" "$stress_min" "$stress_max"
echo "viewer: $(tail -n 1 "$work/viewer.log" 2>/dev/null || echo 'no frames reported')"
echo "viewer (stress): $(tail -n 1 "$work/viewer-stress.log" 2>/dev/null || echo 'no frames reported')"
cat "$work/pages.log" 2>/dev/null || echo "pages: no result"

#!/usr/bin/env bash
#
# Runs what CI checks, before you open a pull request: one build, then everything else side by side.
#
#   eng/check.sh           # everything, about a minute
#   eng/check.sh --quick   # without packing, for a change that cannot reach a package
#
# Prints a line per check, and what went wrong for each that failed. The whole output of every check
# is in artifacts/check. CI (.github/workflows/ci.yml) runs the same checks one by one, in Release: a
# check added there is added here too.
#
set -uo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
logs="$repo_root/artifacts/check"
quick=false

while [[ $# -gt 0 ]]; do
	case "$1" in
		--quick) quick=true; shift ;;
		-h|--help) sed -n '2,11p' "${BASH_SOURCE[0]}"; exit 0 ;;
		*) echo "unknown argument: $1" >&2; exit 1 ;;
	esac
done

# From the root, because `dotnet test` in eng/verify-packages.sh reads global.json from here upward.
cd "$repo_root" || exit 1

# What a failure prints is picked out of the output by its English wording.
export DOTNET_CLI_UI_LANGUAGE=en

rm -rf "$logs"
mkdir -p "$logs"

# The exit code goes to a file: bash 3.2, which macOS still ships, cannot wait for whichever job ends
# first, and the line should appear when its check ends.
run() {
	local name="$1" started=$SECONDS code=0
	shift
	"$@" > "$logs/$name.log" 2>&1 < /dev/null || code=$?
	echo "$code" > "$logs/$name.exit"
	if [[ "$code" -eq 0 ]]; then
		echo "ok      $name ($((SECONDS - started))s)"
	else
		echo "FAILED  $name ($((SECONDS - started))s, exit code $code)"
	fi
}

explain() {
	local name="$1" log="$logs/$1.log" picked=""
	case "$name" in
		build) picked="$(grep -E '(error|warning) [A-Z]+[0-9]+' "$log" | sort -u | head -n 20)" ;;
		tests) picked="$(grep -A 12 '^failed ' "$log" | head -n 80)" ;;
	esac
	echo
	echo "==> $name, all of it in artifacts/check/$name.log"
	if [[ -n "$picked" ]]; then echo "$picked"; else tail -n 30 "$log"; fi
}

names=(build)
run build dotnet build Precept.slnx

# Everything below reuses the build, so without one there is nothing to check.
if [[ "$(cat "$logs/build.exit")" -eq 0 ]]; then
	names+=(tests docs schema release-notes versions versioning-rules)

	run tests tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests &
	run docs dotnet run --project eng/DocsBuilder --no-build &
	run schema eng/schema.sh --check --no-build &
	run release-notes eng/release-notes.sh --check &
	run versions eng/set-version.sh --check &
	run versioning-rules eng/test-versioning.sh &

	# Packs in Release, so it shares no output folder with the checks beside it.
	if [[ "$quick" == false ]]; then
		names+=(packages)
		run packages eng/verify-packages.sh &
	fi

	wait
fi

failed=0
for name in "${names[@]}"; do
	# No exit code at all is a check that was killed, which is not a pass.
	if [[ "$(cat "$logs/$name.exit" 2>/dev/null)" != 0 ]]; then
		explain "$name"
		failed=$((failed + 1))
	fi
done

echo
if [[ "$failed" -gt 0 ]]; then
	echo "$failed of ${#names[@]} check(s) failed."
	exit 1
fi

if [[ "$quick" == true ]]; then
	echo "All ${#names[@]} checks passed. The packages were not checked."
else
	echo "All ${#names[@]} checks passed."
fi

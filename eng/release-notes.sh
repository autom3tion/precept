#!/usr/bin/env bash
#
# Renders CHANGELOG.md into the generated block of docs/site/release-notes.md.
#
#   eng/release-notes.sh          regenerate the page
#   eng/release-notes.sh --check  fail if the page disagrees with the changelog (CI)
#
# CHANGELOG.md stays the one place a release is written down; the page is a view of it on the site.
# Two things change on the way. The compare link moves from the version heading to the line below it,
# so the heading is only the version. And a pull request number in brackets, the (#39) that a squashed merge
# ends its title with, becomes a link: GitHub makes one by itself, and the site does not.
#
# The page is spliced between two markers rather than written whole, so the prose around the block
# stays authored markdown like every other page.
#
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
changelog="$root/CHANGELOG.md"
page="$root/docs/site/release-notes.md"
repo_url="https://github.com/autom3tion/precept"
begin='<!-- generated: releases -->'
end='<!-- /generated -->'

check=false

case "${1:-}" in
	--check) check=true ;;
	-h|--help) sed -n '2,15p' "${BASH_SOURCE[0]}"; exit 0 ;;
	"") ;;
	*) echo "Unknown argument '$1'." >&2; exit 1 ;;
esac

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

# Everything before the first release heading is the changelog's own preamble, which is about how
# the file is produced and is not news to anybody deciding whether to upgrade.
awk '
	/^## / {
		started = 1

		version = $0
		sub(/^## \[/, "", version)
		sub(/^## /, "", version)
		sub(/\].*/, "", version)

		date = $0
		sub(/^.* — /, "", date)
		if (date !~ /^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]$/) {
			date = ""
		}

		# The first release links to its tag, because there is nothing to compare it with.
		changes = ""
		if (match($0, /\(https:[^)]*\/compare\/[^)]*\)/)) {
			changes = " [All changes]" substr($0, RSTART, RLENGTH)
		}

		# An explicit id, because a heading that is only digits gets an auto id of "section-3" that
		# every later release renumbers, and a link to a version has to keep working.
		anchor = "v" version
		gsub(/[^0-9A-Za-z]/, "-", anchor)

		print "## " version " {#" anchor "}"
		if (date != "") {
			print ""
			print "Released " date "." changes
		}
		next
	}

	!started { next }

	{ print }
' "$changelog" \
	| sed -E "s|\(#([0-9]+)\)|([#\1]($repo_url/pull/\1))|g" \
	| awk '
		{ lines[NR] = $0 }
		END {
			last = NR
			while (last > 0 && lines[last] ~ /^[[:space:]]*$/) { last-- }
			for (i = 1; i <= last; i++) { print lines[i] }
		}
	' > "$work/block.md"

begin_line="$(grep -n -F "$begin" "$page" | head -1 | cut -d: -f1 || true)"
end_line="$(grep -n -F "$end" "$page" | head -1 | cut -d: -f1 || true)"

if [[ -z "$begin_line" || -z "$end_line" || "$end_line" -lt "$begin_line" ]]; then
	echo "docs/site/release-notes.md has no '$begin' … '$end' block to render into." >&2
	exit 1
fi

{
	head -n "$begin_line" "$page"
	echo
	cat "$work/block.md"
	echo
	sed -n "${end_line},\$p" "$page"
} > "$work/release-notes.md"

if [[ "$check" == true ]]; then
	if ! diff -u "$page" "$work/release-notes.md" > /dev/null 2>&1; then
		echo "docs/site/release-notes.md is out of date:" >&2
		diff -u "$page" "$work/release-notes.md" >&2 || true
		echo >&2
		echo "Run eng/release-notes.sh and commit the result." >&2
		exit 1
	fi

	echo "docs/site/release-notes.md matches CHANGELOG.md."
	exit 0
fi

cp "$work/release-notes.md" "$page"
echo "Wrote docs/site/release-notes.md"

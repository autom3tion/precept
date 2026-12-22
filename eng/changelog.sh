#!/usr/bin/env bash
#
# Renders the changelog entry for a version from the commits since the last release tag.
#
#   eng/changelog.sh 0.2.0           # print the entry
#   eng/changelog.sh 0.2.0 --write   # prepend it to CHANGELOG.md
#
# Only the types that earn a release are listed. refactor, docs, chore, ci, build, style and test
# commits are real work but they are not news to somebody deciding whether to upgrade.
#
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
repo_url="https://github.com/autom3tion/precept"
changelog="$repo_root/CHANGELOG.md"
write=false

source "$repo_root/eng/commit-types.sh"

if [[ $# -lt 1 ]]; then
	sed -n '2,9p' "${BASH_SOURCE[0]}"
	exit 1
fi

version="$1"; shift
[[ "${1:-}" == "--write" ]] && write=true

# The last *release*, as in eng/next-version.sh: with a prerelease tag as the baseline the entry
# would list only what landed after the candidate, and lose everything the candidate contained.
last_tag="$(git -C "$repo_root" describe --tags --match 'v[0-9]*.[0-9]*.[0-9]*' --exclude 'v*-*' --abbrev=0 2>/dev/null || true)"
range="${last_tag:+$last_tag..}HEAD"

breaking=""
majors=""
features=""
fixes=""
performance=""

commits="$(git -C "$repo_root" log --no-merges --format='%h%x1f%s%x1f%b%x1e' "$range")"

saved_ifs="$IFS"
IFS=$'\x1e'
for commit in $commits; do
	sha="${commit%%$'\x1f'*}"
	sha="$(printf '%s' "$sha" | tr -d '\n')"
	remainder="${commit#*$'\x1f'}"
	subject="${remainder%%$'\x1f'*}"
	body="${remainder#*$'\x1f'}"
	is_conventional "$subject" || continue

	type="$(printf '%s' "$subject" | sed -n 's/^\([a-zA-Z]*\)\(([^)]*)\)\{0,1\}!\{0,1\}:.*/\1/p' | tr 'A-Z' 'a-z')"

	# The scope stays, the type prefix goes: "feat(web): trace on failure" reads better under a
	# Features heading as "**web**: trace on failure".
	text="$(printf '%s' "$subject" | sed 's/^[a-zA-Z]*\(([^)]*)\)\{0,1\}!\{0,1\}: *//')"
	scope="$(printf '%s' "$subject" | sed -n 's/^[a-zA-Z]*(\([^)]*\)).*/\1/p')"
	[[ -n "$scope" ]] && text="**$scope**: $text"

	# GitHub renders a bare PR reference as a link; the short sha needs a full URL to become one.
	entry="- $text ([\`$sha\`]($repo_url/commit/$sha))"

	is_breaking=false
	if [[ "$subject" =~ ^[a-zA-Z]+(\([^\)]*\))?! ]]; then
		is_breaking=true
	elif printf '%s' "$body" | grep -qE '^BREAKING[ -]CHANGE:'; then
		is_breaking=true
	fi

	if [[ "$is_breaking" == true ]]; then
		reason="$(printf '%s' "$body" | sed -n 's/^BREAKING[ -]CHANGE: *//p' | head -1)"
		[[ -n "$reason" ]] && breaking="$breaking$entry"$'\n'"  $reason"$'\n' || breaking="$breaking$entry"$'\n'
		continue
	fi

	case "$type" in
		major|release) majors="$majors$entry"$'\n' ;;
		feat)          features="$features$entry"$'\n' ;;
		fix)           fixes="$fixes$entry"$'\n' ;;
		perf)          performance="$performance$entry"$'\n' ;;
	esac
done
IFS="$saved_ifs"

entry_file="$(mktemp)"
trap 'rm -f "$entry_file"' EXIT

{
	if [[ -n "$last_tag" ]]; then
		echo "## [$version]($repo_url/compare/$last_tag...v$version) — $(date -u +%Y-%m-%d)"
	else
		echo "## [$version]($repo_url/releases/tag/v$version) — $(date -u +%Y-%m-%d)"
	fi
	echo

	[[ -n "$breaking" ]]    && { echo "### Breaking changes"; echo; printf '%s\n' "$breaking"; }
	[[ -n "$majors" ]]      && { echo "### Major changes"; echo; printf '%s\n' "$majors"; }
	[[ -n "$features" ]]    && { echo "### Features"; echo; printf '%s\n' "$features"; }
	[[ -n "$fixes" ]]       && { echo "### Fixes"; echo; printf '%s\n' "$fixes"; }
	[[ -n "$performance" ]] && { echo "### Performance"; echo; printf '%s\n' "$performance"; }

	if [[ -z "$breaking$majors$features$fixes$performance" ]]; then
		echo "No user-facing changes."
		echo
	fi
} > "$entry_file"

if [[ "$write" != true ]]; then
	cat "$entry_file"
	exit 0
fi

if [[ ! -f "$changelog" ]]; then
	printf '# Changelog\n\nEvery release of Precept. Generated from the commits by `eng/changelog.sh`.\n\n' > "$changelog"
fi

# An entry that is already there wins. Two reasons: a re-run of a half-failed release must not
# append a second copy of the same section, and a release whose notes were worth writing by hand —
# 0.1.0, where there are no earlier commits to summarise — keeps what was written.
if grep -q "^## \[$version\]" "$changelog"; then
	echo "CHANGELOG.md already has a $version entry; leaving it alone."
	exit 0
fi

# The new entry goes under the header and above the previous release, so the file reads newest first.
merged="$(mktemp)"
trap 'rm -f "$entry_file" "$merged"' EXIT
awk -v entry_file="$entry_file" '
	!inserted && /^## / { while ((getline line < entry_file) > 0) print line; inserted = 1 }
	{ print }
	# Nothing has been released yet, so there is no entry to sit above — append below the preamble,
	# with the blank line that an insert would have inherited from the entry it displaced.
	END { if (!inserted) { print ""; while ((getline line < entry_file) > 0) print line } }
' "$changelog" > "$merged"
mv "$merged" "$changelog"

echo "Wrote the $version entry to CHANGELOG.md."

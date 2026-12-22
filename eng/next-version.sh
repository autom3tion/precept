#!/usr/bin/env bash
#
# Works out the next release version from the Conventional Commits landed since the last v* tag.
#
#   eng/next-version.sh              # prints the next version, or nothing if no release is due
#   eng/next-version.sh --explain    # the same, with the reasoning on stderr
#   eng/next-version.sh --bump minor # forces a bump level, ignoring the commits
#   eng/next-version.sh --current    # prints the version in Directory.Build.props
#   eng/next-version.sh --prerelease rc   # the next version as a prerelease: 0.3.0-rc.1, then rc.2
#   eng/next-version.sh --title "fix: x"  # what a commit with this title would release on its own
#
# Exits 0 and prints nothing when the commits since the last tag are all docs/chore/ci and so on:
# the caller treats empty output as "nothing to release". --title exits 2 for a title that is not a
# Conventional Commit of a type listed below, which is how the pull request check rejects one.
#
# Bump levels, from the commit type:
#
#   major, release                    major, on 0.x too
#   anything marked breaking (a `!`
#   before the `:`, or a
#   BREAKING CHANGE: footer)          major, but a minor while on 0.x
#   feat                              minor
#   fix, perf                         patch
#   everything else                   no release
#
# While the major version is 0 the API is declared unstable, so a breaking change bumps the minor
# instead — 0.1.0 does not become 1.0.0 behind anyone's back. `major:` and `release:` are the way to
# say that it should: merging either one is the whole act of releasing 1.0.0. A refactor releases
# nothing, because by definition it changes nothing for whoever installs the packages.
#
# A prerelease is the next version with a label and a counter: one more than the highest
# v<next>-<label>.N tag there is, so the counter starts again at 1 for each version. Prerelease tags
# are never the baseline — see below.
#
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
props="$repo_root/Directory.Build.props"
explain=false
forced=""
print_current=false
prerelease=""
title=""
title_given=false

# Every type a title may have. The pull request check has no list of its own; it asks --title.
types='major|release|feat|fix|perf|refactor|docs|test|build|ci|chore|style|revert'

while [[ $# -gt 0 ]]; do
	case "$1" in
		--explain) explain=true; shift ;;
		--bump) forced="$2"; shift 2 ;;
		--current) print_current=true; shift ;;
		--prerelease) prerelease="$2"; shift 2 ;;
		--title) title="$2"; title_given=true; shift 2 ;;
		-h|--help) sed -n '2,33p' "${BASH_SOURCE[0]}"; exit 0 ;;
		*) echo "unknown argument: $1" >&2; exit 1 ;;
	esac
done

note() { [[ "$explain" == true ]] && echo "$*" >&2 || true; }

current_version() {
	# The version lives in one place; parsing it beats duplicating it here.
	sed -n 's:.*<VersionPrefix>\(.*\)</VersionPrefix>.*:\1:p' "$props" | head -1
}

if [[ "$print_current" == true ]]; then
	current_version
	exit 0
fi

case "$forced" in
	""|major|minor|patch|none) ;;
	*) echo "--bump takes major, minor, patch or none" >&2; exit 1 ;;
esac

if [[ -n "$prerelease" && ! "$prerelease" =~ ^[a-z][a-z0-9]*$ ]]; then
	echo "--prerelease takes a label such as rc or beta" >&2
	exit 1
fi

if [[ "$title_given" == true ]]; then
	if [[ -n "$forced" || -n "$prerelease" ]]; then
		echo "--title cannot be combined with --bump or --prerelease" >&2
		exit 1
	fi

	if ! printf '%s' "$title" | grep -qE "^($types)(\([a-z0-9._-]+\))?!?: .+"; then
		echo "'$title' is not a Conventional Commit title." >&2
		exit 2
	fi
fi

# The highest v<version>-<label>.N tag decides N. The highest number rather than a count, so a tag
# somebody deleted does not hand its number out a second time.
as_prerelease() {
	if [[ -z "$prerelease" ]]; then
		echo "$1"
		return
	fi

	local highest=0 tag n
	while IFS= read -r tag; do
		n="${tag##*.}"
		if [[ "$n" =~ ^[0-9]+$ ]] && (( n > highest )); then
			highest="$n"
		fi
	done < <(git -C "$repo_root" tag --list "v$1-$prerelease.*")

	note "The highest v$1-$prerelease.N tag so far is $highest."
	echo "$1-$prerelease.$((highest + 1))"
}

# --abbrev=0 gives the tag itself rather than a describe string. Only release tags count: a tag such
# as `nightly` must not become the baseline for the next version. Neither must a prerelease tag —
# with v0.2.0-rc.1 as the baseline only the commits after it are read, so the release it was a
# candidate for came out as 0.2.1, or as nothing at all when no fix followed the candidate.
last_tag="$(git -C "$repo_root" describe --tags --match 'v[0-9]*.[0-9]*.[0-9]*' --exclude 'v*-*' --abbrev=0 2>/dev/null || true)"

if [[ -z "$last_tag" ]]; then
	# Nothing has ever shipped. The first release is whatever Directory.Build.props says, so the
	# repo's own starting version is honoured instead of being bumped past on the first merge.
	first="$(current_version)"
	note "No v* tag found — the first release is $first, from Directory.Build.props."
	as_prerelease "$first"
	exit 0
fi

base="${last_tag#v}"

if [[ ! "$base" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
	echo "The last release tag '$last_tag' is not a version tag like v1.2.3." >&2
	exit 1
fi

major="${base%%.*}"
rest="${base#*.}"
minor="${rest%%.*}"
patch="${rest#*.}"

level="none"

# Set by `major:` and `release:` alone. They ask for the next major by name, so the 0.x rule that
# holds a breaking change to a minor bump does not apply to them.
explicit_major=false

raise() {
	# major beats minor beats patch, whatever order the commits arrived in.
	case "$1:$level" in
		major:*) level="major" ;;
		minor:none|minor:patch) level="minor" ;;
		patch:none) level="patch" ;;
	esac
}

if [[ -n "$forced" ]]; then
	level="$forced"
	note "Bump level forced to $level."
else
	# \x1f separates subject from body, \x1e separates commits: a commit body can contain anything,
	# including blank lines, so line-oriented parsing is not safe here.
	if [[ "$title_given" == true ]]; then
		note "Reading the title alone, against $last_tag."
		commits="$title"$'\x1f\x1e'
	else
		note "Reading commits since $last_tag."
		commits="$(git -C "$repo_root" log --no-merges --format='%s%x1f%b%x1e' "$last_tag..HEAD")"
	fi

	saved_ifs="$IFS"
	IFS=$'\x1e'
	for commit in $commits; do
		# Squash merges arrive as "type(scope): subject (#12)"; the trailing PR number is noise here.
		subject="${commit%%$'\x1f'*}"
		body="${commit#*$'\x1f'}"
		subject="$(printf '%s' "$subject" | tr -d '\n')"
		[[ -z "$subject" ]] && continue

		breaking=false
		# `feat!: x` and `feat(api)!: x` both mark a break, and so does a BREAKING CHANGE footer.
		if [[ "$subject" =~ ^[a-zA-Z]+(\([^\)]*\))?! ]]; then
			breaking=true
		elif printf '%s' "$body" | grep -qE '^BREAKING[ -]CHANGE:'; then
			breaking=true
		fi

		type="$(printf '%s' "$subject" | sed -n 's/^\([a-zA-Z]*\)\(([^)]*)\)\{0,1\}!\{0,1\}:.*/\1/p' | tr 'A-Z' 'a-z')"

		# Before the breaking-change test, which would take `major!:` and leave it capped on 0.x.
		if [[ "$type" == "major" || "$type" == "release" ]]; then
			raise major
			explicit_major=true
			note "  major  $subject"
			continue
		fi

		if [[ "$breaking" == true ]]; then
			raise major
			note "  major  $subject"
			continue
		fi

		case "$type" in
			feat)          raise minor; note "  minor  $subject" ;;
			fix|perf)      raise patch; note "  patch  $subject" ;;
			"")            note "  -      $subject (not a conventional commit)" ;;
			*)             note "  -      $subject" ;;
		esac
	done
	IFS="$saved_ifs"
fi

if [[ "$level" == "none" ]]; then
	note "Nothing releasable since $last_tag."
	exit 0
fi

if [[ "$major" -eq 0 && "$level" == "major" && "$explicit_major" != true ]]; then
	note "Still on 0.x, so a breaking change bumps the minor instead."
	level="minor"
fi

case "$level" in
	major) major=$((major + 1)); minor=0; patch=0 ;;
	minor) minor=$((minor + 1)); patch=0 ;;
	patch) patch=$((patch + 1)) ;;
esac

note "$base -> $major.$minor.$patch ($level)"
as_prerelease "$major.$minor.$patch"

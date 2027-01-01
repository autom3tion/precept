#!/usr/bin/env bash
#
# Tests the rules that turn commits into a version and a changelog entry.
#
#   eng/test-versioning.sh
#
# A mistake in these rules is not a red build: it is a wrong version on NuGet.org, which can be
# unlisted but never taken back. Each case runs the real scripts in a throwaway repository, because
# both of them read the tags and commits of whichever repository they are found in.
#
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

passed=0
failed=0
cases=0
repo=""

check() {
	local name="$1" expected="$2" actual="$3"
	if [[ "$actual" == "$expected" ]]; then
		passed=$((passed + 1))
	else
		failed=$((failed + 1))
		printf 'FAILED: %s\n  expected: %s\n  actual:   %s\n' "$name" "${expected:-(nothing)}" "${actual:-(nothing)}" >&2
	fi
}

# new_repo <base version> [commit message...] — a repository tagged at the base, with those commits
# on top of it. The path is left in $repo.
new_repo() {
	local version="$1" message
	shift
	cases=$((cases + 1))
	repo="$work/$cases"
	mkdir -p "$repo/eng"
	cp "$repo_root/eng/next-version.sh" "$repo_root/eng/changelog.sh" "$repo_root/eng/commit-types.sh" "$repo/eng/"
	printf '<Project><PropertyGroup>\n<VersionPrefix>%s</VersionPrefix>\n</PropertyGroup></Project>\n' "$version" \
		> "$repo/Directory.Build.props"

	git -C "$repo" init --quiet
	git -C "$repo" config user.name test
	git -C "$repo" config user.email test@example.com
	git -C "$repo" config commit.gpgsign false
	git -C "$repo" config tag.gpgsign false
	git -C "$repo" config core.hooksPath /dev/null
	git -C "$repo" add -A
	git -C "$repo" commit --quiet -m "chore: base"
	git -C "$repo" tag "v$version"

	for message in "$@"; do
		git -C "$repo" commit --quiet --allow-empty -m "$message"
	done
}

# run <script> [args...] — what it prints, followed by its exit code when that is not zero.
run() {
	local script="$1" output code=0
	shift
	output="$(cd "$repo" && "./eng/$script" "$@" 2>/dev/null)" || code=$?
	[[ "$code" -eq 0 ]] && printf '%s' "$output" || printf '%s[exit %s]' "$output" "$code"
}

# releases <base> <expected version> <commit message...>
releases() {
	local base="$1" expected="$2"
	shift 2
	new_repo "$base" "$@"
	check "v$base, then: $*" "$expected" "$(run next-version.sh)"
}

releases 0.16.0 1.0.0  "major: x"
releases 0.16.0 1.0.0  "release: x"
releases 0.16.0 1.0.0  "major(api): x (#40)"
releases 0.16.0 1.0.0  "major!: x"
releases 0.16.0 1.0.0  "major: x" "fix: y"
releases 0.16.0 1.0.0  "feat!: x" "release: y"
releases 0.16.0 0.17.0 "feat: x"
releases 0.16.0 0.16.1 "fix: x"
releases 0.16.0 0.16.1 "perf: x"
releases 0.16.0 0.17.0 "feat!: x"
releases 0.16.0 0.17.0 "refactor!: x"
releases 0.16.0 0.17.0 $'fix: x\n\nBREAKING CHANGE: y'
releases 0.16.0 ""     "refactor: x" "chore: y" "docs: z"
releases 0.16.0 ""     "chore(release): v0.16.0 [skip ci]"
releases 1.4.2  2.0.0  "major: x"
releases 1.4.2  2.0.0  "feat!: x"
releases 1.4.2  1.5.0  "feat: x"
releases 1.4.2  ""     "refactor: x"

# The check on a title warns and does not block, so a title it rejects can be merged all the same.
# It must then release nothing, rather than something the check never showed.
releases 0.16.0 ""     "Release: 1.0"
releases 0.16.0 ""     "major:x"
releases 0.16.0 ""     "release(My Scope): x"
releases 0.16.0 ""     "Feat: x"
releases 0.16.0 0.16.1 "Release: 1.0" "fix: y"

new_repo 0.16.0 "release: x"
check "release: as a candidate" "1.0.0-rc.1" "$(run next-version.sh --prerelease rc)"

new_repo 0.16.0 "chore: x"
check "a forced major on 0.x" "1.0.0" "$(run next-version.sh --bump major)"

# Candidates before the release and after it: the baseline is the last real release, never a candidate.
new_repo 0.16.0 "feat: x"
check "a forced major as a candidate" "1.0.0-rc.1" "$(run next-version.sh --prerelease rc --bump major)"
git -C "$repo" tag v1.0.0-rc.1
check "a forced major as the next candidate" "1.0.0-rc.2" "$(run next-version.sh --prerelease rc --bump major)"
check "after a major candidate, the commits still decide" "0.17.0-rc.1" "$(run next-version.sh --prerelease rc)"
git -C "$repo" tag v1.0.0
git -C "$repo" commit --quiet --allow-empty -m "feat: y"
check "a candidate after the major shipped" "1.1.0-rc.1" "$(run next-version.sh --prerelease rc)"
check "a forced major after the major shipped" "2.0.0-rc.1" "$(run next-version.sh --prerelease rc --bump major)"

# One title at a time, the way the pull request check asks. The commit under it must not count.
new_repo 0.16.0 "feat: already merged"
check "title: release"            "1.0.0"    "$(run next-version.sh --title "release: Precept 1.0")"
check "title: refactor"           ""         "$(run next-version.sh --title "refactor: x")"
check "title: fix"                "0.16.1"   "$(run next-version.sh --title "fix(web): x")"
check "title: capitalised type"   "[exit 2]" "$(run next-version.sh --title "Release: 1.0")"
check "title: no colon"           "[exit 2]" "$(run next-version.sh --title "release 1.0.0")"
check "title: unknown type"       "[exit 2]" "$(run next-version.sh --title "wip: x")"
check "title: empty"              "[exit 2]" "$(run next-version.sh --title "")"
check "title with --bump"         "[exit 1]" "$(run next-version.sh --title "fix: x" --bump minor)"
check "title with --prerelease"   "[exit 1]" "$(run next-version.sh --title "fix: x" --prerelease rc)"

# A pull request title is text written by whoever opened it.
check "title: shell syntax" "0.16.1" "$(run next-version.sh --title 'fix: `touch pwned` $(touch pwned)')"
check "title: shell syntax ran nothing" "" "$(find "$repo" -name pwned)"

new_repo 0.16.0 "major: new api" "release: Precept 1.0" "refactor: tidy"
entry="$(run changelog.sh 1.0.0)"
section="$(printf '%s\n' "$entry" | awk '/^### /{ on = ($0 == "### Major changes") } on && /^- /' | sed 's/ (\[.*//' | sort)"
check "changelog: the major changes" $'- Precept 1.0\n- new api' "$section"
check "changelog: one heading, and no refactoring" "### Major changes" "$(printf '%s\n' "$entry" | grep '^### ')"
check "changelog: a refactor is left out" "0" "$(printf '%s\n' "$entry" | grep -c tidy || true)"

new_repo 0.16.0 "refactor: tidy"
check "changelog: nothing to tell" "No user-facing changes." "$(run changelog.sh 0.17.0 | tail -n +3)"

new_repo 0.16.0 "Release: 1.0"
check "changelog: a title that does not parse" "No user-facing changes." "$(run changelog.sh 0.17.0 | tail -n +3)"

echo "$passed passed, $failed failed."
[[ "$failed" -eq 0 ]]

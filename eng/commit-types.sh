# Sourced by eng/next-version.sh and eng/changelog.sh; not run on its own.
#
# What counts as a Conventional Commit here. The pull request check, the version and the changelog
# all read a title through this one rule. When the version was worked out by a looser one, a title
# the check had rejected, `Release: 1.0`, still released a major version once it was merged.

commit_types='major|release|feat|fix|perf|refactor|docs|test|build|ci|chore|style|revert'

is_conventional() {
	printf '%s' "$1" | grep -qE "^($commit_types)(\([a-z0-9._-]+\))?!?: .+"
}

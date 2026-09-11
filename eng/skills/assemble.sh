#!/usr/bin/env bash
#
# Assembles the agent guidance that ships to autom3tion/precept-skills.
#
#   eng/skills/assemble.sh [output-directory]    # default artifacts/skills
#
# The files are authored under .github/ here — where Copilot in this repository also uses them for
# samples/ and tests/ — and published from a repository of their own for the same reason the docs
# are: this repository is private, and `npx skills add autom3tion/precept-skills` has to be able to
# clone what it installs. The published layout differs from the authored one on purpose. Skills go
# to `skills/<name>/SKILL.md`, the directory every installer scans, and the Copilot-only files keep
# their `.github/` paths so a consumer can copy that folder as it is.
#
# Only the consumer-facing set goes: contributing.instructions.md describes this repository and
# would tell a consumer's agent to read a CLAUDE.md they do not have.
#
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
out="${1:-$repo_root/artifacts/skills}"
version="$(sed -n 's:.*<VersionPrefix>\(.*\)</VersionPrefix>.*:\1:p' "$repo_root/Directory.Build.props" | head -1)"

# A skill file without frontmatter is installed and then ignored by every agent, silently, so the
# publish fails on one rather than shipping it.
require_frontmatter() {
	local file="$1"
	if [[ "$(head -1 "$file")" != "---" ]] || ! grep -q '^description:' "$file"; then
		echo "FAILED: ${file#$repo_root/} does not start with frontmatter carrying a description." >&2
		exit 1
	fi
}

rm -rf "$out"
mkdir -p "$out/skills" "$out/.github/agents" "$out/.github/instructions"

for dir in "$repo_root"/.github/skills/*/; do
	name="$(basename "$dir")"
	require_frontmatter "$dir/SKILL.md"
	mkdir -p "$out/skills/$name"
	cp "$dir/SKILL.md" "$out/skills/$name/SKILL.md"
done

require_frontmatter "$repo_root/.github/agents/precept.agent.md"
require_frontmatter "$repo_root/.github/instructions/precept.instructions.md"
cp "$repo_root/.github/agents/precept.agent.md" "$out/.github/agents/"
cp "$repo_root/.github/instructions/precept.instructions.md" "$out/.github/instructions/"
cp "$repo_root/LICENSE" "$out/LICENSE"

sed "s/@VERSION@/$version/g" "$repo_root/eng/skills/README.md" > "$out/README.md"

echo "Assembled the skills for Precept $version into ${out#$repo_root/}."

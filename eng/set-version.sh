#!/usr/bin/env bash
#
# Writes a version into every place in the repository that names one.
#
#   eng/set-version.sh 0.2.0    # rewrite
#   eng/set-version.sh --check  # fail if anything disagrees with Directory.Build.props
#
# VersionPrefix in Directory.Build.props is the single version for every package, but it is not the
# only place a version is written down. The `dotnet new` templates carry literal PackageReference
# versions, and those ship inside Precept.Templates — a template left behind at an old version
# installs an old Precept for anyone who scaffolds a project, quietly and with no error. The same
# goes for the install snippets in the documentation. --check runs in CI so the two cannot drift.
#
# Two spellings carry a version, not one: a PackageReference for the libraries, and `Package@version`
# for Precept.Mcp, which is a tool an MCP client launches with `dnx` rather than a reference. The
# second is a documented snippet people copy, so it goes stale exactly the same way.
#
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
props="$repo_root/Directory.Build.props"
check=false

if [[ $# -ne 1 ]]; then
	sed -n '2,18p' "${BASH_SOURCE[0]}"
	exit 1
fi

case "$1" in
	--check) check=true ;;
	-h|--help) sed -n '2,18p' "${BASH_SOURCE[0]}"; exit 0 ;;
	*)
		version="$1"
		if [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
			echo "'$version' is not a version like 1.2.3." >&2
			exit 1
		fi
		;;
esac

current="$(sed -n 's:.*<VersionPrefix>\(.*\)</VersionPrefix>.*:\1:p' "$props" | head -1)"
[[ "$check" == true ]] && version="$current"

# Every file that spells out a Precept package version. Kept explicit rather than globbed over the
# repository so that a stray version in a sample or a test fixture cannot be rewritten by accident.
files=(
	"$repo_root/README.md"
	"$repo_root/docs/ci/azure-devops.md"
	"$repo_root/src/Precept.Templates/templates/precept-web/Precept.Web.Tests.csproj"
	"$repo_root/src/Precept.Templates/templates/precept-web-reqnroll/Precept.Web.Reqnroll.Tests.csproj"
)
while IFS= read -r doc; do files+=("$doc"); done < <(find "$repo_root/docs/packages" -name '*.md' | sort)

# Only PackageReference lines naming a Precept package: third-party versions in the same files, and
# Precept's own ProjectReferences, must survive untouched.
pattern='s|\(<PackageReference Include="Precept\.[A-Za-z.]*" Version="\)[^"]*"|\1'"$version"'"|g'

# The `dnx Precept.Mcp@0.2.0` form. Requiring a digit after the @ is what leaves the README's
# `Precept.Mcp@<version>` placeholder alone — it is prose about pinning, not a pin.
tool_grep='Precept\.[A-Za-z.]*@[0-9]'
tool_pattern='s|\(Precept\.[A-Za-z.]*@\)[0-9][0-9A-Za-z.-]*|\1'"$version"'|g'

failed=false

if [[ "$check" == true ]]; then
	for file in "${files[@]}"; do
		[[ -f "$file" ]] || continue
		stale="$( {
			grep -n '<PackageReference Include="Precept\.[A-Za-z.]*" Version="' "$file" \
				| grep -v "Version=\"$version\"" || true
			# Anchoring the tail matters: without it 0.2.10 would satisfy a check for 0.2.1.
			grep -n "$tool_grep" "$file" \
				| grep -v "@$version\([^0-9A-Za-z.-]\|$\)" || true
		} )"
		if [[ -n "$stale" ]]; then
			echo "FAILED: ${file#$repo_root/} does not use $version:" >&2
			echo "$stale" >&2
			failed=true
		fi
	done

	if [[ "$failed" == true ]]; then
		echo >&2
		echo "Run eng/set-version.sh $version to bring them into line." >&2
		exit 1
	fi

	echo "Every package version in the repository is $version."
	exit 0
fi

# sed -i takes a mandatory suffix on BSD sed and an optional one on GNU; passing it explicitly and
# deleting the backup is the one form that works on both macOS and CI.
sed -i.bak "s|<VersionPrefix>[^<]*</VersionPrefix>|<VersionPrefix>$version</VersionPrefix>|" "$props"
rm -f "$props.bak"

for file in "${files[@]}"; do
	[[ -f "$file" ]] || continue
	sed -i.bak -e "$pattern" -e "$tool_pattern" "$file"
	rm -f "$file.bak"
done

echo "Version set to $version (was $current)."

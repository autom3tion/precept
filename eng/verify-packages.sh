#!/usr/bin/env bash
#
# Packs Precept, then installs the packages into an external consumer project and runs its tests.
# This is the gate that answers "can somebody actually use these packages?".
#
#   eng/verify-packages.sh
#   eng/verify-packages.sh --version 1.2.3
#
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
project="$repo_root/eng/package-tests/Precept.PackageTests/Precept.PackageTests.csproj"
version=""

while [[ $# -gt 0 ]]; do
	case "$1" in
		--version) version="$2"; shift 2 ;;
		-h|--help) sed -n '2,8p' "${BASH_SOURCE[0]}"; exit 0 ;;
		*) echo "unknown argument: $1" >&2; exit 1 ;;
	esac
done

pack_args=()
restore_args=()
if [[ -n "$version" ]]; then
	pack_args+=(--version "$version")
	restore_args+=("-p:PreceptPackageVersion=$version")
fi

# The ${a[@]+"${a[@]}"} form is for bash 3.2, which macOS still ships: there, expanding an empty
# array under `set -u` is an error rather than an empty list.
"$repo_root/eng/pack.sh" ${pack_args[@]+"${pack_args[@]}"}

# A private packages folder makes every run a cold install. Sharing the global one lets NuGet serve
# an already-extracted package of the same version, which hides exactly the packaging regressions
# this script exists to catch.
export NUGET_PACKAGES="$repo_root/artifacts/package-cache"
rm -rf "$NUGET_PACKAGES"

# Reqnroll writes code-behind next to the feature files; a stale one would mask a generator that
# never ran.
find "$repo_root/eng/package-tests" -name '*.feature.cs' -delete
rm -rf "$repo_root/eng/package-tests/Precept.PackageTests/bin" \
       "$repo_root/eng/package-tests/Precept.PackageTests/obj"

echo
echo "==> Restoring the consumer project against artifacts/packages"
dotnet restore "$project" ${restore_args[@]+"${restore_args[@]}"}

echo
echo "==> Building the consumer project"
dotnet build "$project" --no-restore --configuration Release ${restore_args[@]+"${restore_args[@]}"}

# Guards against the quietest failure mode of all: the Reqnroll generator plugin not reaching the
# consumer, which leaves feature files uncompiled and their scenarios simply absent from the run.
echo
echo "==> Checking that feature files were compiled"
if ! find "$repo_root/eng/package-tests" -name '*.feature.cs' | grep -q .; then
	echo "FAILED: no code-behind was generated for the .feature files." >&2
	echo "The Precept.Reqnroll package is not flowing Reqnroll.Tools.MsBuild.Generation to consumers." >&2
	exit 1
fi

echo
echo "==> Running the consumer's tests"
# Microsoft.Testing.Platform's `dotnet test` takes the project via --project, not positionally.
dotnet test --project "$project" --no-restore --configuration Release ${restore_args[@]+"${restore_args[@]}"}

echo
echo "==> Packages verified against an external consumer."

#!/usr/bin/env bash
#
# Builds and packs every packable Precept project into artifacts/packages.
#
#   eng/pack.sh                    # 0.1.0
#   eng/pack.sh --suffix local.1   # 0.1.0-local.1
#   eng/pack.sh --version 1.2.3    # exactly 1.2.3
#
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
output="$repo_root/artifacts/packages"
configuration="Release"
version=""
suffix=""

while [[ $# -gt 0 ]]; do
	case "$1" in
		--version) version="$2"; shift 2 ;;
		--suffix) suffix="$2"; shift 2 ;;
		--configuration|-c) configuration="$2"; shift 2 ;;
		--output|-o) output="$2"; shift 2 ;;
		-h|--help) sed -n '2,8p' "${BASH_SOURCE[0]}"; exit 0 ;;
		*) echo "unknown argument: $1" >&2; exit 1 ;;
	esac
done

if [[ -n "$version" && -n "$suffix" ]]; then
	echo "--version and --suffix are mutually exclusive" >&2
	exit 1
fi

# The ${a[@]+"${a[@]}"} form used below is for bash 3.2, which macOS still ships: there, expanding
# an empty array under `set -u` is an error rather than an empty list.
pack_args=()
[[ -n "$version" ]] && pack_args+=("-p:Version=$version")
[[ -n "$suffix" ]] && pack_args+=("-p:VersionSuffix=$suffix")

# Stale packages in the output folder would otherwise linger and be picked up as a local feed.
rm -rf "$output"
mkdir -p "$output"

echo "==> Packing Precept ($configuration) into $output"
dotnet pack "$repo_root/Precept.slnx" \
	--configuration "$configuration" \
	--output "$output" \
	${pack_args[@]+"${pack_args[@]}"}

echo
echo "==> Packages"
ls -1 "$output"

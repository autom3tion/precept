#!/usr/bin/env bash
#
# Writes the two generated documents for precept.json:
#
#   docs/site/precept.schema.json    the JSON schema, published with the documentation site and
#                                    named by the "$schema" key in the templates' settings files
#   docs/site/settings-reference.md  the block on that page showing every setting at its default
#
# The schema is generated from Precept's own settings classes by the MCP server, which is the only
# project in the repository that references every module and therefore the only one that can see
# every section of the file. It is committed rather than built at publish time for two reasons: a
# settings change then shows up as a schema change in the same pull request, where it can be read,
# and the change lands under docs/, which is the path filter that republishes the site.
#
# Usage:
#   eng/schema.sh                                        regenerate both
#   eng/schema.sh --check                                fail if either is out of date (CI)
#   eng/schema.sh --check --configuration Release --no-build
#
# Anything after the first argument is passed to `dotnet run`, which is how CI reuses the build it
# has already done.

set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
schema="$root/docs/site/precept.schema.json"
page="$root/docs/site/settings-reference.md"

check=false

if [[ "${1:-}" == "--check" ]]; then
    check=true
    shift
fi

# The reference page is spliced rather than written whole — the prose around the generated block is
# authored in markdown — so --check works on a copy of the committed page, not on an empty file.
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

cp "$page" "$work/settings-reference.md"

dotnet run --project "$root/src/Precept.Mcp" "$@" \
    -- --emit-schema "$work/precept.schema.json" >/dev/null

dotnet run --project "$root/src/Precept.Mcp" "$@" \
    -- --emit-settings "$work/settings-reference.md" >/dev/null

stale=false

for pair in "$schema:precept.schema.json" "$page:settings-reference.md"; do
    committed="${pair%%:*}"
    name="${pair##*:}"

    if [[ "$check" == true ]]; then
        if ! diff -u "$committed" "$work/$name" > /dev/null 2>&1; then
            echo "docs/site/$name is out of date:" >&2
            diff -u "$committed" "$work/$name" >&2 || true
            stale=true
        fi
    else
        cp "$work/$name" "$committed"
        echo "Wrote docs/site/$name"
    fi
done

if [[ "$check" == true ]]; then
    if [[ "$stale" == true ]]; then
        echo >&2
        echo "Run eng/schema.sh and commit the result." >&2
        exit 1
    fi

    echo "docs/site/precept.schema.json and settings-reference.md are up to date."
fi

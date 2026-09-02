#!/usr/bin/env bash
#
# Writes docs/site/precept.schema.json — the JSON schema for precept.json, published with the
# documentation site and named by the "$schema" key in the templates' settings files.
#
# The schema is generated from Precept's own settings classes by the MCP server, which is the only
# project in the repository that references every module and therefore the only one that can see
# every section of the file. It is committed rather than built at publish time for two reasons: a
# settings change then shows up as a schema change in the same pull request, where it can be read,
# and the change lands under docs/, which is the path filter that republishes the site.
#
# Usage:
#   eng/schema.sh                                        regenerate the committed schema
#   eng/schema.sh --check                                fail if it is out of date (CI)
#   eng/schema.sh --check --configuration Release --no-build
#
# Anything after the first argument is passed to `dotnet run`, which is how CI reuses the build it
# has already done.

set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
schema="$root/docs/site/precept.schema.json"

check=false

if [[ "${1:-}" == "--check" ]]; then
    check=true
    shift
fi

generated="$(mktemp)"
trap 'rm -f "$generated"' EXIT

dotnet run --project "$root/src/Precept.Mcp" "$@" -- --emit-schema "$generated" >/dev/null

if [[ "$check" == true ]]; then
    if ! diff -u "$schema" "$generated" > /dev/null 2>&1; then
        echo "docs/site/precept.schema.json is out of date. Run eng/schema.sh and commit the result." >&2
        diff -u "$schema" "$generated" >&2 || true
        exit 1
    fi

    echo "docs/site/precept.schema.json is up to date."
    exit 0
fi

cp "$generated" "$schema"
echo "Wrote docs/site/precept.schema.json"

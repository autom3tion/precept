#!/usr/bin/env bash
# Renders the PNGs in assets/ from their SVG sources.
#
# The SVGs are the source of truth, but NuGet's PackageIcon only accepts a raster
# image, and a README that pulls in SVG text depends on the reader's fonts — so
# both are checked in as PNG and regenerated here whenever the SVGs change.
#
# Uses Playwright's headless Chromium, which the repo already installs for
# Precept.Web. Point CHROME at any Chromium build to override.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
assets="$root/assets"

if [[ -z "${CHROME:-}" ]]; then
  CHROME="$(find "${PLAYWRIGHT_BROWSERS_PATH:-$HOME/Library/Caches/ms-playwright}" \
    -name 'chrome-headless-shell' -type f -perm -u+x 2>/dev/null | sort | tail -1 || true)"
fi

if [[ -z "$CHROME" || ! -x "$CHROME" ]]; then
  echo "No Chromium found. Install Playwright's browsers, or set CHROME to a Chromium binary." >&2
  exit 1
fi

# $1 source svg, $2 output png, $3 css width, $4 css height, $5 device scale, $6 background
render() {
  "$CHROME" --headless --disable-gpu \
    --default-background-color="$6" \
    --force-device-scale-factor="$5" \
    --window-size="$3,$4" \
    --screenshot="$assets/$2" \
    --hide-scrollbars \
    "file://$assets/$1" >/dev/null 2>&1
  echo "  $2"
}

echo "Rendering into assets/"
render precept-icon.svg      precept-icon.png       128 128 1 00000000
render precept-icon.svg      precept-icon@4x.png    128 128 4 00000000
render precept-logo.svg      precept-logo.png       540 168 2 00000000

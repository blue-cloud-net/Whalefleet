#!/usr/bin/env bash
set -euo pipefail

root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
browser=${EDGE_BIN:-microsoft-edge}
scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT

command -v "$browser" >/dev/null
command -v magick >/dev/null

if (($# == 0)); then
  set -- 01-shell 02-containers 03-container-detail 04-hosts 05-images 06-volumes \
    07-networks 08-compose 09-feedback 10-operations 11-troubleshooting
fi

for page; do
  case "$page" in
    01-shell|02-containers|11-troubleshooting) width=1800; height=4300 ;;
    03-container-detail|09-feedback|10-operations) width=1290; height=4300 ;;
    04-hosts|05-images|06-volumes|07-networks|08-compose) width=1290; height=2800 ;;
    *) printf 'Unknown design board: %s\n' "$page" >&2; exit 1 ;;
  esac

  raw="$scratch/$page.png"
  logfile="$scratch/$page.log"
  if ! XDG_CONFIG_HOME="$scratch/config" XDG_CACHE_HOME="$scratch/cache" \
    "$browser" --headless=new --disable-gpu --hide-scrollbars --no-first-run \
      --disable-background-networking --force-device-scale-factor=2 \
      "--window-size=$width,$height" "--user-data-dir=$scratch/$page-profile" \
      "--screenshot=$raw" "file://$root/$page.html" >"$logfile" 2>&1 || [[ ! -s $raw ]]; then
    cat "$logfile" >&2
    printf 'Could not render %s\n' "$page" >&2
    exit 1
  fi

  # Crop only the unused space below the board, keeping its full width.
  bounds=$(magick "$raw" -alpha off -fuzz 1% -format '%@' info:)
  if [[ ! $bounds =~ ^[0-9]+x([0-9]+)\+[0-9]+\+([0-9]+)$ ]]; then
    printf 'Unexpected bounds for %s: %s\n' "$page" "$bounds" >&2
    exit 1
  fi
  bottom=$((BASH_REMATCH[1] + BASH_REMATCH[2] + 80))
  if ((bottom > 2 * height)); then
    printf 'Capture height is too small for %s\n' "$page" >&2
    exit 1
  fi

  output="$root/shots/$page.png"
  magick "$raw" -crop "$((width * 2))x$bottom+0+0" +repage -strip "$output"
  magick identify -format '%f %wx%h\n' "$output"
done

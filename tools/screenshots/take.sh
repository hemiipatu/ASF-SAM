#!/usr/bin/env bash
# Retakes the documentation screenshots in docs/images from demo data: ASF-ui from ASF's release, the SAM page from
# ASFSamPlugin/www, made-up bots, games, achievements and schedules (demo_server.py). Nothing talks to Steam.
# Needs Python 3 with Playwright and its Chromium: pip install playwright && python3 -m playwright install chromium
# Usage: tools/screenshots/take.sh [asfVersion]   (default: the ASF submodule's version)
# THEMES=dark (or light) takes only that pass.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
HERE="$ROOT/tools/screenshots"
PYTHON="${PYTHON:-python3}"
PORT="${SCREENSHOTS_PORT:-18243}"
VERSION="${1:-$(git -C "$ROOT/ArchiSteamFarm" describe --tags --exact-match 2>/dev/null || sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/ArchiSteamFarm/Directory.Build.props" | head -n 1)}"
WORK="${SCREENSHOTS_WORK:-${TMPDIR:-/tmp}/asf-screenshots}/${VERSION}"
OUT="$ROOT/docs/images"

# ASF-ui as ASF ships it: the www folder of the release zip
if [ ! -f "$WORK/www/index.html" ]; then
	mkdir -p "$WORK"
	curl -sSLf -o "$WORK/asf.zip" "https://github.com/JustArchiNET/ArchiSteamFarm/releases/download/${VERSION}/ASF-win-x64.zip"
	"$PYTHON" -I -c "
import sys, zipfile
archive = zipfile.ZipFile(sys.argv[1])
archive.extractall(sys.argv[2], [name for name in archive.namelist() if name.startswith('www/')])
" "$WORK/asf.zip" "$WORK"
fi

# Two passes: docs/images, then the same pictures in dark mode in docs/images/dark. Each starts from fresh demo data.
SERVER=
trap '[ -z "$SERVER" ] || kill "$SERVER" 2>/dev/null || true' EXIT
for THEME in ${THEMES:-light dark}; do
	"$PYTHON" "$HERE/demo_server.py" "$WORK/www" "$ROOT/ASFSamPlugin/www" "$PORT" "$VERSION" &
	SERVER=$!
	for _ in $(seq 50); do
		curl -sf -o /dev/null "http://127.0.0.1:$PORT/api/asf" && break
		sleep 0.2
	done

	if [ "$THEME" = dark ]; then TARGET="$OUT/dark"; else TARGET="$OUT"; fi
	mkdir -p "$TARGET"
	"$PYTHON" "$HERE/capture.py" "http://127.0.0.1:$PORT" "$TARGET" "$THEME"
	kill "$SERVER"
	wait "$SERVER" 2>/dev/null || true
	SERVER=
done

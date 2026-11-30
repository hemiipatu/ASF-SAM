#!/usr/bin/env bash
# Verifies ASFSamPlugin.dll only uses types/members that exist in ASF's trimmed single-file release.
# Usage: tools/check-trim.sh [asfVersion] [variant]   (defaults: 6.3.11.7 win-x64)
set -euo pipefail

VERSION="${1:-6.3.11.7}"
VARIANT="${2:-win-x64}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
WORK="${TRIMCHECK_WORK:-${TMPDIR:-/tmp}/asf-trimcheck}/${VERSION}-${VARIANT}"
PLUGIN="$ROOT/ASFSamPlugin/bin/Release/net10.0/ASFSamPlugin.dll"

if [ ! -d "$WORK/extracted" ]; then
	mkdir -p "$WORK"
	curl -sSLf -o "$WORK/asf.zip" "https://github.com/JustArchiNET/ArchiSteamFarm/releases/download/${VERSION}/ASF-${VARIANT}.zip"
	python3 -I -c "import sys,zipfile; zipfile.ZipFile(sys.argv[1]).extract(sys.argv[2], sys.argv[3])" "$WORK/asf.zip" ArchiSteamFarm.exe "$WORK" 2>/dev/null \
		|| python3 -I -c "import sys,zipfile; zipfile.ZipFile(sys.argv[1]).extract(sys.argv[2], sys.argv[3])" "$WORK/asf.zip" ArchiSteamFarm "$WORK"
	BUNDLE="$WORK/ArchiSteamFarm.exe"
	[ -f "$BUNDLE" ] || BUNDLE="$WORK/ArchiSteamFarm"
	python3 -I "$ROOT/tools/extract_bundle.py" "$BUNDLE" "$WORK/extracted"
fi

dotnet build "$ROOT/ASFSamPlugin/ASFSamPlugin.csproj" -c Release --nologo -v q
dotnet build "$ROOT/tools/TrimCheck/TrimCheck.csproj" -c Release --nologo -v q
dotnet "$ROOT/tools/TrimCheck/bin/Release/net11.0/TrimCheck.dll" "$PLUGIN" "$WORK/extracted"

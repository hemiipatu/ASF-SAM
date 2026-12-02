#!/usr/bin/env bash
# Verifies ASFSamPlugin.dll only uses types/members that exist in ASF's trimmed single-file release.
# Usage: tools/check-trim.sh [asfVersion] [variant]   (defaults: the ASF submodule's version; win-x64)
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
VERSION="${1:-$(git -C "$ROOT/ArchiSteamFarm" describe --tags --exact-match 2>/dev/null || sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/ArchiSteamFarm/Directory.Build.props" | head -n 1)}"
VARIANT="${2:-win-x64}"
TFM="$(sed -n 's:.*<TargetFramework>\(.*\)</TargetFramework>.*:\1:p' "$ROOT/Directory.Build.props")"
WORK="${TRIMCHECK_WORK:-${TMPDIR:-/tmp}/asf-trimcheck}/${VERSION}-${VARIANT}"
PLUGIN="$ROOT/ASFSamPlugin/bin/Release/$TFM/ASFSamPlugin.dll"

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

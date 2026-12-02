#!/usr/bin/env bash
# Clean Release build + trim check, then a ready-to-copy dist/ASFSamPlugin folder and
# dist/ASFSamPlugin-<version>-ASF-<asfVersion>.zip
# Usage: tools/package.sh [asfVersion] [variant]   (defaults: the ASF submodule's version; win-x64)
# The zip holds the folder's contents at its root: ASF extracts a plugin update straight into the plugin's own folder.
# Its name carries the ASF version it was built for: the plugin only updates itself to a release built for the running ASF.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"

# The submodule's tag, or (in a shallow checkout without tags, as in CI) the <Version> in ASF's own Directory.Build.props
ASF_VERSION="${1:-$(git -C ArchiSteamFarm describe --tags --exact-match 2>/dev/null || sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' ArchiSteamFarm/Directory.Build.props | head -n 1)}"
if ! [[ "$ASF_VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
	echo "Need an ASF release version (A.B.C.D), got '$ASF_VERSION': check out a release tag in ArchiSteamFarm/ or pass one" >&2
	exit 1
fi
dotnet build-server shutdown >/dev/null 2>&1 || true
rm -rf ASFSamPlugin/bin ASFSamPlugin/obj
bash tools/check-trim.sh "$ASF_VERSION" "${2:-win-x64}"

OUT="ASFSamPlugin/bin/Release/$(sed -n 's:.*<TargetFramework>\(.*\)</TargetFramework>.*:\1:p' Directory.Build.props)"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)"

ZIP="dist/ASFSamPlugin-$VERSION-ASF-$ASF_VERSION.zip"

rm -rf dist
mkdir -p dist/ASFSamPlugin
cp "$OUT/ASFSamPlugin.dll" dist/ASFSamPlugin/
cp -r "$OUT/www" dist/ASFSamPlugin/
# Licenses and attributions travel with every package
cp LICENSE.txt THIRD-PARTY-NOTICES.md dist/ASFSamPlugin/
cp -r LICENSES dist/ASFSamPlugin/

grep -q 'data-tab="schedule"' dist/ASFSamPlugin/www/index.html
grep -q "app.js?v=$VERSION" dist/ASFSamPlugin/www/index.html
grep -q "PAGE_VERSION = \"$VERSION\"" dist/ASFSamPlugin/www/app.js

python3 -I -c "
import os, sys, zipfile
root, target = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(target, 'w', zipfile.ZIP_DEFLATED) as z:
    for folder, _, files in os.walk(root):
        for name in sorted(files):
            path = os.path.join(folder, name)
            z.write(path, os.path.relpath(path, root))
" dist/ASFSamPlugin "$ZIP"

# The plugin picks the update by this name and needs the DLL and www/ at the zip root
python3 -I -c "
import sys, zipfile
names = set(zipfile.ZipFile(sys.argv[1]).namelist())
missing = [n for n in ('ASFSamPlugin.dll', 'www/index.html', 'www/app.js') if n not in names]
sys.exit('zip is missing: ' + ', '.join(missing) if missing else 0)
" "$ZIP"

echo "Packaged $VERSION for ASF $ASF_VERSION:"
find dist -type f -exec ls -la --time-style=+%Y-%m-%d\ %H:%M:%S {} \;

#!/usr/bin/env bash
# Clean Release build + trim check, then a ready-to-copy dist/ASFSamPlugin folder and dist/ASFSamPlugin-<version>.zip
# The zip holds the folder's contents at its root: ASF extracts a plugin update straight into the plugin's own folder
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"

dotnet build-server shutdown >/dev/null 2>&1 || true
rm -rf ASFSamPlugin/bin ASFSamPlugin/obj
bash tools/check-trim.sh "$@"

OUT="ASFSamPlugin/bin/Release/net10.0"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)"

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
" dist/ASFSamPlugin "dist/ASFSamPlugin-$VERSION.zip"

# ASF picks the update by this name and needs the DLL and www/ at the zip root
python3 -I -c "
import sys, zipfile
names = set(zipfile.ZipFile(sys.argv[1]).namelist())
missing = [n for n in ('ASFSamPlugin.dll', 'www/index.html', 'www/app.js') if n not in names]
sys.exit('zip is missing: ' + ', '.join(missing) if missing else 0)
" "dist/ASFSamPlugin-$VERSION.zip"

echo "Packaged $VERSION:"
find dist -type f -exec ls -la --time-style=+%Y-%m-%d\ %H:%M:%S {} \;

#!/usr/bin/env python3
"""Moves the plugin to another ASF release: the submodule, the plugin's version and every mention of either.

Usage: python3 tools/retarget.py <asfVersion> [result.json]

It edits files and commits nothing. Afterwards, run the tests and tools/package.sh, and retake the screenshots.
.github/workflows/source_health.yml runs it when ASF has a new stable release. Workflow files are left alone, because a
workflow's token can't change them. result.json, when given, describes what was done.
"""
import io
import json
import pathlib
import re
import subprocess
import sys
import urllib.request
import zipfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
PROPS = 'Directory.Build.props'
ASF_REPO = 'https://github.com/JustArchiNET/ArchiSteamFarm'
VERSION = r'\d+\.\d+\.\d+\.\d+'

# These say which ASF-ui the page's styles match, so they only move when ASF-ui's styles are the same in both releases
STYLE_NOTES = ('/www/style.css', 'docs/design.md')


def git(*args, cwd=ROOT):
    done = subprocess.run(['git', *args], cwd=cwd, capture_output=True, text=True)
    if done.returncode:
        sys.exit(f"git {args[0]} failed: {done.stderr.strip()}")
    return done.stdout


def find(pattern, text, what):
    match = re.search(pattern, text)
    if not match:
        sys.exit(f"Couldn't find {what}")
    return match.group(1)


def whole(version):
    """Matches a version that isn't part of a longer one."""
    return re.compile(rf'(?<![\d.]){re.escape(version)}(?!\.?\d)')


def read_ui(asf_version):
    """ASF-ui in an ASF release: its main bundle's name, and its style blocks in an order that doesn't depend on the build."""
    url = f'{ASF_REPO}/releases/download/{asf_version}/ASF-win-x64.zip'
    with urllib.request.urlopen(url, timeout=60) as response:
        archive = zipfile.ZipFile(io.BytesIO(response.read()))
    for name in archive.namelist():
        if re.fullmatch(r'www/scripts/main\.\w+\.bundle\.js', name):
            script = archive.read(name).decode('utf-8')
            blocks = re.findall(r'\.push\(\[\w+\.id,\s*(["\'`])(.*?)(?<!\\)\1', script, re.S)
            return name.rsplit('/', 1)[1], sorted(block[1] for block in blocks)
    return None, []


def main():
    if len(sys.argv) not in (2, 3) or not re.fullmatch(VERSION, sys.argv[1]):
        sys.exit(__doc__)
    new_asf = sys.argv[1]

    props = (ROOT / PROPS).read_text(encoding='utf-8')
    old_asf = find(rf'\(ASF ({VERSION}) runs on', props, f'the targeted ASF version in {PROPS}')
    old_plugin = find(rf'<Version>({VERSION})</Version>', props, f'<Version> in {PROPS}')
    if new_asf == old_asf:
        sys.exit(f'Already on ASF {new_asf}')
    head, build = old_plugin.rsplit('.', 1)
    new_plugin = f'{head}.{int(build) + 1}'

    submodule = ROOT / 'ArchiSteamFarm'
    git('fetch', '--quiet', '--depth', '1', 'origin', f'refs/tags/{new_asf}:refs/tags/{new_asf}', cwd=submodule)
    git('checkout', '--quiet', '--detach', f'refs/tags/{new_asf}', cwd=submodule)
    framework = r'<TargetFramework>(.*?)</TargetFramework>'
    ours = find(framework, props, f'<TargetFramework> in {PROPS}')
    theirs = find(framework, (submodule / PROPS).read_text(encoding='utf-8'), "ASF's <TargetFramework>")
    if ours != theirs:
        sys.exit(f'ASF {new_asf} moved from {ours} to {theirs}: this needs retargeting by hand')

    old_bundle, old_styles = read_ui(old_asf)
    new_bundle, new_styles = read_ui(new_asf)
    # No styles found means ASF-ui is built differently now, which needs looking at just as much
    same_styles = bool(old_styles) and old_styles == new_styles

    changed = []
    for path in git('ls-files', '-z').split('\0'):
        file = ROOT / path
        if not path or path.startswith('.github/workflows/') or '.Tests/' in path or not file.is_file():
            continue
        raw = file.read_bytes()
        if b'\0' in raw:
            continue
        text = before = raw.decode('utf-8')

        text = whole(old_plugin).sub(new_plugin, text)
        if same_styles or not path.endswith(STYLE_NOTES):
            text = whole(old_asf).sub(new_asf, text)
            if old_bundle and new_bundle:
                text = text.replace(old_bundle, new_bundle)
        if path == 'README.md':
            # "Which version do I need?": the last plugin version for the ASF release being left goes first in the brackets
            row = re.compile(rf'^(\| {re.escape(new_asf)} \| `[^`]*`)(?: \((.*?)\))?', re.M)
            text, rows = row.subn(lambda m: f'{m[1]} ({old_asf} up to {old_plugin}' + (f'; {m[2]})' if m[2] else ')'), text)
            if rows != 1:
                sys.exit(f"Expected one README table row for ASF {old_asf}, found {rows}")

        if text != before:
            file.write_bytes(text.encode('utf-8'))
            changed.append(path)

    result = {
        'old_asf': old_asf, 'new_asf': new_asf, 'old_plugin': old_plugin, 'new_plugin': new_plugin,
        'submodule': git('rev-parse', 'HEAD', cwd=submodule).strip(), 'same_styles': same_styles, 'changed': changed,
    }
    if len(sys.argv) == 3:
        pathlib.Path(sys.argv[2]).write_text(json.dumps(result, indent=2), encoding='utf-8')

    print(f'ASF {old_asf} -> {new_asf}, plugin {old_plugin} -> {new_plugin}')
    print('\n'.join(f'  {path}' for path in changed))
    print("ASF-ui's styles are the same" if same_styles
          else f"ASF-ui's styles changed: compare part 1 of style.css, then update {' and '.join(STYLE_NOTES)}")


if __name__ == '__main__':
    main()

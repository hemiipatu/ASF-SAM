# Contributing

## Commit messages

This repo uses [Conventional Commits](https://www.conventionalcommits.org/):

```
<type>(<optional scope>): <short imperative summary>

<optional body: what changed and why>
```

Types:

| Type | Use for |
| --- | --- |
| `init` | the very first commit |
| `feat` | a new feature or user-visible capability |
| `fix` | a bug fix |
| `style` | look and layout of the web page (no behaviour change) |
| `perf` | speed or smoothness improvements |
| `refactor` | code changes that don't change behaviour |
| `docs` | README, design notes, comments |
| `build` | build, packaging and tooling (`tools/`, `.csproj`, `Directory.*.props`) |
| `ci` | GitHub workflows and repository automation (`.github/workflows/`, `dependabot.yml`) |
| `chore` | everything else (version bumps, housekeeping) |

Scopes in use: `web` (the SAM page in `www/`), `asf-ui` (integration into ASF's web UI), `schedule`,
`build`. Keep the subject lowercase, under ~72 characters, without a trailing full stop; put the plugin
version in brackets when the change ships in a new package, e.g. `fix(web): ... (0.6.4.0)`.

## Before committing

Run `tools/package.sh`: it does a clean Release build, the trim check against ASF's win-x64 release, and
produces `dist/`. Bump `<Version>` in `Directory.Build.props` together with `PAGE_VERSION` in `www/app.js` and
the `?v=` asset versions in `www/index.html` (the build fails if they disagree).

## Branches

| Branch | Builds for | Versions | Use |
| :--- | :--- | :--- | :--- |
| `master` | The current ASF major version (ASF 7) | 0.8 and later | All new work |
| `asf-v6` | ASF 6.3.11.7 | 0.7.x | Fixes ASF 6 users need, nothing else |

Make every change on `master` first. If ASF 6 users need it too, cherry-pick the squash commit onto a branch from
`asf-v6` and open a pull request against `asf-v6`. Each branch keeps its own ASF submodule, target framework and
version series, so never merge one branch into the other.

## Releases

Releases are made by `.github/workflows/release.yml` when the plugin changes on `master` or `asf-v6` and `<Version>`
has no `v<version>` tag yet; the release notes are grouped from these commit types since the branch's previous tag.
Only releases from `master` are marked as GitHub's latest release.

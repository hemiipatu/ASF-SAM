# ASF-SAM

> Steam Achievement Manager for ArchiSteamFarm: lock, unlock and schedule achievements and edit statistics for your ASF bots, from a page built into ASF's own web interface.

<!-- Static badges while the repository is local only. Once it is on GitHub, switch to live ones like the SAM fork's
     (issues, closed issues, CI workflow status, latest release) using https://github.com/hemiipatu/ASF-SAM. -->
![Version 0.6.6.0](https://img.shields.io/badge/version-0.6.6.0-blue.svg?style=for-the-badge)
![ASF 6.3.11.7](https://img.shields.io/badge/ASF-6.3.11.7-367fa9.svg?style=for-the-badge)
![.NET 10](https://img.shields.io/badge/.net-10-512bd4.svg?style=for-the-badge)
![ASF build: win-x64 (trimmed) safe](https://img.shields.io/badge/asf%20build-win--x64%20trimmed%20safe-green.svg?style=for-the-badge)
![Type: ASF plugin](https://img.shields.io/badge/type-asf%20plugin-lightgrey.svg?style=for-the-badge)
[![License: zlib](https://img.shields.io/badge/license-zlib-blue.svg?style=for-the-badge)](LICENSE.txt)

## 📋 Overview

**ASF-SAM** is an [ArchiSteamFarm](https://github.com/JustArchiNET/ArchiSteamFarm) (ASF) plugin that brings the features of
[Steam Achievement Manager](https://github.com/hemiipatu/SteamAchievementManager) to ASF bots. It talks to Steam over each
bot's existing connection, so no Steam client is needed, and it adds a **SAM** page to ASF's web interface (ASF-ui) that
looks and behaves like the rest of ASF-ui.

### What It Does

1. **Lists each bot's games**, with logos and search, and opens any app by its ID
2. **Locks and unlocks achievements** and edits statistics, one at a time or in bulk, then commits them in one write
3. **Schedules unlocks** at the same pace as another player's recorded unlock times, ported from SAM's scheduler
4. **Fits into ASF-ui**: a SAM menu entry, a trophy button on every bot card, ASF-ui's theme, dark mode, icons and tooltips, and its IPC password
5. **Adds chat/console commands** (`samlist`, `samunlock`, `samlock`, `samschedule`, `samhelp`) for quick changes without the page

## ⚙️ Requirements

### Running
- **ASF 6.3.11.7**, the Windows build (`ASF-win-x64`) or the generic build. The plugin is built for this exact version
- **ASF's IPC enabled** (the default, on port 1242) for the web page
- **Bots logged in to Steam** that own the games you want to change
- **A writable plugin folder** for schedules and the menu link (or `%LOCALAPPDATA%` is used instead)

### Building from source
- **.NET SDK 11** (builds the .NET 10 plugin) on Windows, Linux or WSL
- **git** (ASF is a submodule), **python3** and **curl** (trim check and packaging)
- On WSL/Linux: **ICU** (`sudo apt install libicu78` on Ubuntu 26.04), otherwise `dotnet` exits at start

## 🚀 Quick Start

> 📘 For the full walkthrough (verification, updating, ASF updates, uninstalling) see the
> **[Installation Guide](docs/INSTALLATION_GUIDE.md)**.

### Installation

1. **Build the package** (or use an existing one from `dist\`):
   ```bash
   tools/package.sh
   ```

2. **Stop ASF.**

3. **Copy the package folder** into ASF's `plugins` folder, replacing any older copy:
   ```
   dist\ASFSamPlugin\  →  <ASF folder>\plugins\ASFSamPlugin\
   ```
   It contains `ASFSamPlugin.dll`, the `www\` folder and the license files; the DLL and `www\` must come from the same build.

4. **Start ASF.** The log shows `SamPlugin 0.6.6.0 loaded` and `added a SAM link to ASF-ui's menu`.

5. **Open ASF's web interface** (`http://localhost:1242/`), press **Ctrl+F5** once, and choose **SAM** in the side menu.

### Usage

| Task | How |
|------|-----|
| Open SAM | **SAM** in ASF-ui's side menu, or the trophy button on a bot card (opens SAM for that bot) |
| Switch bot | Bot picker at the top of the SAM page |
| Find a game | Type in **Search games**; type an app ID and choose **Open AppID** for games not in the list |
| Lock or unlock achievements | Tick them, or use **Lock**, **Invert** or **Unlock** (they apply to the achievements shown; the number says how many change), then **Commit changes** |
| Show only some achievements | The **All**, **Locked** and **Unlocked** filter, or type in **Filter achievements** (matches names, API names and descriptions) |
| Edit statistics | **Stats** tab, tick the confirmation box, edit values, then **Commit changes** |
| Undo changes before committing | **Discard** |
| Reset a game | **Reset…**: unprotected stats go back to their defaults, optionally also locking unprotected achievements |
| Reload from Steam | Refresh button (↻) |
| Schedule unlocks | **Schedule** tab (see [Scheduling Achievements](#scheduling-achievements)) |
| See all schedules | **Schedules** button at the top of the SAM page |
| Use commands | Send `samhelp` to a bot or in ASF's console/Commands page |

#### Commands

All commands need **Master** access. Without `[bots]` the command acts on the bot that received it.

| Command | What it does |
|---------|--------------|
| `samhelp` | Lists the commands |
| `samlist [bots] <appID>` | Lists achievements: `[x]` unlocked, unlock time, `[protected]` |
| `samunlock [bots] <appID> <apiName[,apiName...]\|all>` | Unlocks achievements |
| `samlock [bots] <appID> <apiName[,apiName...]\|all>` | Locks achievements |
| `samschedule [bots]` | Shows the status of schedules |

### Scheduling Achievements

Scheduling unlocks a game's achievements at the same pace as another player.

1. Open a game and select the **Schedule** tab.
2. Enter a Steam Community or Steam Hunters profile URL (`/id/...` or `/profiles/...`) and choose **Load player**. Custom URLs are resolved through Steam Community. The preview shows the player's name and Steam ID.
3. Review the scheduled and skipped achievements, then choose **Save & start** (or **Save paused**). **Pause**, **Start / resume** and **Delete** control it afterwards.

#### Timing

- The first achievement unlocks immediately. Later ones follow the source player's intervals, including time spent on skipped achievements.
- Achievements the bot already has, protected ones, and ones without a recorded unlock time are skipped. Simultaneous unlocks are ordered by achievement ID.
- **Breaks**: gaps longer than a threshold (default 6 hours) can be replaced with a short break (default 10 minutes).
- **Speed**: all other gaps can be sped up by a multiplier (1 = real time, up to 1000).

#### Running and resuming

A started schedule runs inside ASF until it is paused, deleted, completed, or stopped by a Steam error.

- Waiting time only counts while the schedule is running **and** its bot is online. Time while ASF is closed or the bot is offline does not count, so there is no burst of catch-up unlocks.
- Schedules are saved after every unlock (and every 30 seconds) and resume automatically after ASF restarts.
- A Steam error pauses the schedule and shows the error; **Start / resume** clears it.
- Before each unlock the bot's state is re-read; an achievement that is already unlocked is simply skipped.

## 🏗️ Architecture Diagram

```
User opens ASF-ui and chooses SAM (or a bot card's trophy button)
        ↓
asf-ui-menu.js shows /SAM/?embedded=1 in a frame over ASF-ui's content area
        ↓
SAM page (www/) calls the plugin's API on ASF's IPC server: /Api/SAM/... (IPC password)
        ↓
SamController → UserStatsHandler (SteamKit2 handler on the bot's Steam connection)
        ↓
ClientGetUserStats: stats, unlock times and the binary KeyValues schema
        ↓
User changes achievements / stats, or a schedule is due (ScheduleManager, every second)
        ↓
ClientStoreUserStats2 writes the changed stat blocks → Steam confirms
```

## 📁 Directory Structure

After installing and the first start, the plugin folder in ASF looks like this:

```
<ASF folder>\plugins\ASFSamPlugin\
├── ASFSamPlugin.dll        # the plugin
├── LICENSE.txt             # zlib License
├── THIRD-PARTY-NOTICES.md  # credits for SAM, ASF-ui and Font Awesome
├── LICENSES\Apache-2.0.txt # license text for the ASF-ui parts
├── www\                    # the SAM page (index.html, app.js, style.css, icons.js, tooltip.js, asf-ui-menu.js)
├── schedules\              # one <bot>_<appID>.json per schedule (created on first start)
└── asf-ui\index.html       # ASF-ui's page plus the SAM menu script (regenerated every start)
```

If the plugin folder isn't writable, `schedules\` and `asf-ui\` are created in `%LOCALAPPDATA%\ASFSamPlugin\` instead.

## 🧩 Components

### 1. **SamPlugin** - Plugin entry and commands
- Registers a `UserStatsHandler` for every bot
- Handles `samhelp`, `samlist`, `samunlock`, `samlock` and `samschedule`
- Serves the `www\` folder at `/SAM`
- Starts the scheduler

### 2. **UserStatsHandler** - Steam stats
- Reads stats and schema with `ClientGetUserStats` (own account or another player)
- Writes achievement bits and stat values with `ClientStoreUserStats2`, using `crc_stats` from the read
- Refuses protected achievements and stats, values outside min/max, and decreases to increment-only stats

### 3. **StatsSchema** - Schema parser
- Port of SAM's `LoadUserGameStatsSchema`: binary KeyValues, the same format as SAM's `UserGameStatsSchema_<appid>.bin`
- Achievements (bits of "bits" stats), integer/float stats, names, descriptions, icons, permissions

### 4. **SamController** - Web API
- `/Api/SAM/...` endpoints for bots, games, achievements, stats, reset and schedules, protected by ASF's IPC password

### 5. **Scheduling** - Scheduler
- `ScheduleBuilder`: resolves profiles and builds the schedule with SAM's timing rules
- `ScheduleManager`: runs, saves and resumes schedules

### 6. **AsfUiMenu** and **www\** - Web interface
- `AsfUiMenu`: adds the SAM menu entry by serving a copy of ASF-ui's page with one extra script
- `www\`: the SAM page, styled with a copy of ASF-ui's CSS (see [docs/design.md](docs/design.md))

### 7. **tools\** - Build tooling
- `package.sh`: clean build, trim check, `dist\` folder and zip
- `check-trim.sh`, `TrimCheck`, `extract_bundle.py`: verify the plugin against ASF's trimmed release

## ⚙️ Configuration

The plugin has no config file of its own; everything is on the page or follows ASF-ui.

### Theme
The SAM page uses ASF-ui's theme colour and dark mode, live while embedded, otherwise from ASF-ui's saved settings.

### Tooltips
Tooltips use ASF-ui's tooltip delay setting.

### Standalone page
`http://<asf-host>:1242/SAM/` opens inside ASF-ui. Add `?standalone=1` to open it on its own.

### Updating the version
`<Version>` in `Directory.Build.props`, `PAGE_VERSION` in `www/app.js` and the `?v=` numbers in `www/index.html` must match; the build fails otherwise.

## 🐛 Troubleshooting

### "Unknown command!"
The plugin isn't loaded or isn't the current build. Check the ASF log at start for `SamPlugin ... loaded`, and that `plugins\` contains only one copy of `ASFSamPlugin.dll`. If any plugin fails to load, ASF loads no plugins at all.

### "MissingMethodException" or "Unable to load one or more of the requested types"
The plugin was built for a different ASF version. ASF's Windows build is trimmed, so the plugin must match the exact ASF release. Rebuild after updating ASF (see [Building](#%EF%B8%8F-building)) and run `tools/check-trim.sh <version> win-x64`; it must print `OK`.

### The page looks old, or shows a red version warning in the footer
The DLL and `www\` come from different builds, or the browser still has old files. Copy the whole `dist\ASFSamPlugin\` folder again, restart ASF and press **Ctrl+F5**.

### Schedules aren't saved
ASF can't write to the plugin folder. Schedules then go to `%LOCALAPPDATA%\ASFSamPlugin\schedules`; the ASF log and the page footer show which folder is used. If neither works, the Schedule tab says why scheduling is off.

### "Steam refused the player's stats"
The source player's profile or game details are private. Use a player with a public profile.

### No SAM entry in ASF-ui's menu
Check the ASF log for `added a SAM link to ASF-ui's menu`, then reload with **Ctrl+F5**.

## 🔒 Security

- The page and API sit behind ASF's IPC password. The page reuses the password ASF-ui saved in the same browser and asks only if there is none or it is rejected.
- Commands need **Master** access, the same as ASF's own account-changing commands.
- Protected achievements and stats (set only by game servers) are never changed.
- Changing achievements and stats can break game progress and may break leaderboard or game rules. Use it on accounts you own and accept the risk for.

## 🛠️ Building

```bash
git submodule update --init
tools/package.sh
```

`tools/package.sh` does a clean Release build, runs the trim check against ASF's `win-x64` release and writes `dist\ASFSamPlugin\` plus `dist\ASFSamPlugin-<version>.zip`. The ASF submodule is pinned to the `6.3.11.7` tag; to target another ASF release, check out its tag in `ArchiSteamFarm\`, match its `TargetFramework` and run the script again.

## 📚 File Reference

| File | Purpose | Platform |
|------|---------|----------|
| `ASFSamPlugin/ASFSamPlugin.csproj` | Plugin project | .NET 10 |
| `ASFSamPlugin/SamPlugin.cs` | Plugin entry, commands, handler registration | .NET 10 |
| `ASFSamPlugin/UserStatsHandler.cs` | Steam stats read/write | .NET 10 |
| `ASFSamPlugin/StatsSchema.cs` | Schema parser | .NET 10 |
| `ASFSamPlugin/Api/SamController.cs` | `/Api/SAM` endpoints | .NET 10 |
| `ASFSamPlugin/Scheduling/` | Schedule model, builder and runner | .NET 10 |
| `ASFSamPlugin/AsfUiMenu.cs` | SAM entry in ASF-ui's menu | .NET 10 |
| `ASFSamPlugin/www/` | The SAM page and ASF-ui integration scripts | Browser |
| `ArchiSteamFarm/` | ASF source (submodule, tag 6.3.11.7) | .NET 10 |
| `Directory.Build.props` | Version and shared build settings | All |
| `Directory.Packages.props` | Package versions (from ASF) | All |
| `tools/package.sh` | Build, trim check and package | Linux / WSL |
| `tools/check-trim.sh` | Trim check against an ASF release | Linux / WSL |
| `tools/TrimCheck/` | Reference checker | .NET 11 |
| `tools/extract_bundle.py` | Extracts ASF's single-file bundle | Python 3 |
| `docs/INSTALLATION_GUIDE.md` | Installation, verification, updating and uninstallation | All |
| `docs/design.md` | ASF-ui classes and tokens the page relies on | All |
| `.github/ISSUE_TEMPLATE/config.yml` | Issue chooser settings and support links | All |
| `.github/ISSUE_TEMPLATE/bug_report.yml` | Form for reporting bugs | All |
| `.github/ISSUE_TEMPLATE/feature_request.yml` | Form for feature requests and build issues | All |
| `.github/workflows/ci.yml` | Build, trim check, JavaScript check and package check | Linux |
| `.github/workflows/codeql.yml` | CodeQL security analysis (C#, JavaScript, Actions) | Linux |
| `.github/workflows/release.yml` | Versioned releases with the plugin zip | Linux |
| `.github/workflows/issue_triage.yml` | Labels and acknowledges new bug reports | All |
| `.github/workflows/source_health.yml` | Weekly check of the services ASF-SAM depends on | All |
| `.github/dependabot.yml` | Weekly GitHub Actions updates | All |
| `dist/` | Package output (not in git) | All |
| `CONTRIBUTING.md` | Commit message format and build steps | All |
| `LICENSE.txt` | zlib License | All |
| `THIRD-PARTY-NOTICES.md` | Credits and licenses for SAM, ASF-ui and Font Awesome | All |
| `LICENSES/Apache-2.0.txt` | Apache License 2.0 text (ASF-ui) | All |
| `README.md` | This file | All |

## 📄 License

This project is licensed under the **zlib License**. See [LICENSE.txt](LICENSE.txt) file for details.

### Third-party notices

Parts of ASF-SAM come from other projects, credited in full in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md),
which is also shipped in the plugin package:

- **[Steam Achievement Manager](https://github.com/gibbed/SteamAchievementManager)** by Rick (gibbed), and
  [hemiipatu's fork](https://github.com/hemiipatu/SteamAchievementManager): the schema parser and the scheduler
  are ported from it (zlib License; modified)
- **[ASF-ui](https://github.com/JustArchiNET/ASF-ui)** by JustArchiNET: the page's design tokens, component styles
  and tooltip styles are copied and adapted from it (Apache License 2.0, see [LICENSES/Apache-2.0.txt](LICENSES/Apache-2.0.txt))
- **[Font Awesome Free](https://fontawesome.com)** by Fonticons, Inc.: the icons (CC BY 4.0)

The plugin is built against [ArchiSteamFarm](https://github.com/JustArchiNET/ArchiSteamFarm) (Apache 2.0) and
[SteamKit2](https://github.com/SteamRE/SteamKit) (LGPL 2.1), which ASF already ships; they are not included in the package.

## 🤝 Contributing

Commits follow [Conventional Commits](https://www.conventionalcommits.org/) (`feat:`, `fix:`, `style:`, ...). See [CONTRIBUTING.md](CONTRIBUTING.md) for the format and the build steps to run before committing.

## 🔗 Related Resources

- [ArchiSteamFarm](https://github.com/JustArchiNET/ArchiSteamFarm)
- [ASF-ui](https://github.com/JustArchiNET/ASF-ui)
- [Steam Achievement Manager (hemiipatu fork)](https://github.com/hemiipatu/SteamAchievementManager)
- [SteamKit2](https://github.com/SteamRE/SteamKit)
- [Steam Hunters](https://steamhunters.com/)
- [Font Awesome Free license](https://fontawesome.com/license/free)

---

**Last Updated:** November 2026

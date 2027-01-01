# ASF-SAM

> Steam Achievement Manager for ArchiSteamFarm: lock, unlock and schedule achievements and edit statistics for your ASF bots, from a page built into ASF's own web interface.

![GitHub issues](https://img.shields.io/github/issues/hemiipatu/asf-sam?style=for-the-badge)
![GitHub closed issues](https://img.shields.io/github/issues-closed/hemiipatu/asf-sam?style=for-the-badge)
[![CI](https://img.shields.io/github/actions/workflow/status/hemiipatu/asf-sam/ci.yml?branch=master&label=ci&style=for-the-badge)](https://github.com/hemiipatu/ASF-SAM/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/hemiipatu/asf-sam?style=for-the-badge)](https://github.com/hemiipatu/ASF-SAM/releases/latest)
![ASF 7.0.1.10](https://img.shields.io/badge/asf-7.0.1.10-367fa9.svg?style=for-the-badge)
![.NET 11](https://img.shields.io/badge/.net-11-512bd4.svg?style=for-the-badge)
[![License: zlib](https://img.shields.io/badge/license-zlib-blue.svg?style=for-the-badge)](LICENSE.txt)
[![Maintenance](https://img.shields.io/badge/maintained%3f-yes-green.svg?style=for-the-badge)](https://github.com/hemiipatu/ASF-SAM/graphs/commit-activity)

## 📋 Overview

**ASF-SAM** is an [ArchiSteamFarm](https://github.com/JustArchiNET/ArchiSteamFarm) (ASF) plugin that brings the features of
[Steam Achievement Manager](https://github.com/hemiipatu/SteamAchievementManager) to ASF bots. It talks to Steam over each
bot's existing connection, so no Steam client is needed, and it adds a **SAM** page to ASF's web interface (ASF-ui) that
looks and behaves like the rest of ASF-ui.

![SAM's games list inside ASF-ui: a ring with the library's overall progress, each game's art, achievement progress, search, sorting, Hide completed and Hide no achievements](docs/images/games-list.png)

More screenshots, including dark mode, ASF-ui's theme colours, stats and schedules, are in the [Gallery](docs/GALLERY.md).

### What It Does

1. **Lists each bot's games**, with logos, search, achievement completion, sorting (by name or by completion), options to hide completed games and games without achievements, and opens any app by its ID
2. **Locks and unlocks achievements** and edits statistics, one at a time or in bulk, then commits them in one write, which you can revert for 5 minutes
3. **Schedules unlocks** at the same pace as another player's recorded unlock times, ported from SAM's scheduler
4. **Fits into ASF-ui**: a SAM menu entry, a side menu with one group open at a time so everything stays in reach, a trophy button on every bot card, ASF-ui's theme, dark mode, icons and tooltips, and its IPC password
5. **Adds chat/console commands** (`samlist`, `samunlock`, `samlock`, `samschedule`, `samhelp`) for quick changes without the page

## ⚙️ Requirements

### Which version do I need?

Each release has one zip per ASF version: `ASFSamPlugin-<version>-ASF-<ASF version>.zip`. Take the one whose name ends
in your ASF version. The first number of the zip's version is the ASF major version it's built for (7.x.x.x for ASF 7,
6.x.x.x for ASF 6), and it only goes up when that zip changes; the release's own number (`v0.8.0.<n>`) goes up on every
release. ASF's plugin updater picks the right zip by itself, including when ASF updates from 6 to 7, and skips a zip
whose version you already have.

| Your ASF | Zip | Built from |
| :--- | :--- | :--- |
| 7.0.1.10 | `ASFSamPlugin-7.x.x.x-ASF-7.0.1.10.zip` (7.0.0.12 up to 7.1.0.25; 7.0.0.11 up to 7.1.0.10; 0.8.0.0 before) | `master` |
| 6.3.11.7 | `ASFSamPlugin-6.x.x.x-ASF-6.3.11.7.zip` (0.7.x before) | `asf-v6` (fixes only) |

Both are in the [latest release](https://github.com/hemiipatu/ASF-SAM/releases/latest).

### ArchiSteamFarm

- **ASF 7.0.1.10**, the Windows build (`ASF-win-x64`) or the generic build. The plugin is built for this exact version (for ASF 6.3.11.7, use 6.x: see [Which version do I need?](#which-version-do-i-need))
- **ASF's IPC enabled** (the default, on port 1242) for the web page
- **Bots logged in to Steam** that own the games you want to change
- **A writable plugin folder** for schedules and the menu link (or `%LOCALAPPDATA%` is used instead)

### Building from source

- **.NET SDK 11** on Windows, Linux or WSL
- **git** (ASF is a submodule), **python3** and **curl** (trim check and packaging)
- On WSL/Linux: **ICU** (`sudo apt install libicu78` on Ubuntu 26.04), otherwise `dotnet` exits at start

## 🚀 Quick Start

> 📘 For the full walkthrough (verification, updating, ASF updates, uninstalling) see the
> **[Installation Guide](docs/INSTALLATION_GUIDE.md)**.

### Windows Installation

1. **Download or build** the plugin: get `ASFSamPlugin-<version>-ASF-<ASF version>.zip` from the
   [latest release](https://github.com/hemiipatu/ASF-SAM/releases/latest), or build it (see [Building](#%EF%B8%8F-building)):
   ```bash
   tools/package.sh
   ```

2. **Stop ASF.**

3. **Extract the zip into `plugins\ASFSamPlugin\`** in ASF's folder (or copy the `dist\ASFSamPlugin` folder there), replacing any older copy:
   ```
   <ASF folder>\plugins\ASFSamPlugin\
   ```
   It contains `ASFSamPlugin.dll`, the `www\` folder and the licence files; the DLL and `www\` must come from the same build.

4. **Start ASF.** The log shows `SamPlugin 7.1.0.27 loaded` and `added a SAM link to ASF-ui's menu`.

5. **Open ASF's web interface** (`http://localhost:1242/`), press **Ctrl+F5** once, and choose **SAM** in the side menu.

> 🔄 **Updates:** ASF updates the plugin from this repository's releases. Run `updateplugins stable ASFSamPlugin`, or add
> `ASFSamPlugin` to **PluginsUpdateList** (ASF-ui's **ASF Config**, **Plugins** section, or `ASF.json`) to update it
> automatically with ASF. Your schedules are kept, and it only installs a zip built for the ASF version you run. Coming
> from 0.7.x or 0.8.0.0? Update by hand once (see the [Installation Guide](docs/INSTALLATION_GUIDE.md#-updating)).

### Usage

![A game's achievements: the game's art and progress bar, the Achievements, Stats and Schedule tabs, two locked ones ticked and outlined, and Commit changes with 2 pending changes](docs/images/game-achievements.png)

| Task | How |
|------|-----|
| Open SAM | **SAM** in ASF-ui's side menu, or the trophy button on a bot card (opens SAM for that bot) |
| Open ASF-ui on SAM | **UI Config** > **Default page** > **SAM**, then **Save** |
| List SAM inside the menu's **Plugins** entry | **UI Config** > **Plugin pages** > **Inside Plugins**, then **Save** |
| Switch bot | Bot picker at the top of the SAM page |
| Find a game | Type in **Search games**; type an app ID and choose **Open AppID** for games not in the list |
| See your overall progress | The ring beside the title adds up the achievements the bot has unlocked across every game whose progress Steam reports, hidden ones too, with how many games are complete |
| Hide games | **Hide completed** hides games with every achievement unlocked. **Hide no achievements** (on until you switch it off) hides soundtracks, tools, free licences and other apps Steam reports without achievements. Both are remembered, and an exact AppID search still finds a hidden game |
| Open a game | Choose its card. The game's box shows its art, AppID and how many achievements are unlocked, with a progress bar, and the **Achievements**, **Stats** and **Schedule** tabs along its bottom edge (the arrow keys move between tabs) |
| Lock or unlock achievements | Tick them, or use **Lock**, **Invert** or **Unlock** (they apply to the achievements shown; the number says how many change), then **Commit changes**. It lists every change, shown or hidden by a filter, and sends them once you confirm |
| Show only some achievements | The **All**, **Locked** and **Unlocked** filter, or type in **Filter achievements** (matches names, API names and descriptions) |
| Group achievements by DLC | **By DLC** (shown for games whose achievements Steam splits into sets) lists the base game first, then each DLC under its own heading with its progress, as the Steam library does. The page remembers the choice. Achievements in DLC the bot doesn't own, and archived ones, are marked **can't unlock**: Steam refuses them, so they stay locked and schedules skip them |
| Edit statistics | **Stats** tab, tick the confirmation box, edit values, then **Commit changes** |
| Undo a commit | For 5 minutes after committing, **Revert** in the bottom bar lists what goes back, and asks first. Achievements you locked unlock again with today's date, not the first unlock date. Stats that only go up stay as they are, and so does anything that changed since. Restarting ASF or resetting the game ends it early; schedules and commands can't be reverted |
| Undo changes before committing | **Discard**. Leaving the game, refreshing, and closing the browser tab also ask before dropping them |
| Reset a game | **Reset…**: unprotected stats go back to their defaults, optionally also locking unprotected achievements |
| Reload from Steam | Refresh button (↻) |
| Schedule unlocks | **Schedule** tab (see [Scheduling Achievements](#scheduling-achievements)) |
| See all schedules | **Schedules** button at the top of the SAM page; the list beside its title picks all bots or one bot |
| Use the keyboard | **Ctrl+/** or **Keyboard shortcuts** at the bottom of the page lists the keys (see [Keyboard shortcuts](#keyboard-shortcuts)) |
| Use commands | Send `samhelp` to a bot or in ASF's console/Commands page |

#### Keyboard shortcuts

| Key | What it does |
|-----|--------------|
| **Ctrl+F** | Goes to the games search or the achievement filter; pressed again there, the browser's own Find opens |
| **Esc** | Clears the search or filter |
| **Enter** | Opens the selected game, or a typed AppID |
| **Space** | Ticks or unticks the selected achievement |
| **←** **→** | Move between the **Achievements**, **Stats** and **Schedule** tabs |
| **Ctrl+S** | Commits changes (asks first) |
| **Ctrl+/** | Lists the shortcuts |

On a Mac, use **Cmd** instead of **Ctrl**.

#### Commands

All commands but `samhelp` (**FamilySharing**) need **Master** access. Without `[bots]` the command acts on the bot that received it.

On ASF-ui's **Commands** page, matches show under the input as you type: commands, bots, games by AppID or name, and
the achievements the command can still change. **Tab** takes the first, a click takes any and **Esc** hides them. The
parameters show as a hint, and `help <command>` describes a command.

![ASF-ui's Commands page: a samunlock command being typed, with the game's locked achievements listed under it](docs/images/commands-autocomplete.png)

| Command | What it does |
|---------|--------------|
| `samhelp` | Lists the commands |
| `samlist [bots] <appID>` | Lists achievements: `[x]` unlocked, unlock time, `[protected]`, the DLC set they belong to, and whether Steam can't unlock them |
| `samunlock [bots] <appID> <apiName[,apiName...]\|all>` | Unlocks achievements (ones in DLC the bot doesn't own, and archived ones, are left locked) |
| `samlock [bots] <appID> <apiName[,apiName...]\|all>` | Locks achievements |
| `samschedule [bots]` | Shows the status of schedules: each bot's running schedule (and whether it's on hold), then its queue |

### Scheduling Achievements

Scheduling unlocks a game's achievements at the same pace as another player.

1. Open a game and select the **Schedule** tab.
2. Enter a Steam Community or Steam Hunters profile URL (`/id/...` or `/profiles/...`) and choose **Load player**. Custom URLs are resolved through Steam Community.
3. Review the timeline, which shows when each achievement would unlock, then choose **Save & start** (or **Save paused**). **Pause** and **Resume** control it afterwards; **More** holds **Replace schedule** and **Delete**.

![A game's Schedule tab with a player loaded: 10 achievements over about 10 hours, the skipped ones, and each unlock's wait, with a 30-hour gap shortened to a 10-minute break](docs/images/schedule-preview.png)

#### Timing

- The first achievement unlocks immediately. Later ones follow the source player's intervals, including time spent on skipped achievements.
- Achievements the bot already has, protected ones, ones in DLC the bot doesn't own, archived ones, and ones without a recorded unlock time are skipped. Simultaneous unlocks are ordered by achievement ID.
- **Shorten long breaks**: waits longer than a limit (6 hours unless changed) become a short one (10 minutes). Both are set in days, hours and minutes.
- **Speed**: all other waits can be sped up by a multiplier (1 = real time, up to 1000).
- Changing either updates a loaded player's timeline at once, which also says how long the player really took.
- **Single waits**: choose the pencil beside an achievement, before saving or while the schedule is paused or queued, to set its wait yourself (at least 5 seconds; the first may be 0). An edited wait replaces the break and speed settings, turns blue and shows the original. **Use automatic** puts one back, **Reset edited waits** all of them. Edits made before saving are kept when the settings change or the same player is loaded again. Time already waited still counts. Unlocked achievements and the order can't be edited.

#### Playing the game

**Play this game while the schedule runs** (on for new schedules, off for ones saved before it existed) has ASF play the game while its achievements unlock. It can be changed at any time.

1. The game goes to the front of the bot's farming queue (as `fqadd` does), so ASF farms its cards first, if it has any.
2. Once it has no cards left, ASF keeps playing it (as `play` does) until the schedule finishes.
3. When the schedule finishes, is paused or deleted, or stops at an error, the game is taken out of the farming queue again, unless you had put it there yourself, and ASF's normal farming resumes.

- The bot's other games wait meanwhile, as Steam only drops cards for the game being farmed. Other bots carry on.
- Schedules running at the same time on one bot are played together (up to 32 games), once their cards are farmed one after the other.
- If you have paused farming in ASF, the plugin leaves it paused and doesn't play. The page says so.
- When you start any game on the account yourself, ASF stops farming and playing, and the schedule goes **on hold**: its clock stops and nothing unlocks. About a minute after you quit (ASF's `MinFarmingDelayAfterBlock`) the game is farmed or played again, and the clock carries on with the time that was left. Steam has to report the game, so playing in its offline mode isn't noticed.
- Turn the box off for a schedule that should keep unlocking on time while you play, for example to play its game yourself.
- Farming paused in ASF doesn't hold a schedule: its achievements still unlock on time.

#### Running and resuming

A started schedule runs inside ASF until it is paused, deleted, completed, or stopped by a Steam error.

- Waiting time only counts while the schedule is running, its bot is online **and** it isn't on hold (see [Playing the game](#playing-the-game)). Time while ASF is closed or the bot is offline does not count, so there is no burst of catch-up unlocks.
- Schedules are saved after every unlock (and every 30 seconds while their time is counting) and resume automatically after ASF restarts.
- A Steam error stops the schedule and shows the error; **Resume** clears it.
- Before each unlock the bot's state is re-read; an achievement that is already unlocked is simply skipped.

#### Queue or run several at once

Each bot has a setting, **Run schedules** on its card on the **Schedules** page, for what happens when you start a schedule while it's already running one:

| Setting | Starting another schedule |
| :--- | :--- |
| **One at a time** (default) | Puts it in the bot's **queue**, so unlocks follow one game like a single player |
| **Several at once** | Runs it alongside the queue |
| **Ask each time** | Asks whether to **Queue it** or **Run alongside** |

![The Schedules page: Alpha farms a game's cards while its achievements unlock, with two games up next and when they start; Beta plays one game, and an error has stopped another; Gamma is offline, so its schedule waits](docs/images/schedules.png)

The page starts with the next unlock of any bot, then has a card per bot: what it's doing, its running, paused and stopped schedules, when the queued ones are likely to start, and the finished ones.

- The queue runs one schedule at a time. When it completes or is deleted, the first queued one starts by itself, and its first achievement unlocks right away.
- Schedules run **alongside** sit outside the queue: they don't hold it up, and finishing them doesn't move it on. So a bot can work through its queue while one or more other games run next to it.
- **Pausing** the running schedule, or a Steam error, holds the queue until it's resumed. **Pausing** a queued schedule takes it out of the queue.
- Queued games have **Run now** and, under **More**, **Run alongside** and **Take out of queue**; the **Schedules** page adds **Move up** and **Move down**. **Run alongside** starts it next to the queue; **Run now** takes the queue's place and puts the queue's running schedule back at the front, where it left off.
- On the **Schedules** page, **Move down** on the queue's running game swaps it, after asking: the first queued game runs and the other returns to number 1.
- Switching a bot to **Several at once** starts its whole queue alongside. Switching back to **One at a time** leaves running schedules running; only new starts are queued.
- Different bots always run side by side. The setting is kept in `schedules\bots.settings`.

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
├── LICENSES\Apache-2.0.txt # licence text for the ASF-ui parts
├── www\                    # the SAM page (index.html, app.js, style.css, theme.js, icons.js, tooltip.js, asf-ui-menu.js, commands.js)
├── schedules\              # one <bot>_<appID>.json per schedule (created on first start), and bots.settings
└── asf-ui\index.html       # ASF-ui's page plus the SAM menu script (regenerated every start)
```

If the plugin folder isn't writable, `schedules\` and `asf-ui\` are created in `%LOCALAPPDATA%\ASFSamPlugin\` instead.

## 🧩 Components

### 1. **SamPlugin** - Plugin entry and commands

- Registers a `UserStatsHandler` for every bot
- Handles `samhelp`, `samlist`, `samunlock`, `samlock` and `samschedule`
- Serves the `www\` folder at `/SAM`
- Starts the scheduler
- Lets ASF update the plugin from this repository's releases (`SamPlugin.Updates`), picking the zip built for the running ASF

### 2. **UserStatsHandler** - Steam stats

- Reads stats and schema with `ClientGetUserStats` (own account or another player)
- Writes achievement bits and stat values with `ClientStoreUserStats2`, using `crc_stats` from the read
- Remembers each commit made on the page for 5 minutes, in memory, so it can be reverted (`CommitHistory`)
- Refuses protected achievements and stats, values outside min/max, and decreases to increment-only stats
- Works out which DLC each bot owns from its licences and ASF's package database (`DlcOwnership`), so achievements Steam won't unlock are left alone
- Fetches the games list's achievement progress in batches, a few at a time (`LimitedParallel`)

### 3. **StatsSchema** - Schema parser

- Port of SAM's `LoadUserGameStatsSchema`: binary KeyValues, the same format as SAM's `UserGameStatsSchema_<appid>.bin`
- Achievements (bits of "bits" stats), integer/float stats, names, descriptions, icons, permissions
- Achievement sets (the schema's `groups`): the base game and each DLC, in Steam's order, and archived achievements

### 4. **SamController** - Web API

- `/Api/SAM/...` endpoints for bots, games, achievements, stats, revert, reset and schedules, protected by ASF's IPC password
- Times the Steam calls behind the games list and each game (`SteamTimings`), for the log and a `Server-Timing` header

### 5. **Scheduling** - Scheduler

- `ScheduleBuilder`: resolves profiles and builds the schedule with SAM's timing rules
- `ScheduleManager`: runs, saves and resumes schedules
- `GamePlayer`: plays the games of running schedules with ASF's farming queue, Play and Resume, and undoes it afterwards

### 6. **AsfUiMenu** and **www\** - Web interface

- `AsfUiMenu`: adds the SAM menu entry by serving a copy of ASF-ui's page with one extra script
- `www\`: the SAM page, styled with a copy of ASF-ui's CSS (see [docs/design.md](docs/design.md))

### 7. **tools\** - Build tooling

- `package.sh`: clean build, trim check, `dist\` folder and zip
- `retarget.py`: moves the plugin to another ASF release
- `check-trim.sh`, `TrimCheck`, `extract_bundle.py`: verify the plugin against ASF's trimmed release
- `screenshots\`: retakes the screenshots in `docs\images\` from demo data (see [Screenshots](#screenshots))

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

**Problem:** ASF answers `Unknown command!` to `samhelp`, `samlist` and the other commands.

**Solutions:**
1. **Check the ASF log at start** for `SamPlugin ... loaded`, or an `InitPlugins()` error.
2. **Keep only one copy** of `ASFSamPlugin.dll` in `plugins\`. If any plugin fails to load, ASF loads no plugins at all.

### "MissingMethodException" or "Unable to load one or more of the requested types"

**Problem:** The plugin fails to load, or a command fails with `MissingMethodException`.

**Solution:** The plugin was built for a different ASF version. ASF's Windows build is trimmed, so the plugin must match
the exact ASF release. Rebuild for your ASF version (see [Building](#%EF%B8%8F-building)); `tools/check-trim.sh <version> win-x64`
must print `OK`.

### The page looks old, or the footer shows a red version warning

**Problem:** New features are missing, or the footer says the page and the plugin DLL don't match.

**Solutions:**
1. **Copy the whole `ASFSamPlugin` folder again**, so the DLL and `www\` come from the same package.
2. **Restart ASF and press Ctrl+F5** to reload the page.

### Schedules are not saved

**Problem:** Schedules disappear after a restart, or the Schedule tab says scheduling is off.

**Solutions:**
1. **Make the plugin folder writable** for ASF.
2. **Check the footer or ASF log** for the folder in use; when the plugin folder isn't writable, schedules go to
   `%LOCALAPPDATA%\ASFSamPlugin\schedules`.

### "Steam refused the player's stats"

**Problem:** **Load player** fails for a schedule.

**Solution:** The player's profile or game details are private. Use a player with a public profile.

### No SAM entry in ASF-ui's menu

**Problem:** ASF-ui's side menu has no **SAM** entry.

**Solutions:**
1. **Check the ASF log** for `added a SAM link to ASF-ui's menu`.
2. **Reload ASF-ui with Ctrl+F5.**
3. **Open the page directly** at `http://localhost:1242/SAM/?standalone=1`.

### The games list or a game is slow to load

**Problem:** the games screen or a game's achievements take a long time to appear.

**Solutions:**
1. **Turn on ASF's `Debug` setting and check the ASF log** for `SamPlugin: timing` lines (they're written at Debug level). Each load of the games list or a game writes one, showing how long every Steam call took. Achievement progress is fetched in batches of 100 games, a few at a time: `batch` adds up every batch, `progress` is the time they took together.

   ```text
   SamPlugin: timing bot1 games list: owned 250 ms (734 games), batch 1960 ms over 8 calls (190 to 330 ms each), progress 560 ms (8 batches, up to 4 at a time), total 820 ms
   SamPlugin: timing app 440: stats 842 ms (schema 37.5 KB), parse 3 ms (52 achievements, 4 stats), total 846 ms
   ```

2. **Or open the browser's developer tools** (F12), then **Network**, select the `Games` request and open **Timing**: the same numbers are listed under *Server Timing*.

## 🔒 Security

- **IPC password:** The page and its API sit behind ASF's IPC password. The page reuses the password ASF-ui saved in the same browser and asks only if there is none or it is rejected.
- **Command access:** All commands but `samhelp` (**FamilySharing**) need **Master** access to the bot they act on, the same as ASF's own account-changing commands. Anyone else gets no answer.
- **Protected data:** Achievements and stats that only game servers may set are never changed.
- **No changes to ASF:** ASF's own files and configs are never modified; the menu entry is served from a copy of ASF-ui's page in the plugin folder.
- **Network use:** Steam (through the bot's connection), Steam's CDNs for images, Steam Community for schedule profiles, and Google Fonts for ASF-ui's font.
- **Leaderboard rules:** Automated or edited unlocks may violate Steam Hunters or other leaderboard rules, and can break game progress.

To report a vulnerability privately, see the [Security Policy](SECURITY.md).

### Automated Checks

- CI checks the JavaScript syntax, runs the tests, builds the plugin from clean, runs the trim check against ASF's `win-x64` release, checks the package holds exactly the expected files, and uploads it.
- CodeQL scans the C# code, the JavaScript and the GitHub Actions workflows on pushes, pull requests, and weekly. Alerts appear in the repository's Security tab; code scanning must be enabled for the repository, and CodeQL default setup disabled when using this advanced workflow.
- A weekly health check confirms the services the plugin uses (Steam Community, Steam Hunters, Steam's CDN, Google Fonts, ASF's releases) are reachable, and opens an issue when one fails. While that issue is open it checks daily, and closes it once they all answer.
- A daily check opens a pull request that moves `master` to ASF's newest stable release once the tests, build and trim check pass against it, or an issue if they don't, because ASF's plugin updater only installs a zip built for the exact ASF version running.
- Each push to `master` or `asf-v6` that changes the plugin with a new `<Version>` builds one release with a zip for each ASF version (both branches) and their SHA-256 checksums; a line of its own reading `[skip release]` in the commit message holds it (see [CONTRIBUTING.md](CONTRIBUTING.md#releases)).
- Dependabot keeps the GitHub Actions up to date.

## 🛠️ Building

```bash
git submodule update --init
tools/package.sh
```

`tools/package.sh` does a clean Release build, runs the trim check against ASF's `win-x64` release and writes `dist\ASFSamPlugin\` plus `dist\ASFSamPlugin-<version>-ASF-<ASF version>.zip`. The ASF submodule is pinned to the `7.0.1.10` tag (the `asf-v6` branch pins `6.3.11.7`); to target another ASF release, run `python3 tools/retarget.py <ASF version>`, which updates the submodule, the versions and the docs, then run the script again.

### Screenshots

`docs/images/dark/` holds the same pictures in dark mode, for the website. `THEMES=dark` or `THEMES=light` in front of the command below takes only one set.

The screenshots in `docs/images/` come from demo data, not a real account: ASF-ui from ASF's release, the SAM page
from `ASFSamPlugin/www/`, and made-up bots, games (one with DLC achievement sets), achievements and schedules served by
`tools/screenshots/demo_server.py`. Nothing talks to Steam. The script takes both the ones in this file and the
installation guide and the [Gallery](docs/GALLERY.md)'s (in `docs/images/gallery/`). After a change to the page,
retake them with:

```bash
python3 -m venv ~/.venvs/asf-sam-screenshots
~/.venvs/asf-sam-screenshots/bin/pip install playwright
~/.venvs/asf-sam-screenshots/bin/python -m playwright install chromium
PYTHON=~/.venvs/asf-sam-screenshots/bin/python tools/screenshots/take.sh
```

A virtual environment keeps Playwright out of the system Python, which recent Ubuntu releases refuse to install into.
If the browser won't start because of a missing library (such as `libasound.so.2`), install them with
`sudo ~/.venvs/asf-sam-screenshots/bin/python -m playwright install-deps chromium`. The ASF 6 screenshots come from
the `asf-v6` branch, which runs the same script against ASF 6.3.11.7.

## 📚 File Reference

| File | Purpose | Platform |
|------|---------|----------|
| `ASFSamPlugin/ASFSamPlugin.csproj` | Plugin project | .NET 11 |
| `ASFSamPlugin/SamPlugin.cs` | Plugin entry, commands, handler registration | .NET 11 |
| `ASFSamPlugin/SamPlugin.Updates.cs` | Plugin updates from this repository's releases | .NET 11 |
| `ASFSamPlugin/UserStatsHandler.cs` | Steam stats read/write | .NET 11 |
| `ASFSamPlugin/StatsSchema.cs` | Schema parser | .NET 11 |
| `ASFSamPlugin/Api/SamController.cs` | `/Api/SAM` endpoints | .NET 11 |
| `ASFSamPlugin/SteamTimings.cs` | Timings of the Steam calls behind a request | .NET 11 |
| `ASFSamPlugin/CommitHistory.cs` | The last commit to each game, and what reverting it does | .NET 11 |
| `ASFSamPlugin/DlcOwnership.cs` | Whether a bot owns a DLC, from its licences | .NET 11 |
| `ASFSamPlugin/LimitedParallel.cs` | Runs a few Steam requests at once, results in order | .NET 11 |
| `ASFSamPlugin/Scheduling/` | Schedule model, builder and runner | .NET 11 |
| `ASFSamPlugin/AsfUiMenu.cs` | SAM entry in ASF-ui's menu | .NET 11 |
| `ASFSamPlugin/PluginFiles.cs` | Where the plugin's files are, and writing them safely | .NET 11 |
| `ASFSamPlugin/www/` | The SAM page and ASF-ui integration scripts | Browser |
| `ASFSamPlugin.Tests/` | Tests for committing, reverting and resetting, with a stand-in for Steam, and for the command matches | .NET 11 |
| `ArchiSteamFarm/` | ASF source (submodule, tag 7.0.1.10) | .NET 11 |
| `Directory.Build.props` | Version and shared build settings | All |
| `Directory.Packages.props` | Package versions (from ASF) | All |
| `tools/package.sh` | Build, trim check and package | Linux / WSL |
| `tools/check-trim.sh` | Trim check against an ASF release | Linux / WSL |
| `tools/retarget.py` | Moves the plugin to another ASF release | Python 3 |
| `tools/TrimCheck/` | Reference checker | .NET 11 |
| `tools/extract_bundle.py` | Extracts ASF's single-file bundle | Python 3 |
| `tools/screenshots/` | Demo server and capture script for the documentation screenshots | Python 3 |
| `docs/INSTALLATION_GUIDE.md` | Installation, verification, updating and uninstallation | All |
| `docs/design.md` | ASF-ui classes and tokens the page relies on | All |
| `docs/GALLERY.md` | Screenshots of every part of the plugin, for showing it off | All |
| `docs/site/` | Text for the project's [website](https://hemiipatu.github.io/) | All |
| `docs/images/` | Screenshots used in this file, the installation guide and the gallery | All |
| `.github/ISSUE_TEMPLATE/config.yml` | Issue chooser settings and support links | All |
| `.github/ISSUE_TEMPLATE/bug_report.yml` | Form for reporting bugs | All |
| `.github/ISSUE_TEMPLATE/feature_request.yml` | Form for feature requests and build issues | All |
| `.github/pull_request_template.md` | Pull request checklist | All |
| `.github/workflows/ci.yml` | Tests, build, trim check, JavaScript check and package check | Linux |
| `.github/workflows/codeql.yml` | CodeQL security analysis (C#, JavaScript, Actions) | Linux |
| `.github/workflows/release.yml` | One release per build, with a zip for each ASF version | Linux |
| `.github/workflows/issue_triage.yml` | Labels and acknowledges new bug reports | All |
| `.github/workflows/source_health.yml` | Weekly check of the services ASF-SAM depends on; daily retarget to a new stable ASF release | All |
| `.github/dependabot.yml` | Weekly GitHub Actions updates | All |
| `dist/` | Package output (not in git) | All |
| `CONTRIBUTING.md` | Commit message, branch and release conventions | All |
| `SECURITY.md` | How to report a vulnerability privately | All |
| `.editorconfig` | Line endings, indentation and encoding for editors | All |
| `LICENSE.txt` | zlib License | All |
| `THIRD-PARTY-NOTICES.md` | Credits and licences for SAM, ASF-ui and Font Awesome | All |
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

To report issues or suggest improvements:

1. **Check existing issues:** [https://github.com/hemiipatu/ASF-SAM/issues](https://github.com/hemiipatu/ASF-SAM/issues)
2. **Submit a new issue:** [https://github.com/hemiipatu/ASF-SAM/issues/new/choose](https://github.com/hemiipatu/ASF-SAM/issues/new/choose)
3. **Provide details:**
   - Plugin version (SAM page footer), ASF version and build (`win-x64` or generic)
   - Where it happened (web page, scheduler, commands or ASF-ui menu) and the game's app ID
   - Full error message or the ASF log lines around it (with your `--cryptkey`, passwords and account names removed)
   - Steps to reproduce the issue

Commit messages follow [Conventional Commits](https://www.conventionalcommits.org/); see [CONTRIBUTING.md](CONTRIBUTING.md).

## 🔗 Related Resources

- [ArchiSteamFarm](https://github.com/JustArchiNET/ArchiSteamFarm)
- [ASF-ui](https://github.com/JustArchiNET/ASF-ui)
- [Steam Achievement Manager (hemiipatu fork)](https://github.com/hemiipatu/SteamAchievementManager)
- [SteamKit2](https://github.com/SteamRE/SteamKit)
- [Steam Hunters](https://steamhunters.com/)
- [Font Awesome Free license](https://fontawesome.com/license/free)

---

**Last Updated:** January 2027

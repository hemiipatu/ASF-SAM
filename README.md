# ASF-SAM

Proof-of-concept [ArchiSteamFarm](https://github.com/JustArchiNET/ArchiSteamFarm) plugin that brings
Steam Achievement Manager-style achievement control to ASF bots, talking to Steam over the bot's existing
CM connection (no Steam client needed).

## Commands (Master access)

| Command | What it does |
| --- | --- |
| `samlist [bots] <appID>` | Lists the game's achievements, unlocked state, unlock time and `[protected]` flag |
| `samunlock [bots] <appID> <apiName[,apiName...]\|all>` | Unlocks the given achievements |
| `samlock [bots] <appID> <apiName[,apiName...]\|all>` | Locks (clears) the given achievements |

Without `[bots]` the command acts on the bot that received it. Protected achievements
(`permission & 3 != 0`, same rule as SAM) are never changed.

## Web page

Open `http://<asf-host>:1242/SAM/` (ASF's IPC address). Pick a bot, search its games, open one, then tick
achievements on/off (All/Locked/Unlocked filter, Lock/Invert/Unlock shown) and press **Commit changes**.
The Stats tab edits integer/float stats after a confirmation tick. **Reset** puts unprotected stats back to
their defaults and can also lock all unprotected achievements. Protected entries are read-only.

**Schedule tab** (port of SAM's scheduler): paste another player's Steam Community or Steam Hunters profile URL,
load a preview, then save & start. Their unlock order and the gaps between their unlocks are replayed: the first
achievement unlocks right away, achievements the bot already has or that are protected are skipped. Gaps longer
than a threshold can be shortened to a fixed break, and other gaps sped up. Schedules run inside ASF, are saved
as JSON in `plugins/ASFSamPlugin/schedules/`, and resume after ASF restarts. Like SAM, waiting time only counts
while a schedule is running and its bot is online. A Steam error pauses the schedule. The **Schedules** button
lists every schedule; `samschedule [bots]` shows their status in chat.

If ASF has an IPC password, the page asks for it once and keeps it in that browser.

API (under ASF's IPC auth): `GET /Api/SAM/Bots`, `GET /Api/SAM/{bot}/Games`, `GET /Api/SAM/{bot}/Games/{appID}`,
`POST /Api/SAM/{bot}/Games/{appID}` with `{"Achievements": {"API_NAME": true}, "Stats": {"stat": 5}}`,
`POST /Api/SAM/{bot}/Games/{appID}/Reset` with `{"IncludeAchievements": false}`,
`GET /Api/SAM/Schedules`, `GET|POST|DELETE /Api/SAM/{bot}/Games/{appID}/Schedule`,
`POST .../Schedule/Preview`, `POST .../Schedule/Pause`, `POST .../Schedule/Resume`.

### ASF-ui menu link

ASF-ui has no plugin menu hook, so on every start the plugin copies ASF's own `www/index.html` with one extra
`<script src="/SAM/asf-ui-menu.js">` into `plugins/ASFSamPlugin/asf-ui/` (or `%LOCALAPPDATA%\ASFSamPlugin\asf-ui`)
and serves that copy at `/`. The script adds a **SAM** entry to the side menu. Only `index.html` is overridden,
and it is regenerated from the current ASF-ui each start, so ASF updates keep working. To remove the link,
delete the `asf-ui` folder... it is recreated on start, so remove the plugin to undo it permanently.

## How it works

- `UserStatsHandler` (a SteamKit2 `ClientMsgHandler`) sends `ClientGetUserStats` with
  `schema_local_version = -1` so Steam includes the schema, and waits for `ClientGetUserStatsResponse`
  by job id (falling back to game id).
- `StatsSchema` parses the binary KeyValues schema (same format as SAM's `UserGameStatsSchema_<appid>.bin`),
  ported from SAM.Game `Manager.LoadUserGameStatsSchema`.
- Achievements are bits inside "bits" stats; lock/unlock flips the bit and sends the block's new value with
  `ClientStoreUserStats2`, using `crc_stats` from the read, then checks `ClientStoreUserStatsResponse`.

## Build

Built against ASF 6.3.11.7 (submodule pinned to that tag, net10.0, SteamKit2 3.5.0). The .NET 11 SDK can build it. When updating ASF, check out the matching tag in the submodule and its TargetFramework.

```
git submodule update --init
dotnet build ASFSamPlugin/ASFSamPlugin.csproj -c Release
```

Output: `ASFSamPlugin/bin/Release/net10.0/ASFSamPlugin.dll`.

## Install

Copy `ASFSamPlugin.dll` **and the `www` folder** from the build output into `<ASF folder>/plugins/ASFSamPlugin/` and restart ASF.

## Trimmed ASF builds (win-x64 etc.)

ASF's OS-specific builds are trimmed: .NET methods that ASF itself doesn't use are removed, and a plugin that
calls one fails with `MissingMethodException`. The plugin avoids those methods, and `tools/check-trim.sh`
verifies it: it downloads the ASF release, extracts the single-file bundle (`tools/extract_bundle.py`) and runs
`tools/TrimCheck`, which checks every type and member the plugin references exists in those trimmed assemblies.

```
tools/check-trim.sh 6.3.11.7 win-x64
```

Run it after any code change or ASF update. It must print `OK`.

## Untested assumptions

- `schema_local_version = -1` makes Steam return the schema.
- Steam accepts `ClientStoreUserStats2` while the bot is not "in game" for that app. If it rejects writes,
  the bot may need to be playing the app (e.g. `play <bot> <appID>`) first.

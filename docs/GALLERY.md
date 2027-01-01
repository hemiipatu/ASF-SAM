# 🖼️ Gallery - ASF-SAM

Steam Achievement Manager for every ArchiSteamFarm bot: browse each bot's games, lock and unlock achievements, edit
stats, and replay another player's unlocks on a schedule, all from ASF's own web interface.

Every screenshot uses demo data: the bots, games, achievements and players are made up, and the game art is
generated. See [Screenshots](../README.md#screenshots) to retake them.

## 📋 Table of Contents

1. [Part of ASF-ui](#-part-of-asf-ui)
2. [Every Game at a Glance](#-every-game-at-a-glance)
3. [Achievements and Stats](#-achievements-and-stats)
4. [Unlocks on a Schedule](#️-unlocks-on-a-schedule)
5. [Commands](#️-commands)

---

## 🧩 Part of ASF-ui

### One menu entry away

SAM sits under **Control** in ASF-ui's side menu, and the trophy button on each bot card opens SAM for that bot.
There is nothing else to run or sign in to: it uses each bot's existing Steam connection and ASF's IPC password.

![ASF-ui's Bots page: SAM in the side menu under Control, and a trophy button on each bot card](images/asf-ui-integration.png)

### Looks like the rest of ASF

The page uses ASF-ui's own styles, icons and tooltips, and follows its theme colour and dark mode as you change them.

![SAM's games list in ASF-ui's dark mode](images/gallery/dark-games.png)

![A game's achievements in dark mode](images/gallery/dark-game.png)

![A game's achievements in ASF-ui's purple theme](images/gallery/theme-purple.png)

![The Schedules page in ASF-ui's orange theme with dark mode](images/gallery/theme-orange-dark.png)

### On your phone too

The games list, a game and the Schedules page all fit a phone's screen.

<p>
<img src="images/gallery/phone-games.png" alt="SAM's games list on a phone, two games per row" width="260">
<img src="images/gallery/phone-game.png" alt="A game on a phone: its art and progress bar beside each other, the Achievements, Stats and Schedule tabs, and Lock, Invert and Unlock sharing one line" width="260">
<img src="images/gallery/phone-schedules.png" alt="The Schedules page on a phone: a bot's card with its running schedule, its buttons and what's up next" width="260">
</p>

---

## 🎮 Every Game at a Glance

### Art, progress and search

Each bot's games with their art and achievement progress, and the whole library's added up beside the title. Search by name or AppID, sort by name or completion, and
hide the games you've finished. Soundtracks, tools and other apps Steam reports without achievements are hidden until
you switch **Hide no achievements** off; searching an exact AppID still finds them.

![SAM's games list: a ring with the library's overall progress, each game's art, achievement progress, search, sorting, Hide completed and Hide no achievements](images/games-list.png)

![Games sorted by completion, highest first, with the two completed games and the two without achievements hidden](images/gallery/sort-and-hide.png)

### Any app by its ID

A game that isn't in the list opens by its AppID.

![Typing an AppID that isn't in the list offers Open AppID](images/gallery/open-appid.png)

---

## 🏆 Achievements and Stats

### Tick, review, commit

Each game opens in one box: its art, how many achievements are unlocked with a progress bar, and the
**Achievements**, **Stats** and **Schedule** tabs along the bottom. Tick achievements, or use **Lock**, **Invert** and
**Unlock** on everything shown. Changed ones are outlined, and wait until **Commit changes** lists them, asks, and writes them in one go;
**Discard** throws them away.

![A game's achievements: the game's art and progress bar, the Achievements, Stats and Schedule tabs, two locked ones ticked and outlined, and Commit changes with 2 pending changes](images/game-achievements.png)

### Find the one you want

Filter by locked or unlocked, or type part of a name, API name or description.

![Typing clock in Filter achievements shows Wind It Up and Clockmaker, and the counts on Lock, Invert and Unlock follow the filter](images/gallery/achievement-filter.png)

![Commit changes lists each change, a locked or unlocked achievement or a stat's old and new value, before anything is sent](images/gallery/commit-check.png)

![After Commit changes, a toast confirms Changes saved, and the bottom bar offers Revert with the time left](images/gallery/commit.png)

### Changed your mind?

For 5 minutes after a commit, **Revert** puts it back. It lists what goes back and what has to stay, and asks first.

![Revert lists the committed changes that go back, before anything is sent](images/gallery/revert.png)

### Grouped by DLC, like the Steam library

For games whose achievements Steam splits into sets, **By DLC** lists the base game first, then each DLC under its own
heading with its progress. Achievements in DLC the bot doesn't own are marked **can't unlock** and left alone, because
Steam would refuse them.

![By DLC: the Northern Routes DLC with 0 of 6 unlocked, then Aurora Express marked DLC not owned, its achievements greyed out and marked can't unlock](images/gallery/dlc-groups.png)

### Stats, with care

Stats can be edited once you confirm you understand the risk. Each shows its type and limits, increment-only stats
can't go down, and protected ones can't be changed.

![The Stats tab: the confirmation ticked, Hidden cogs found changed to 50, and a protected stat greyed out](images/gallery/stats.png)

### Start a game over

**Reset** puts every unprotected stat back to its default, and can lock every unprotected achievement too.

![The Reset dialog: unprotected stats go back to their defaults, with an option to also lock all unprotected achievements](images/gallery/reset.png)

---

## ⏱️ Unlocks on a Schedule

### Copy a real player's pace

Load any Steam Community or Steam Hunters profile, and SAM builds a schedule from that player's unlock times. Long
breaks can be shortened and everything else sped up, and the timeline shows when each achievement would unlock.

![A game's Schedule tab with a player loaded: 10 achievements over about 10 hours, the skipped ones, and each unlock's wait, with a 30-hour gap shortened to a 10-minute break](images/schedule-preview.png)

### Runs inside ASF

A started schedule keeps running inside ASF, through restarts, and only counts time while its bot is online. ASF farms the
game's cards first, then keeps playing it until the schedule finishes. Start a game yourself and the schedule goes on hold
until you quit.

![A running schedule on its game's Schedule tab: 3 of 6 unlocked, the next in 2h 14m, its cards being farmed meanwhile, and the times of the others](images/gallery/running-schedule.png)

### Change a single wait

Set one achievement's wait yourself, in the preview before saving or on a paused schedule. The panel shows when the whole schedule would then be done.

![A paused schedule with the panel for one wait open: hours, minutes and seconds in one box, common waits, Use automatic and Save](images/gallery/edit-wait.png)

### One game at a time, or several

Each bot queues its schedules so it plays one game at a time, like a person would, or runs several at once.

![The Schedules page: Alpha farms a game's cards while its achievements unlock, with two games up next and when they start; Beta plays one game, and an error has stopped another; Gamma is offline, so its schedule waits](images/schedules.png)

![Ask each time: starting a schedule while the bot's queue is busy asks whether to queue it or run it alongside](images/gallery/ask-each-time.png)

---

## ⌨️ Commands

### From chat, the console or ASF-ui

`samlist`, `samunlock`, `samlock` and `samschedule` work wherever ASF takes commands. On ASF-ui's **Commands** page
matching bots, games and achievements show as you type, **Tab** takes the first, and `help <command>` describes each one.

![ASF-ui's Commands page: a samunlock command being typed, with the game's locked achievements listed under it](images/commands-autocomplete.png)

![samschedule lists each bot's schedules and samlist lists a game's achievements with their unlock times](images/gallery/commands.png)

---

**Last Updated:** January 2027

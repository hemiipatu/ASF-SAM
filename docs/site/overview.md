---
title: Steam achievements for your ASF bots
description: An ArchiSteamFarm plugin to lock, unlock and schedule Steam achievements for your bots, from a page inside ASF.
---

ASF-SAM is a plugin for ArchiSteamFarm. It adds a **SAM** page to ASF's web interface, where you can change any bot's achievements and statistics, or unlock them over time.

**[Install the plugin](../INSTALLATION_GUIDE.md)** [See more screenshots](../GALLERY.md)

![SAM's games list inside ASF: each game's art and achievement progress, with search, sorting and filters](../images/games-list.png "A bot's games, with how far along each one is")

<!-- columns -->

### Nothing else to run

It uses the Steam connection each bot already has, so you don't need the Steam app. ASF can keep the plugin up to date for you.

### Check before you commit

Tick what you want to change. SAM lists every change and asks before it sends anything to Steam. For five minutes afterwards, **Revert** puts most changes back.

### Unlock at a real player's pace

Choose a player, and a schedule unlocks the same achievements with the same gaps. ASF can play the game meanwhile. [How schedules work](../../README.md#scheduling-achievements)

### Works from chat too

Commands such as `samlist` and `samunlock` work in Steam chat and on ASF's Commands page. [See the commands](../../README.md#commands)

<!-- /columns -->

![A game's Schedule tab: ten achievements with the wait before each, and a long gap shortened to a break](../images/schedule-preview.png "A schedule, before it starts")

## Before you use it

Changing achievements and statistics can affect your progress in a game, and may break a game's or leaderboard's rules. Use it only on accounts you own.

Each version of the plugin is built for one version of ASF. [Find the version you need](../../README.md#which-version-do-i-need)

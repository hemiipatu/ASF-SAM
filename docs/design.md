# SAM page design: ASF-ui reference

The SAM page (`ASFSamPlugin/www`) is styled as an ASF-ui page. It was built against the ASF-ui bundled with
**ASF 7.0.0.11** and unchanged in 7.0.0.12 (`www/scripts/main.519d66c.bundle.js`; its colour tokens and the component rules copied here are unchanged from ASF 6.3.11.7). ASF-ui ships its CSS inside its JavaScript bundle,
so there is no stylesheet to link. Instead, `style.css` part 1 holds a verbatim copy of the ASF-ui rules
listed below, and `icons.js` holds the Font Awesome icons ASF-ui bundles. After an ASF update, compare these
with the new bundle (`grep -o '\.container{[^}]*}' main.*.bundle.js` etc.).

## Tokens (CSS custom properties)

| Token | Light (`:root`) | Dark (`.app--dark-mode`) |
| --- | --- | --- |
| `--color-background` | `#ecf0f5` | `#111` |
| `--color-background-light` | `#fff` | `#222` |
| `--color-text` | `#fff` | `#e0e0e0` |
| `--color-text-dark` | `#111113` | `#94999b` |
| `--color-border` | `rgb(75%,75%,75%)` | `rgba(0,0,0,.5)` |
| `--color-button-default` | `#222d32` | `#4f5454` |
| `--color-button-cancel(-active)` | `#a92616` / lighter | same (red theme: orange) |
| `--color-navigation` | `#222d32` | same |
| `--color-text-info` | `#ff7300` | `#ffa500` |

Theme accents come from `.theme-<blue|red|teal|purple|green|orange>` setting `--color-theme`,
`--color-theme-dark` and `--color-theme-light`. Status colours: online `#57cbde`, farming `#90ba3c`,
offline `#898989`.

## Components copied

- Layout: `.main-container`, `.container` (3px `--color-theme` top border, `--color-background-light`, 1em
  padding, 3px radius, `0 1px 1px rgba(0,0,0,.1)` shadow), `.title`, `.subtitle`.
- Buttons: `.button`, `.button--confirm`, `.button--cancel`, `.button--link`, `.button-group`. ASF-ui has no tab component: SAM's game tabs (`.sam-tabs`, `.tab`) are
  text buttons along the bottom of the game's box, the open one underlined in `--color-theme`.
- Forms: `.form-item`, `.form-item__label`, `.form-item__input`, `.form-item__description`,
  `.form-item__error`, `.form-item__confirmation`, `.form-item__buttons`.
- Typography: `html { font-family: "Source Sans Pro", ...; font-size: 16px }`, loaded from Google Fonts
  exactly like ASF-ui's `index.html`.
- Breakpoints: `max-width: 530px` and `400px`, as in ASF-ui.
- Icons: Font Awesome 6 Free solid paths taken from the bundle (`chevron-left`, `clock`, `rotate-right`,
  `rotate-left`, `circle-check`, `gamepad`, `lock`, `key`, `play`, `pause`, `plus`, ...).

## Theme and integration hooks SAM relies on

- ASF-ui's root element `.app` carries `theme-<name>` and `app--dark-mode`; embedded SAM copies those classes
  to its own `<html>` and watches them for changes. `theme.js` does this in `<head>`, before the first paint.
- ASF-ui's colour tokens switch to dark on `.app`, not on `:root`, so `asf-ui-menu.js` copies `.app`'s
  `--color-background` and `color-scheme` onto its frame wrapper (which sits on `<body>`). It keeps the frame
  hidden until the SAM page fires `sam-ready` on it (or the frame loads), so opening SAM doesn't flash white.
- Leaving the SAM view hides the frame instead of removing it, so coming back is instant. The page exposes
  `window.samEmbed` (`hidden()`, `shown()`, `openBot(name)`): `asf-ui-menu.js` calls it to pause and resume the
  schedule polling and to switch bot in place from a bot card. The frame is only removed (and reloaded next time)
  if ASF-ui's `.app .content` disappears, or reloaded if `openBot` can't switch (the bot isn't connected).
- Nothing polls in a hidden browser tab. The page stops the schedule countdown and its 5 s poll on `visibilitychange`, as
  `hidden()` does, and reloads the schedule once the tab shows again (unless ASF-ui is hiding SAM). `asf-ui-menu.js` runs
  on every ASF-ui page, so its URL check (250 ms) and layout check (1 s) skip while the tab is hidden and run once on
  return. When the countdown reaches 0 the page asks for the unlock's result once, 2.5 s later, not once per second.
- `ScheduleManager` writes a file only when its text differs from what it last wrote there, so the 30 s checkpoint doesn't
  rewrite and flush schedules that haven't changed (a schedule whose bot is offline, for example). Deleting a schedule or
  a failed write forgets the file's last text, so the next save writes again.
- Schedule queues: `AchievementSchedule.QueueOrder` (0 = not queued) orders each bot's queue. `ScheduleManager` starts or
  queues on Save & start and Resume, advances the queue when the running schedule completes or is deleted (under
  `Sync`, in the same step), and holds it while the running schedule is paused or stopped by an error. Run now and
  Move up/down renumber the queue 1, 2, 3...; the API's `QueuePosition` is the 1-based place. Move up from place 1
  hands over to Run now, and Move down on the lane's running schedule runs the first queued one the same way.
- Edited waits: `ScheduledAchievement.EditedWaitTicks` (null = automatic, as in files from before it) wins over the break and
  speed settings in `EffectiveWaitTicks`; `WaitTicks` stays the source's exact gap. `ScheduleManager.SetWait`
  (`POST .../Schedule/Wait`) refuses a running schedule, one whose unlock is still on its way to Steam, and unlocked entries.
  `ElapsedTicks` is kept, so time already waited counts towards the new wait.
- Playing the game: `GamePlayer` takes one step per bot every second. It only uses ASF's public parts: the commands `fqadd` and
  `fqrm`, `Actions.Play` and `Actions.Resume`. ASF rebuilds its list of games to farm at times, so a game counts as farmed
  only once it has been missing for 30 s, and `OnBotFarmingStarted`/`Finished` say when the list can be trusted. After a
  reconnect or a freed account ASF sends its own idle games, so ours are sent 10 s later and once more after 90 s.
  `InFarmingQueue` is kept in the schedule's file, as ASF keeps its queue over restarts too; the pause isn't, as ASF
  doesn't keep that either. A pause the user makes while a schedule's game is being played can't be told from ours, so it
  is lifted when the schedule ends.
- On hold: `GamePlayer.Holds` stops a schedule's clock in `TickCore` while Steam reports the account in use, and until the
  game is farmed or played again (states `in-use` and `resuming`), so nothing unlocks in the minute ASF waits. Only for
  schedules that play their game. It isn't saved: after a restart Steam says again whether the account is in use.
- The Schedule tab and page: `headline(view)` is the one line that counts down, `timelineRows` draws every timeline. Clock
  times show only while the clock runs; otherwise the waits do. `settingsChanged` works out a loaded player's waits as
  `AutomaticWaitTicks` does, so change both together. The Schedules page refreshes every 5 s, but not while one of its
  menus or lists is in use.
- Unlock times: `ScheduledAchievement.UnlockedUtc`, null in files from before it.
- Waits edited in the preview live on the page (`schedule.preview`) until saving or loading the player again sends them as
  `Waits`. The server builds the schedule afresh both times, then sets them with `ApplyEditedWaits`: same limits, and entries
  that dropped out since are skipped. They are only sent for the player they were made for.
- The page edits them in `#wait-dialog` (`waitEditor`), a modal dialog placed by the row, or along the bottom on phones. The
  top layer keeps it clear of the rows' `contain: paint`. The list can be redrawn under it, so it finds its row by ID.
- Each bot's schedule mode (`queue`, the default; `parallel`; `ask`) is stored in ASF in `schedules/bots.settings`
  (not `.json`, so the schedule loader skips it) and sent as `ScheduleMode` in the bots list. Starts and resumes take
  an optional `Alongside`; with `ask` the page shows the Queue it / Run alongside dialog only when the bot is running
  another schedule, and sends nothing (so the server queues) if it can't check.
- The queue is a lane: `AchievementSchedule.Alongside` marks schedules started alongside (Run alongside, Several at
  once). Only running schedules without it (`IsInLane`) hold the queue, and only completing or deleting one of them
  (`Complete()`, `Delete()`) moves it on; Run now swaps only the lane. Files from before load as in the lane.
- The Schedules page's **Show** (`sam-schedules-show` in `localStorage`: empty for all bots, or a bot's name) asks for
  `Schedules?bot=<name>`, so a long list isn't loaded for one bot.
- Each bot's last games list is saved in `localStorage` as `sam-games:<bot>` and shown at once on the next visit,
  while a fresh one loads.
- The library's progress in the title box (`renderOverall`) is worked out from the same list: every game with `Total` above
  0 and a known `Unlocked`, whatever the filters hide. The ring is an SVG circle with `pathLength="100"`, so its dash is the
  percentage.
- Game art (grid cards, the game page's logo, schedule rows) sits on a tile with the game's initial, which shows at
  once; the art fades in over it when it loads (no fade if it came from the cache). Games whose art failed are saved
  in `localStorage` as `sam-art-missing` (AppID → time), so their tile shows without asking Steam again. They are
  re-checked after 60 s within a visit and after a day on later visits, and dropped after 30 days without a re-check.
- Achievement icons use the same tile (`artTile`, `showArt`, `loadArt`), with the achievement's initial: the colour
  icon when unlocked, the grey one when locked, falling back to the colour icon greyed by CSS. Failed icons are saved
  as `sam-icon-missing` (icon address → time) with the same timings. Ticking swaps the picture without going back to
  the letter: the old icon stays until the new one loads, then the new one fades up from it.
- Opening a game or the schedules overview adds a browser history entry (`history.state.sam`), so Back (the mouse's
  back button, Alt+Left, or the page's back button) returns through SAM's views before leaving SAM. Inside ASF-ui
  these are the frame's entries, under ASF-ui's own `#sam` entry, so ASF-ui's router never sees them. The game's
  tab is kept in its entry rather than getting one of its own. A reload starts on the games list.
- Opening SAM pushes `#sam` and then fires a `popstate`, so ASF-ui's router (Vue Router, history mode) knows the URL.
  Picking another ASF-ui page then is a navigation for the router, with an entry of its own, and SAM only hides; it
  never rewrites the current entry. The frame's entries share the top page's URL, so replacing it would drop `#sam`
  from all of them and Back could no longer return to SAM.
- Resting the pointer on a game card (150 ms), focusing it or pressing it prefetches that game's achievements. At most
  one prefetch runs at a time, and the last 5 results are kept for 60 s and used once, when the game opens.
- Motion: grid changes (hide completed, hide no achievements, sorting) slide cards with FLIP; a new view or clicked tab fades and slides in
  over 200 ms (deeper from the right, back from the left) while the old one goes at once. Nothing animates under
  `prefers-reduced-motion`.
- **Commit changes** and Ctrl+S open `#commit-dialog` (`confirmCommit`), which lists `achChanges` and `statChanges`; only
  its confirm button calls `commit()`. `beforeunload` asks while anything is pending, except between a successful commit
  and the reload that clears it (`state.committed`). Leaving SAM for another ASF-ui page doesn't ask: the frame is kept.
- **Revert** (`#revert`, `confirmRevert`) shows while the game's details carry a `Revert`: the last commit, what each
  change would do now, and the seconds left. The plugin decides all of it and enforces the 5 minutes; the page only
  counts down. The commit's ID goes back with the request, so a tab left open can't revert a commit it never showed.
- Keyboard shortcuts are one `keydown` listener on the page, off while a dialog is open. The page takes focus when it opens
  or is shown again, as keys pressed in ASF-ui itself never reach the frame.
- Saved settings in `localStorage` (JSON encoded): `asf-ui:layout:theme`, `asf-ui:layout:dark-mode`,
  `asf-ui:ipc-password`.
- Side menu: `.side-navigation .navigation-category .navigation-link` with `.navigation-link__icon svg` and
  `.navigation-link__name`; active state `.navigation-link--active`.
- Groups in the side menu: `.navigation-category` with `.navigation-category__title`; the statistics are
  `.navigation-category--pull-bottom`, and the icon-only menu is `.app--small-navigation`. The block at the end of
  `asf-ui-menu.js` keeps one group open at a time. ASF-Freebies carries the same block, so change both together.
- Commands page: `main.commands` holds the Vue component with `command` and `asfCommands`. `commands.js` watches
  `command`, adds its list of matches at the end of `.terminal`, and takes **Tab** before ASF-ui does while it shows.
- UI Config: `select#defaultView` in a `.form-item`, saved with `.button--confirm`. ASF-ui resets a default page it doesn't
  know to Bots, so a plugin page is kept in `asf-plugin-menu` (`localStorage`) and opened over ASF-ui's own default page.
- Content area: `.app > .content` (grid with areas `main` and `footer`), pages render as `.content > main`.
- Bot cards: `.bot` with `.bot__actions`, `.bot__action`, `img.bot__avatar[alt=<bot name>]`,
  `.bot__status-property--name`.
- Notifications: ASF-ui uses vue-snotify; SAM imitates it with `.sam-toast` (dark box, coloured left edge).

If any selector stops matching, `asf-ui-menu.js` leaves ASF-ui untouched and the SAM page still works on
its own copy of the styles.

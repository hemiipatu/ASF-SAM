# Third-Party Notices

ASF-SAM is licensed under the zlib License (see [LICENSE.txt](LICENSE.txt)). It contains code, styles and icons
derived from the third-party works below, each under its own license. These notices are also shipped inside the
plugin package (`plugins/ASFSamPlugin/`).

---

## 1. Steam Achievement Manager

- **Project:** Steam Achievement Manager by Rick (gibbed), https://github.com/gibbed/SteamAchievementManager,
  and the fork by hemiipatu, https://github.com/hemiipatu/SteamAchievementManager
- **License:** zlib License
- **Used in this project (ported to C# for ArchiSteamFarm and modified):**
  - `ASFSamPlugin/StatsSchema.cs`: stats schema parsing, ported from `SAM.Game/Manager.cs`
    (`LoadUserGameStatsSchema`), including the protected-permission rule (`permission & 3`)
  - `ASFSamPlugin/Scheduling/Schedule.cs` and `ASFSamPlugin/Scheduling/ScheduleBuilder.cs`: schedule model,
    timing rules, profile resolving and eligibility rules, ported from `SAM.Game/ScheduleTiming.cs` and
    `SAM.Game/ScheduleDialog.cs`
- **Modifications:** rewritten to run inside an ASF plugin over the bot's Steam connection instead of the Steam client
  API, with server-side persistence; these are altered versions and not the original software.

```
Copyright (c) 2024 Rick (rick 'at' gibbed 'dot' us)

This software is provided 'as-is', without any express or implied
warranty. In no event will the authors be held liable for any damages
arising from the use of this software.

Permission is granted to anyone to use this software for any purpose,
including commercial applications, and to alter it and redistribute it
freely, subject to the following restrictions:

1. The origin of this software must not be misrepresented; you must not
   claim that you wrote the original software. If you use this software
   in a product, an acknowledgment in the product documentation would
   be appreciated but is not required.

2. Altered source versions must be plainly marked as such, and must not
   be misrepresented as being the original software.

3. This notice may not be removed or altered from any source
   distribution.
```

---

## 2. ASF-ui

- **Project:** ASF-ui, the web interface of ArchiSteamFarm, by JustArchiNET and contributors,
  https://github.com/JustArchiNET/ASF-ui (the build bundled with ArchiSteamFarm 6.3.11.7)
- **License:** Apache License 2.0, full text in [LICENSES/Apache-2.0.txt](LICENSES/Apache-2.0.txt)
- **NOTICE file:** ASF-ui does not ship a NOTICE file, so there is no NOTICE text to reproduce.
- **Used in this project (copied and modified):**
  - `ASFSamPlugin/www/style.css`, part 1: ASF-ui's design tokens (CSS custom properties for colours, the six theme
    classes and dark mode), and its `.main-container`, `.container`, `.title`, `.subtitle`, `.button` family,
    `.button-group`, `.form-item` family and breakpoints, copied from ASF-ui's compiled stylesheet with values
    unchanged; adapted for a standalone page
  - `ASFSamPlugin/www/style.css`, tooltip section: ASF-ui's v-tooltip rules (`.tooltip`, `.tooltip-arrow`,
    `.tooltip-inner`, `x-placement`)
  - `ASFSamPlugin/www/tooltip.js`: renders the same tooltip markup as ASF-ui (new code, ASF-ui's markup and
    behaviour as the reference)
  - `docs/design.md` lists every ASF-ui class and token the page relies on
- **Modifications:** rules were extracted from ASF-ui's compiled bundle, reformatted, and extended with SAM's own
  layout rules (part 2 of `style.css`), which are original to this project.

---

## 3. Font Awesome Free

- **Project:** Font Awesome Free 6.7.2 by Fonticons, Inc., https://fontawesome.com
- **License:** icons under Creative Commons Attribution 4.0 International (CC BY 4.0),
  https://creativecommons.org/licenses/by/4.0/ ; see https://fontawesome.com/license/free
- **Used in this project:** `ASFSamPlugin/www/icons.js` contains the SVG path data of these solid icons, taken from
  the copy bundled in ASF-ui: `angle-down`, `ban`, `chevron-left`, `circle-check`, `circle-xmark`, `clock`, `eye`,
  `eye-slash`, `gamepad`, `hourglass-half`, `key`, `lock`, `pause`, `pen-to-square`, `play`, `plus`, `rotate-left`, `rotate-right`, `spinner`,
  `square`, `trash`, `users`, `xmark`. `ASFSamPlugin/www/asf-ui-menu.js` and `icons.js` contain the `trophy` icon path
  (Font Awesome 5 Free, solid).
- **Modifications:** none to the icon shapes; they are embedded as inline SVG. `angle-down` is also shown rotated
  by CSS as an up arrow.
- **Not used:** no Font Awesome fonts (SIL OFL 1.1) or code (MIT) are included.

> Icons: Font Awesome Free by Fonticons, Inc. (https://fontawesome.com), licensed under CC BY 4.0.

---

## 4. Source Sans Pro

The SAM page asks the browser to load the Source Sans Pro font from Google Fonts, exactly like ASF-ui does. No font
files are included in this project or its package. (Source Sans Pro is by Adobe, licensed under the SIL Open Font
License 1.1.)

---

## 5. Built against, not redistributed

The plugin is compiled against these libraries, which ArchiSteamFarm already ships. Their code is **not** included
in this project's package:

- **ArchiSteamFarm** by JustArchiNET (Łukasz "JustArchi" Domeradzki), Apache License 2.0,
  https://github.com/JustArchiNET/ArchiSteamFarm (a git submodule here, used only for building)
- **SteamKit2** by SteamRE, GNU Lesser General Public License 2.1, https://github.com/SteamRE/SteamKit

# 📘 Installation Guide - ASF-SAM

A step-by-step guide to install, verify, update and troubleshoot the ASF-SAM plugin for ArchiSteamFarm.

## 📋 Table of Contents

1. [Requirements](#️-requirements)
2. [Installation](#-installation)
3. [Building from Source](#️-building-from-source)
4. [Verification Steps](#-verification-steps)
5. [Updating](#-updating)
6. [Troubleshooting](#-troubleshooting)
7. [Uninstallation](#️-uninstallation)
8. [Security Notes](#-security-notes)
9. [Support and Related Resources](#-support-and-related-resources)

---

## ⚙️ Requirements

### Prerequisites Checklist

- [ ] **ArchiSteamFarm 7.0.1.10**: the Windows build (`ASF-win-x64`) or the generic build. The plugin must match this exact version (ASF 6.3.11.7 needs ASF-SAM 6.x)
- [ ] **ASF's IPC enabled** (on by default, port `1242`) to use the web page
- [ ] **An IPC password** (optional): if one is set, the SAM page uses the one ASF-ui already saved in your browser
- [ ] **At least one bot** logged in to Steam that owns the games you want to change
- [ ] **A writable `plugins` folder** in ASF (otherwise schedules and the menu link go to `%LOCALAPPDATA%\ASFSamPlugin`)
- [ ] **A modern browser** (Chrome, Edge or Firefox)

### What Gets Installed

This installation will:
- ✅ Add the plugin `ASFSamPlugin.dll` and its web page (`www\`) to ASF's `plugins` folder
- ✅ Add chat/console commands: `samhelp`, `samlist`, `samunlock`, `samlock`, `samschedule`
- ✅ Add a **SAM** page at `http://<asf-host>:1242/SAM/` and a **SAM** entry in ASF-ui's side menu
- ✅ Add a trophy button to each bot card on ASF-ui's Bots page
- ✅ **NOT** modify ASF's own files or configs: the menu entry is served from a copy of ASF-ui's page inside the plugin folder
- ✅ **NOT** change any achievement or stat until you commit a change or start a schedule

---

## 🚀 Installation

### Step 1: Get the Plugin Package

Use a release zip (`ASFSamPlugin-<version>-ASF-<ASF version>.zip`, built for that ASF version) or build it yourself (see [Building from Source](#️-building-from-source)).
The zip holds the plugin's files at its root (`dist\ASFSamPlugin\` holds the same files):

```
ASFSamPlugin-<version>-ASF-<ASF version>.zip
├── ASFSamPlugin.dll
├── LICENSE.txt
├── THIRD-PARTY-NOTICES.md
├── LICENSES\Apache-2.0.txt
└── www\
```

### Step 2: Stop ASF

Close ASF's window, or use the `exit` command.

### Step 3: Extract the Plugin

Extract the zip into a new `ASFSamPlugin` folder in ASF's `plugins` folder (or copy the whole `dist\ASFSamPlugin` folder
there), for example:

```
C:\ASF\plugins\ASFSamPlugin\
```

> ⚠️ Copy **from** the package **to** ASF, and copy the DLL and `www\` from the same package. Keep only one copy of
> `ASFSamPlugin.dll` in `plugins\`: if any plugin fails to load, ASF loads no plugins at all.

### Step 4: Start ASF

Start ASF as usual, for example:

```powershell
.\ArchiSteamFarm.exe
```

### Step 5: Open SAM

1. Open ASF's web interface: `http://localhost:1242/`
2. Press **Ctrl+F5** once so the browser loads the new page
3. Choose **SAM** in the side menu (or the trophy button on a bot card)

![ASF-ui's Bots page: SAM in the side menu under Control, and a trophy button on each bot card](images/asf-ui-integration.png)

---

## 🛠️ Building from Source

### Requirements

- **.NET SDK 11**, on Windows, Linux or WSL
- **git**, **python3** and **curl**
- **ICU** on Linux/WSL, for example on Ubuntu 26.04:
  ```bash
  sudo apt install libicu78
  ```

### Build the Package

```bash
git clone --recurse-submodules <repository> ASF-SAM
cd ASF-SAM
tools/package.sh
```

`tools/package.sh` does a clean Release build, checks the plugin against ASF's trimmed `win-x64` release, and writes:

- `dist/ASFSamPlugin/` (the folder to copy into ASF)
- `dist/ASFSamPlugin-<version>-ASF-<ASF version>.zip`

The output must end with `OK: every referenced type and member exists.`

---

## ✅ Verification Steps

### Check 1: Plugin Loaded

ASF's log at start shows:

```
SamPlugin 7.1.0.27 loaded. Commands: samhelp, samlist, samunlock, samlock, samschedule. Web page: /SAM
SamPlugin: schedules are stored in ...\plugins\ASFSamPlugin\schedules
SamPlugin: added a SAM link to ASF-ui's menu (...\plugins\ASFSamPlugin\asf-ui\index.html).
```

### Check 2: Commands

Send `samhelp` to a bot, or enter it on ASF-ui's **Commands** page. It lists the commands.

### Check 3: Menu Entry and Page

**SAM** appears under **Control** in ASF-ui's side menu, and each bot card has a trophy button (see the screenshot
in [Step 5](#step-5-open-sam)). Either opens SAM inside ASF-ui.

### Check 4: Version

The footer of the SAM page shows `SAM for ASF <version>` and where schedules are stored. A red warning means the
DLL and `www\` come from different packages (see [Troubleshooting](#-troubleshooting)).

### Check 5: Live Test

Open a game, run `samlist <bot> <appID>` or tick one achievement, choose **Commit changes**, and check the result on
the bot's Steam profile.

---

## 🔄 Updating

### Plugin Updates

ASF updates the plugin from the [GitHub releases](https://github.com/hemiipatu/ASF-SAM/releases), then restarts.
Your `schedules\` folder is kept.

- **Automatically**, together with ASF's own update checks: ASF only updates custom plugins that are listed. In
  ASF-ui, open **ASF Config**, add `ASFSamPlugin` to **PluginsUpdateList** in the **Plugins** section (leave
  **PluginsUpdateMode** on **Whitelist**) and save. Or add it to `config\ASF.json`:
  ```json
  "PluginsUpdateList": ["ASFSamPlugin"]
  ```
  ASF restarts by itself when its config changes (unless `AutoRestart` is off, when it exits and you start it again).
- **On demand**, with the ASF command (on ASF-ui's **Commands** page, ASF's console, or `!updateplugins ...` in a bot
  chat; add `!` to the channel, `stable!`, to reinstall the current version):
  ```
  updateplugins stable ASFSamPlugin
  ```

After an update, press **Ctrl+F5** in the browser and check the version in the SAM page footer.

To update by hand instead:

1. Stop ASF
2. Extract the new zip over `plugins\ASFSamPlugin\`, replacing the files
3. **Keep** the `schedules\` folder (the zip doesn't contain it, so extracting over the old copy keeps it)
4. Start ASF again

> ⚠️ **Coming from 0.7.x or 0.8.0.0:** those versions look only for a zip named after the release number, so
> `updateplugins` finds nothing. Update by hand once with the zip for your ASF; later updates then work from ASF.

> ℹ️ Each release has a zip for each supported ASF version, and the zip name says which. The plugin only installs a zip
> built for the ASF version you run (or that ASF is updating to), and it skips one whose version you already have. If
> there is none, it logs a warning: after an ASF update with no matching zip the plugin stays on its old version and
> won't load until one is published (see [ASF Updates](#asf-updates)).

### ASF Updates

Each zip is built for one ASF version, because ASF's Windows build is trimmed. After ASF updates, wait for a release
with a zip for the new ASF version (the plugin updater then installs it), or build one yourself:

1. Check out the matching tag in the ASF submodule and set its `TargetFramework`:
   ```bash
   git -C ArchiSteamFarm fetch --tags
   git -C ArchiSteamFarm checkout <new ASF version>
   ```
2. Check the plugin against the new release:
   ```bash
   tools/check-trim.sh <new ASF version> win-x64
   ```
3. Rebuild with `tools/package.sh` and install the new package

---

## 🐛 Troubleshooting

### Issue 1: "Unknown command!"

**Cause:** The plugin isn't loaded.

**Solutions:**
1. Check ASF's log at start for `SamPlugin ... loaded` or an `InitPlugins()` error
2. Make sure `plugins\` holds only one `ASFSamPlugin.dll`, from the current package

---

### Issue 2: "MissingMethodException" or "Unable to load one or more of the requested types"

**Cause:** The plugin was built for a different ASF version.

**Solution:** Rebuild for your ASF version (see [ASF Updates](#asf-updates)).

---

### Issue 3: The Page Looks Old, or the Footer Shows a Red Warning

**Cause:** The DLL and `www\` come from different builds, or the browser cached old files.

**Solution:** Copy the whole package folder again, restart ASF and press **Ctrl+F5**.

---

### Issue 4: Schedules Are Not Saved

**Cause:** ASF can't write to the plugin folder.

**Solution:** Schedules then go to `%LOCALAPPDATA%\ASFSamPlugin\schedules`; the log and page footer show which folder
is used. Make the plugin folder writable to keep them next to the plugin.

---

### Issue 5: No SAM Entry in ASF-ui's Menu

**Solutions:**
1. Check the log for `added a SAM link to ASF-ui's menu`
2. Reload ASF-ui with **Ctrl+F5**
3. Open `http://localhost:1242/SAM/?standalone=1` to use the page on its own

More problems and answers: [README Troubleshooting](../README.md#-troubleshooting).

---

## 🗑️ Uninstallation

1. Stop ASF
2. Delete the plugin folder:
   ```
   <ASF folder>\plugins\ASFSamPlugin\
   ```
   This removes the plugin, the SAM page, the menu entry and the schedules stored next to the plugin.
3. If the `%LOCALAPPDATA%` fallback was used, also delete:
   ```
   %LOCALAPPDATA%\ASFSamPlugin\
   ```
4. Start ASF. ASF-ui is back to its original page; no ASF files were changed.

Achievements and stats already changed on Steam stay as they are.

---

## 🔒 Security Notes

- **IPC password:** The page and its API are behind ASF's IPC password. The page reuses the password ASF-ui saved in the
  same browser and asks only if there is none or it is rejected.
- **Command access:** All commands but `samhelp` (**FamilySharing**) need **Master** access, the same as ASF's own account-changing commands.
- **Protected data:** Achievements and stats that only game servers may set are never changed.
- **Account risk:** Changing achievements and stats can break game progress and may break leaderboard or game rules.
  Use it only on accounts you own.
- **Sharing logs or screenshots:** Remove your `--cryptkey`, IPC password and account names first.

---

## 📚 Support and Related Resources

If you encounter issues not covered here:

1. **Check the main [README.md](../README.md)** for usage and troubleshooting
2. **Search the project's GitHub issues**
3. **Create a new issue** with:
   - The plugin version (SAM page footer) and ASF version and build (`win-x64` or generic)
   - Where it happens (web page, commands, schedule, ASF-ui menu)
   - The ASF log lines around the problem (with `--cryptkey`, passwords and account names removed)
   - Steps to reproduce the issue

- [ArchiSteamFarm](https://github.com/JustArchiNET/ArchiSteamFarm)
- [ASF wiki: Plugins](https://github.com/JustArchiNET/ArchiSteamFarm/wiki/Plugins)
- [ASF wiki: IPC](https://github.com/JustArchiNET/ArchiSteamFarm/wiki/IPC)
- [Steam Achievement Manager (hemiipatu fork)](https://github.com/hemiipatu/SteamAchievementManager)

---

**Last Updated:** January 2027

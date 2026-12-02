# Security Policy

## 🛡️ Supported Versions

Only the latest release of ASF-SAM receives security fixes. Please update to it before reporting a problem.

| Version | Supported |
|---------|-----------|
| Latest release | ✅ |
| Older releases | ❌ |

## 📣 Reporting a Vulnerability

**Please do not report security problems in public issues, discussions or pull requests.**

Report them privately through GitHub instead:

1. Go to the [Security tab](https://github.com/hemiipatu/ASF-SAM/security) of this repository
2. Choose **Report a vulnerability** ([direct link](https://github.com/hemiipatu/ASF-SAM/security/advisories/new))
3. Describe the problem, the affected version, and the steps to reproduce it

Only the maintainer can see the report. You will get a reply as soon as possible, and you will be kept informed while a fix is prepared. Once a fix is released, the advisory is published and you are credited unless you ask not to be.

## 🔒 Scope

Please report anything that lets someone:
- Use the SAM page or its API without ASF's IPC password, or run commands without **Master** access
- Change achievements or stats on an account they do not control
- Run code or scripts through the page (for example, cross-site scripting)
- Read or change ASF's own files or configs through the plugin

Not in scope: problems in ArchiSteamFarm or ASF-ui themselves (report those to [ArchiSteamFarm](https://github.com/JustArchiNET/ArchiSteamFarm/security)), and leaderboard or game rules about edited unlocks.

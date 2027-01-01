#!/usr/bin/env python3
"""Demo ASF IPC server for the documentation screenshots.

Serves ASF-ui (from an ASF release's www folder) with the SAM menu script added, as AsfUiMenu does, the SAM page
from ASFSamPlugin/www, and made-up data for ASF's and the plugin's API: three bots, a dozen invented games with
generated art, achievements, stats and schedules. Nothing talks to Steam.

Usage: demo_server.py <asf-ui www folder> <ASFSamPlugin/www folder> [port] [ASF version]
"""

import colorsys
import hashlib
import html
import json
import os
import sys
import time
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, unquote, urlparse

UI = os.path.abspath(sys.argv[1])
SAM = os.path.abspath(sys.argv[2])
PORT = int(sys.argv[3]) if len(sys.argv) > 3 else 18243
ASF_VERSION = sys.argv[4] if len(sys.argv) > 4 else "7.0.1.10"

NOW = int(time.time())
DAY = 86400
VERSION = "0"
for line in open(os.path.join(SAM, "app.js"), encoding="utf-8"):
    if "const PAGE_VERSION" in line:
        VERSION = line.split('"')[1]
        break

# ---------- made-up data ----------

BOTS = [
    {"name": "Alpha", "steam_id": "76561190000000101", "online": True, "mode": "queue", "nickname": "Alpha"},
    {"name": "Beta", "steam_id": "76561190000000102", "online": True, "mode": "parallel", "nickname": "Beta"},
    {"name": "Gamma", "steam_id": "76561190000000103", "online": False, "mode": "queue", "nickname": "Gamma"},
]

# app ID, name, achievements unlocked by Alpha (None: the game has no achievements), total
GAMES = [
    (4100010, "Clockwork Orchard", 9, 16),
    (4100020, "Copperwing Rally", 31, 31),
    (4100030, "Ember Lane", 2, 24),
    (4100040, "Frostline Couriers", 12, 40),
    (4100050, "Granite Gardens", 18, 18),
    (4100060, "Harbour of Echoes", 7, 35),
    (4100070, "Lanternfield", 4, 20),
    (4100080, "Moss & Marble", 0, 12),
    (4100090, "Pixel Lighthouse", None, None),
    (4100100, "Quiet Orbit", 22, 50),
    (4100110, "Tidewater Tales", 5, 28),
    (4100120, "Velvet Circuit", 14, 30),
    # Licences Steam reports without achievements (Total 0), which the games list hides by default
    (4100130, "Clockwork Orchard Soundtrack", 0, 0),
    (4100140, "Lanternfield Level Editor", 0, 0),
]
GAME_NAMES = {app_id: name for app_id, name, _, _ in GAMES}

# Steam's achievement sets ("groups" in the schema) for one game: the base game, then two DLC, the second one not owned
# by the bots, so its achievements can't be unlocked. "first" is the index of the set's first achievement.
SETS = {
    4100040: [
        {"ID": 0, "Name": "Base game", "DlcAppID": 0, "Archived": False, "Owned": None, "first": 0},
        {"ID": 3, "Name": "Northern Routes", "DlcAppID": 4100041, "Archived": False, "Owned": True, "first": 28},
        {"ID": 5, "Name": "Aurora Express", "DlcAppID": 4100042, "Archived": False, "Owned": False, "first": 34},
    ],
}


def set_of(app_id, index):
    """The achievement set an achievement belongs to, or None for a game without sets."""
    found = None
    for entry in SETS.get(app_id, []):
        if entry["first"] <= index:
            found = entry
    return found


def sets_view(app_id):
    return [{key: value for key, value in entry.items() if key != "first"} for entry in SETS.get(app_id, [])]

# Achievement names, cycled through for any game
ACHIEVEMENT_NAMES = [
    ("First Steps", "Finish the tutorial."),
    ("Early Bird", "Complete a level before the first bell."),
    ("Green Thumb", "Grow a tree to full height."),
    ("Wind It Up", "Wind every clock in the first district."),
    ("Collector", "Find 50 hidden cogs."),
    ("Night Shift", "Play through a whole night without resting."),
    ("Steady Hands", "Repair a machine without a single mistake."),
    ("Orchard Keeper", "Harvest every tree in a season."),
    ("Long Haul", "Travel 1,000 km in total."),
    ("Perfectionist", "Get a perfect score on any level."),
    ("Second Wind", "Recover from a failed run and finish it."),
    ("Clockmaker", "Build a clock from spare parts."),
    ("Gold Leaf", "Earn every medal in the spring district."),
    ("Quiet Hours", "Finish a level without waking the guards."),
    ("Full Circle", "Return to where it all began."),
    ("Founders' Medal", "Played during the launch weekend."),
    ("Lightkeeper", "Light every lantern on the coast."),
    ("Trailblazer", "Discover every region of the map."),
    ("Speed Runner", "Finish the story in under three hours."),
    ("Completionist", "Unlock every other achievement."),
]

# Below the range Steam gives real accounts, so it can't be anyone's. Sent as text, as the plugin sends Steam IDs.
SOURCE_PLAYER = {"name": "Wanderer", "id": "76561190000000123"}


def hue_of(seed):
    return int(hashlib.sha256(str(seed).encode()).hexdigest()[:6], 16) % 360 / 360


def rgb(h, s, v):
    r, g, b = colorsys.hsv_to_rgb(h % 1, s, v)
    return f"#{int(r * 255):02x}{int(g * 255):02x}{int(b * 255):02x}"


def game_progress(bot_name, unlocked, total):
    if total is None:
        return None
    if bot_name == "Alpha":
        return unlocked
    shift = {"Beta": 7, "Gamma": 3}.get(bot_name, 0)
    return min(total, (unlocked * 2 + shift) % (total + 1))


# Achievements just committed, by bot and game: shown the next time the game is read, then forgotten, so the
# pictures taken afterwards start from the same demo data
COMMITTED = {}
# The commit the next read offers to revert, by bot and game: the changes, forgotten with it
REVERTS = {}


def revert_view(bot_name, app_id, changes):
    """The plugin's offer to revert a commit: what goes back, and what Steam wouldn't take back."""
    found = []
    for item in achievements(app_id, bot_name):
        if item["ApiName"] in (changes.get("Achievements") or {}):
            unlocked = changes["Achievements"][item["ApiName"]]
            state = "reverts" if unlocked or item["CanUnlock"] else "refused"
            found.append({"Name": item["Name"], "IsAchievement": True, "From": int(unlocked), "To": int(not unlocked), "State": state})
    for stat in stats(app_id):
        if stat["Name"] in (changes.get("Stats") or {}):
            value = changes["Stats"][stat["Name"]]
            state = "only-goes-up" if stat["IncrementOnly"] else "reverts"
            found.append({"Name": stat["DisplayName"], "IsAchievement": False, "From": value, "To": stat["Value"], "State": state})
    if not any(change["State"] == "reverts" for change in found):
        return None
    return {"Id": "demo", "SecondsLeft": 298, "Changes": found}


def with_commit(items, bot_name, app_id):
    changes = COMMITTED.pop((bot_name, app_id), {})
    for item in items:
        if item["ApiName"] in changes:
            item["Unlocked"] = changes[item["ApiName"]]
            item["UnlockTime"] = NOW if item["Unlocked"] else None
    return items


def achievements(app_id, bot_name):
    entry = next((g for g in GAMES if g[0] == app_id), None)
    total = entry[3] if entry else 16
    unlocked = game_progress(bot_name, entry[2], total) if entry else 5
    if not total:
        return []
    names = []
    for index in range(total):
        name, description = ACHIEVEMENT_NAMES[index % len(ACHIEVEMENT_NAMES)]
        if index >= len(ACHIEVEMENT_NAMES):
            name = f"{name} {index // len(ACHIEVEMENT_NAMES) + 1}"
        names.append((name, description))
    # Achievements in DLC the bot doesn't own, or archived ones, can't be unlocked (CanUnlock false)
    def unlockable(i):
        found = set_of(app_id, i)
        return not found or (found["Owned"] is not False and not found["Archived"])

    # Unlocked ones spread through the list, as players earn them out of order: the first achievement first,
    # the protected one and the ones that can't be unlocked never
    order = sorted(range(total), key=lambda i: (i != 0, names[i][0] == "Founders' Medal" or not unlockable(i), hashlib.sha256(f"{app_id}-{i}".encode()).hexdigest()))
    rank = {index: place for place, index in enumerate(order)}
    result = []
    for index, (name, description) in enumerate(names):
        api = name.upper().replace(" ", "_").replace("'", "").replace(",", "")
        is_unlocked = rank[index] < unlocked
        result.append({
            "ApiName": f"ACH_{index + 1:02d}_{api}"[:40],
            "Name": name,
            "Description": description,
            "IconUrl": f"/demo/icon/{app_id}/{index}.svg",
            "IconGrayUrl": f"/demo/icon/{app_id}/{index}-gray.svg",
            "Hidden": name == "Full Circle",
            "Protected": name == "Founders' Medal",
            "SetID": (set_of(app_id, index) or {"ID": 0})["ID"],
            "CanUnlock": unlockable(index),
            "Unlocked": is_unlocked,
            "UnlockTime": NOW - (unlocked - rank[index]) * 3 * DAY - 5400 * rank[index] if is_unlocked else None,
        })
    return result


def stats(app_id):
    return [
        {"ID": 1, "Name": "stat_runs", "DisplayName": "Runs completed", "Type": "int", "Value": 128, "Min": 0, "Max": None, "IncrementOnly": True, "Protected": False},
        {"ID": 2, "Name": "stat_cogs", "DisplayName": "Hidden cogs found", "Type": "int", "Value": 37, "Min": 0, "Max": 50, "IncrementOnly": False, "Protected": False},
        {"ID": 3, "Name": "stat_distance", "DisplayName": "Distance travelled (km)", "Type": "float", "Value": 612.4, "Min": 0, "Max": None, "IncrementOnly": False, "Protected": False},
        {"ID": 4, "Name": "stat_best_time", "DisplayName": "Best story time (min)", "Type": "float", "Value": 214.5, "Min": 0, "Max": None, "IncrementOnly": False, "Protected": False},
        {"ID": 5, "Name": "stat_launch", "DisplayName": "Launch weekend sessions", "Type": "int", "Value": 0, "Min": 0, "Max": None, "IncrementOnly": False, "Protected": True},
    ]


def schedule_items(app_id, bot_name, position):
    """The bot's missing achievements, as a schedule copied from SOURCE_PLAYER."""
    missing = [a for a in achievements(app_id, bot_name) if not a["Unlocked"] and not a["Protected"]]
    waits = [0, 2700, 5400, 1800, 9000, 3600, 30 * 3600, 4500, 7200, 2400, 6300, 3000]
    source_time = NOW - 120 * DAY
    items = []
    for index, achievement in enumerate(missing[:10]):
        source_wait = waits[index % len(waits)]
        source_time += source_wait
        wait = 600 if source_wait > 6 * 3600 else source_wait
        items.append({
            "Id": achievement["ApiName"],
            "Name": achievement["Name"],
            "SourceTime": source_time,
            "State": "done" if index < position else "next" if index == position else "pending",
            "AutomaticWaitSeconds": wait,
            "Edited": (bot_name, app_id, achievement["ApiName"]) in EDITED_WAITS,
            "WaitSeconds": EDITED_WAITS.get((bot_name, app_id, achievement["ApiName"]), wait),
            "SourceWaitSeconds": source_wait,
        })
    return items


def excluded(app_id, bot_name):
    result = [{"Id": a["ApiName"], "Name": a["Name"], "Reason": "protected"} for a in achievements(app_id, bot_name) if a["Protected"]]
    result.append({"Id": "ACH_20_COMPLETIONIST", "Name": "Completionist", "Reason": "missing-time"})
    return result


# bot, app ID, position, active, queue place, alongside, remaining seconds, what the game is doing, cards left
SCHEDULES = [
    ("Alpha", 4100010, 3, True, 0, False, 2 * 3600 + 14 * 60, "farming", 3),
    ("Alpha", 4100110, 0, False, 1, False, 0, None, 0),
    ("Alpha", 4100030, 0, False, 2, False, 0, None, 0),
    ("Beta", 4100100, 5, True, 0, False, 47 * 60, "playing", 0),
    ("Beta", 4100120, 1, False, 0, False, 3 * 3600 + 5 * 60, None, 0),
    ("Beta", 4100060, 10, False, 0, False, 0, None, 0),
    ("Gamma", 4100040, 4, True, 0, False, 65 * 60, None, 0),
]
# (bot, app ID) of the schedules a Steam error stopped, and the error
ERRORS = {("Beta", 4100120): "Steam didn't accept the unlock (Timeout)"}


# (bot, app ID) of the schedules paused in this run and of those whose game isn't played, and the waits edited in it: (bot, app ID, achievement) -> seconds
PAUSED = set()
NOT_PLAYED = set()
EDITED_WAITS = {}


def schedule_view(entry, with_items):
    bot_name, app_id, position, active, queue_place, alongside, remaining, play_state, cards = entry
    active = active and (bot_name, app_id) not in PAUSED
    items = schedule_items(app_id, bot_name, position)
    position = min(position, len(items))
    complete = position >= len(items)
    play = (bot_name, app_id) not in NOT_PLAYED
    # The unlocks so far: each one its wait after the one before, up to now
    unlocked = NOW - 2 * DAY if complete else NOW - (max(0, items[position]["WaitSeconds"] - remaining))
    for item in reversed(items[:position]):
        item["UnlockedUtc"] = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(unlocked))
        unlocked -= item["WaitSeconds"]
    error = ERRORS.get((bot_name, app_id))
    ahead = next((s for s in SCHEDULES if queue_place and s[0] == bot_name and (s[4] == queue_place - 1 if queue_place > 1 else s[3])), None)
    total = remaining + sum(item["WaitSeconds"] for item in items[position + 1:])
    return {
        "Active": active and not complete,
        "Alongside": alongside,
        "AppID": app_id,
        "BotName": bot_name,
        "BotOnline": next(b["online"] for b in BOTS if b["name"] == bot_name),
        "BreakMinutes": 10,
        "BreakThresholdHours": 6,
        "CardsLeft": cards if play and active else 0,
        "CompletedUtc": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(NOW - 2 * DAY)) if complete else None,
        "Count": len(items),
        "Excluded": excluded(app_id, bot_name) if with_items else None,
        "GameName": GAME_NAMES[app_id],
        "Items": items if with_items else None,
        "LastError": f"{items[position]['Name']}: {error}" if error else None,
        "NextName": None if complete else items[position]["Name"],
        "Play": play,
        "PlayState": play_state if play and active else None,
        "Position": position,
        "QueuePosition": queue_place,
        "RemainingSeconds": remaining,
        "SourceID": SOURCE_PLAYER["id"],
        "SourceName": SOURCE_PLAYER["name"],
        "Speed": 1,
        "TotalRemainingSeconds": total,
        "WaitsFor": GAME_NAMES[ahead[1]] if ahead else None,
    }


def preview_view(bot_name, app_id, waits=()):
    items = schedule_items(app_id, bot_name, 0)
    edited = {wait["Id"]: wait["Seconds"] for wait in waits or ()}
    for item in items:
        if item["Id"] in edited:
            item.update(Edited=True, WaitSeconds=edited[item["Id"]])
    return {
        "Active": False, "Alongside": False, "AppID": app_id, "BotName": bot_name, "BotOnline": True,
        "BreakMinutes": 10, "BreakThresholdHours": 6, "CompletedUtc": None, "Count": len(items),
        "Excluded": excluded(app_id, bot_name), "GameName": GAME_NAMES.get(app_id, ""), "Items": items,
        "LastError": None, "NextName": items[0]["Name"] if items else None, "Position": 0, "QueuePosition": 0,
        "RemainingSeconds": items[0]["WaitSeconds"] if items else 0, "SourceID": SOURCE_PLAYER["id"], "SourceName": SOURCE_PLAYER["name"], "Speed": 1,
        "TotalRemainingSeconds": sum(item["WaitSeconds"] for item in items),
    }


def asf_bot(bot):
    farming = bot["name"] == "Beta"
    return {
        "BotName": bot["name"], "Nickname": bot["nickname"], "s_SteamID": bot["steam_id"],
        "AvatarHash": "demo" + bot["name"].lower() if bot["online"] else "",
        "GamesToRedeemInBackgroundCount": 0, "WalletBalance": 0, "WalletBalanceDelayed": 0, "WalletCurrency": 0,
        "HasMobileAuthenticator": True, "RequiredInput": 0, "KeepRunning": True,
        "BotConfig": {"Enabled": True, "Paused": False},
        "IsConnectedAndLoggedOn": bot["online"],
        "CardsFarmer": {
            "Paused": False,
            "GamesToFarm": [{"AppID": 4100060, "GameName": "Harbour of Echoes", "CardsRemaining": 3, "HoursPlayed": 1.2}] if farming else [],
            "TimeRemaining": "01:20:00" if farming else "00:00:00",
            "CurrentGamesFarming": [{"AppID": 4100060, "GameName": "Harbour of Echoes", "CardsRemaining": 3, "HoursPlayed": 1.2}] if farming else [],
        },
    }


WIKI_COMMANDS = [
    ("2fa [Bots]", "Master", "Generates a temporary 2FA token for given bot instances."),
    ("addlicense [Bots] <Licenses>", "Operator", "Activates given licenses on given bot instances."),
    ("help", "FamilySharing", "Shows help (link to this page)."),
    ("loot [Bots]", "Master", "Sends all LootableTypes Steam community items of given bot instances to the master user."),
    ("pause [Bots]", "Operator", "Permanently pauses automatic cards farming module of given bot instances."),
    ("play [Bots] <AppIDs,GameName>", "Master", "Switches to manual farming, launches given AppIDs on given bot instances."),
    ("redeem [Bots] <Keys>", "Operator", "Redeems given cd-keys or wallet codes on given bot instances."),
    ("resume [Bots]", "FamilySharing", "Resumes automatic farming of given bot instances."),
    ("start [Bots]", "Master", "Starts given bot instances."),
    ("status [Bots]", "FamilySharing", "Prints status of given bot instances."),
    ("stop [Bots]", "Master", "Stops given bot instances."),
    ("version", "FamilySharing", "Prints version of ASF."),
]


def wiki_html():
    rows = "".join(
        f"<tr>\n<td>{html.escape(c)}</td>\n<td>{a}</td>\n<td>{html.escape(d)}</td>\n</tr>\n" for c, a, d in WIKI_COMMANDS
    )
    return (
        '<div class="markdown-body"><div class="markdown-heading"><h2>Commands</h2></div>'
        f"<table><thead><tr><th>Command</th><th>Access</th><th>Description</th></tr></thead><tbody>\n{rows}</tbody></table></div>"
    )


def fmt_span(seconds):
    days, rest = divmod(int(seconds), DAY)
    hours, rest = divmod(rest, 3600)
    return f"{days}.{hours:02d}:{rest // 60:02d}:{rest % 60:02d}"


def command_response(command):
    """ASF's answer to a command typed on ASF-ui's Commands page, in the plugin's own wording."""
    words = command.split()
    name = words[0].lower() if words else ""
    bots = [b["name"] for b in BOTS if b["online"]]
    if len(words) > 1 and words[1].lower() not in ("asf", "@all"):
        bots = [b["name"] for b in BOTS if b["name"].lower() in words[1].lower().split(",")] or bots[:1]
    if name == "samhelp":
        return "\n".join(f"<{bot}> ASFSamPlugin {VERSION}\n"
            "samlist [bots] <appID> - list achievements ([x] = unlocked)\n"
            "samunlock [bots] <appID> <apiName[,apiName...]|all> - unlock\n"
            "samlock [bots] <appID> <apiName[,apiName...]|all> - lock\n"
            "samschedule [bots] - status of achievement schedules, each bot's running one first, then its queue and any running alongside it (manage them on the /SAM web page)\n"
            "Protected achievements are never changed." for bot in bots[:1])
    if name == "samschedule":
        lines = []
        for bot in bots:
            status = ["Schedules:"]
            for entry in (s for s in SCHEDULES if s[0] == bot):
                view = schedule_view(entry, False)
                state = ("complete" if view["Position"] >= view["Count"] else "queued #" + str(view["QueuePosition"]) if view["QueuePosition"]
                         else "running alongside the queue" if view["Alongside"] else "running" if view["Active"] else "paused")
                line = f"{bot} app {view['AppID']} ({view['GameName']}): {view['Position']}/{view['Count']}, {state}"
                if view["QueuePosition"]:
                    line += f", next {view['NextName']} when its turn comes"
                elif view["NextName"]:
                    line += f", next {view['NextName']} in {fmt_span(view['RemainingSeconds'])}"
                status.append(line)
            lines.append(f"<{bot}> " + "\n".join(status))
        return "\n".join(lines)
    if name == "samlist" and words[-1].isdigit():
        app_id = int(words[-1])
        result = []
        for bot in bots[:1]:
            items = achievements(app_id, bot)
            text = [f"App {app_id}: {sum(a['Unlocked'] for a in items)}/{len(items)} unlocked"]
            for a in items:
                line = ("[x] " if a["Unlocked"] else "[ ] ") + a["ApiName"] + f" ({a['Name']})"
                if a["Protected"]:
                    line += " [protected]"
                if a["UnlockTime"]:
                    line += " @ " + time.strftime("%Y-%m-%d %H:%M", time.gmtime(a["UnlockTime"])) + " UTC"
                text.append(line)
            result.append(f"<{bot}> " + "\n".join(text))
        return "\n".join(result)
    return f"<ASF> {command}"


# ---------- generated art ----------

def header_svg(app_id):
    name = GAME_NAMES.get(app_id, f"App {app_id}")
    h = hue_of(app_id)
    shapes = []
    for i in range(7):
        seed = int(hashlib.sha256(f"{app_id}-{i}".encode()).hexdigest()[:8], 16)
        x, y, r = seed % 460, (seed >> 9) % 215, 30 + (seed >> 17) % 90
        shapes.append(f'<circle cx="{x}" cy="{y}" r="{r}" fill="{rgb(h + 0.08 * (i % 3), 0.5, 0.95)}" opacity="0.18"/>')
    return f"""<svg xmlns="http://www.w3.org/2000/svg" width="460" height="215" viewBox="0 0 460 215">
<defs><linearGradient id="g" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="{rgb(h, 0.65, 0.55)}"/><stop offset="1" stop-color="{rgb(h + 0.12, 0.75, 0.25)}"/></linearGradient></defs>
<rect width="460" height="215" fill="url(#g)"/>{''.join(shapes)}
<rect x="0" y="150" width="460" height="65" fill="#000" opacity="0.25"/>
<text x="24" y="192" font-family="Georgia, 'DejaVu Serif', serif" font-size="30" font-weight="bold" fill="#fff">{html.escape(name)}</text>
</svg>"""


ICON_GLYPHS = [
    '<polygon points="32,10 38,26 55,26 41,36 46,53 32,43 18,53 23,36 9,26 26,26" fill="#fff"/>',
    '<path d="M32 10 L52 18 V32 C52 44 43 52 32 56 C21 52 12 44 12 32 V18 Z" fill="#fff"/>',
    '<circle cx="32" cy="32" r="16" fill="none" stroke="#fff" stroke-width="6"/><circle cx="32" cy="32" r="5" fill="#fff"/>',
    '<polygon points="32,8 54,32 32,56 10,32" fill="#fff"/>',
    '<path d="M20 44 V24 L32 14 L44 24 V44 Z" fill="#fff"/><rect x="28" y="32" width="8" height="12" fill="#0003"/>',
]


def icon_svg(app_id, index, gray):
    h = hue_of(f"{app_id}-{index}")
    top, bottom = (rgb(h, 0.55, 0.85), rgb(h + 0.1, 0.8, 0.45)) if not gray else ("#8a8f98", "#4a4e55")
    glyph = ICON_GLYPHS[index % len(ICON_GLYPHS)]
    return f"""<svg xmlns="http://www.w3.org/2000/svg" width="64" height="64" viewBox="0 0 64 64">
<defs><linearGradient id="g" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="{top}"/><stop offset="1" stop-color="{bottom}"/></linearGradient></defs>
<rect width="64" height="64" rx="8" fill="url(#g)"/><g opacity="{0.55 if gray else 0.95}">{glyph}</g></svg>"""


def avatar_svg(seed):
    h = hue_of(seed)
    letter = seed.replace("demo", "")[:1].upper() or "?"
    return f"""<svg xmlns="http://www.w3.org/2000/svg" width="184" height="184" viewBox="0 0 184 184">
<rect width="184" height="184" fill="{rgb(h, 0.55, 0.6)}"/><text x="92" y="122" text-anchor="middle" font-family="'DejaVu Sans', sans-serif" font-size="96" font-weight="bold" fill="#fff">{letter}</text></svg>"""


# ---------- server ----------

class Handler(SimpleHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def send_body(self, body, content_type, status=200):
        data = body.encode() if isinstance(body, str) else body
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(data)

    def send_result(self, result, success=True, message="OK", status=200):
        self.send_body(json.dumps({"Success": success, "Message": message, "Result": result}), "application/json", status)

    def body_json(self):
        length = int(self.headers.get("Content-Length") or 0)
        try:
            return json.loads(self.rfile.read(length) or b"{}")
        except ValueError:
            return {}

    def sam_api(self, method, parts, query):
        # parts: path after /Api/SAM/
        if parts == ["Info"]:
            return self.send_result({"Version": VERSION, "AsfUiIntegrated": True, "SchedulingEnabled": True, "SchedulesPath": "plugins/ASFSamPlugin/schedules", "SchedulingError": None})
        if parts == ["Bots"]:
            return self.send_result([{"Name": b["name"], "SteamID": b["steam_id"], "Connected": b["online"], "ScheduleMode": b["mode"]} for b in BOTS])
        if parts == ["Schedules"]:
            bot = (query.get("bot") or [""])[0]
            return self.send_result([schedule_view(s, False) for s in SCHEDULES if not bot or s[0].lower() == bot.lower()])
        bot_name = parts[0]
        if len(parts) >= 2 and parts[1] == "ScheduleMode":
            mode = self.body_json().get("Mode", "")
            for bot in BOTS:
                if bot["name"].lower() == bot_name.lower() and mode in ("queue", "parallel", "ask"):
                    bot["mode"] = mode
            return self.send_result(None)
        if parts[1:] == ["Games"]:
            return self.send_result([
                {"AppID": a, "Name": n, "Unlocked": game_progress(bot_name, u, t), "Total": t,
                 "Percentage": round(100 * game_progress(bot_name, u, t) / t, 1) if t else None}
                for a, n, u, t in GAMES
            ])
        app_id = int(parts[2])
        rest = parts[3:]
        if not rest:
            if method == "POST":
                body = self.body_json()
                COMMITTED[(bot_name, app_id)] = body.get("Achievements") or {}
                REVERTS[(bot_name, app_id)] = revert_view(bot_name, app_id, body)
                return self.send_result(None, message="Changes saved.")
            return self.send_result({"AppID": app_id, "Achievements": with_commit(achievements(app_id, bot_name), bot_name, app_id), "Sets": sets_view(app_id), "Stats": stats(app_id) if app_id in GAME_NAMES else [],
                                     "Revert": REVERTS.pop((bot_name, app_id), None)})
        if rest == ["Revert"]:
            return self.send_result(None, message="Reverted.")
        if rest == ["Schedule"]:
            if method == "GET":
                entry = next((s for s in SCHEDULES if s[0].lower() == bot_name.lower() and s[1] == app_id), None)
                return self.send_result(schedule_view(entry, True) if entry else None)
            return self.send_result(preview_view(bot_name, app_id, self.body_json().get("Waits")))
        if rest in (["Schedule", "Pause"], ["Schedule", "Resume"]):
            (PAUSED.add if rest[1] == "Pause" else PAUSED.discard)((bot_name, app_id))
            return self.send_result(None, message="Paused." if rest[1] == "Pause" else "Started.")
        if rest == ["Schedule", "Play"]:
            (NOT_PLAYED.discard if self.body_json().get("Play") else NOT_PLAYED.add)((bot_name, app_id))
            return self.send_result(schedule_view(next(s for s in SCHEDULES if s[0] == bot_name and s[1] == app_id), True))
        if rest == ["Schedule", "Wait"]:
            body = self.body_json()
            for item in schedule_items(app_id, bot_name, 0):
                key = (bot_name, app_id, item["Id"])
                if body.get("Id") in (None, item["Id"]):
                    if body.get("Seconds") is None:
                        EDITED_WAITS.pop(key, None)
                    else:
                        EDITED_WAITS[key] = body["Seconds"]
            entry = next(s for s in SCHEDULES if s[0] == bot_name and s[1] == app_id)
            return self.send_result(schedule_view(entry, True))
        if rest == ["Schedule", "Preview"]:
            return self.send_result(preview_view(bot_name, app_id, self.body_json().get("Waits")))
        return self.send_result(None)

    def asf_api(self, method, path):
        if path == "asf":
            return self.send_result({"Version": ASF_VERSION, "BuildVariant": "win-x64", "CanUpdate": False, "MemoryUsage": 96000, "ProcessStartTime": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(NOW - 3 * DAY - 7200)), "Service": False, "GlobalConfig": {"UpdateChannel": 1, "s_SteamOwnerID": "0", "Headless": False}})
        if path.startswith("bot/"):
            return self.send_result({b["name"]: asf_bot(b) for b in BOTS})
        if path == "command":
            return self.send_result(command_response(self.body_json().get("Command", "")))
        if path.startswith("www/github/release"):
            return self.send_result({"Version": ASF_VERSION, "ReleasedAt": "2026-11-01T00:00:00Z", "ChangelogHTML": "", "Stable": True})
        if path.startswith("www/github/wiki/page/"):
            return self.send_result(wiki_html())
        if path.startswith("www/github/wiki/history/"):
            return self.send_result({})
        if path.startswith("ipc/bans"):
            return self.send_result([])
        if path.startswith("plugins"):
            return self.send_result([{"Name": "ASFSamPlugin", "Version": VERSION}])
        return self.send_result({})

    def route(self, method):
        url = urlparse(self.path)
        path = unquote(url.path)
        lower = path.lower()
        if lower.startswith("/api/sam/"):
            return self.sam_api(method, path[len("/api/sam/"):].strip("/").split("/"), parse_qs(url.query))
        if lower.startswith("/api/"):
            return self.asf_api(method, lower[len("/api/"):])
        if lower.startswith("/demo/header/"):
            return self.send_body(header_svg(int(path.split("/")[3])), "image/svg+xml")
        if lower.startswith("/demo/icon/"):
            _, _, _, app_id, name = path.split("/")
            index = name.removesuffix(".svg")
            return self.send_body(icon_svg(int(app_id), int(index.removesuffix("-gray")), index.endswith("-gray")), "image/svg+xml")
        if lower.startswith("/demo/avatar/"):
            return self.send_body(avatar_svg(path.split("/")[3]), "image/svg+xml")
        if lower.startswith("/sam/"):
            file = os.path.join(SAM, path[len("/sam/"):] or "index.html")
        else:
            file = os.path.join(UI, path.lstrip("/"))
            if not os.path.isfile(file):
                file = os.path.join(UI, "index.html")
        file = os.path.abspath(file)
        if not (file.startswith(SAM + os.sep) or file.startswith(UI + os.sep)) or not os.path.isfile(file):
            return self.send_body("Not found", "text/plain", 404)
        with open(file, "rb") as handle:
            data = handle.read()
        if file == os.path.join(UI, "index.html"):
            tag = f'<!-- ASFSamPlugin menu --><script src="/SAM/asf-ui-menu.js?v={VERSION}" defer></script>'.encode()
            data = data.replace(b"</body>", tag + b"</body>")
        types = {".html": "text/html", ".js": "application/javascript", ".css": "text/css", ".json": "application/json", ".png": "image/png", ".jpg": "image/jpeg", ".svg": "image/svg+xml", ".woff2": "font/woff2"}
        return self.send_body(data, types.get(os.path.splitext(file)[1], "application/octet-stream"))

    def do_GET(self):
        self.route("GET")

    def do_POST(self):
        self.route("POST")

    def do_DELETE(self):
        self.route("DELETE")


if __name__ == "__main__":
    print(f"Demo ASF on http://127.0.0.1:{PORT}/", flush=True)
    ThreadingHTTPServer(("127.0.0.1", PORT), Handler).serve_forever()

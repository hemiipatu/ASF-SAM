#!/usr/bin/env python3
"""Takes the documentation screenshots from the demo server (demo_server.py) with Playwright: the ones the README and
installation guide use, then the gallery (docs/GALLERY.md) in <output folder>/gallery.

With "dark", it takes the same pictures in dark mode instead, for pages that match the reader's theme.

Usage: capture.py <base URL> <output folder> [dark]
"""

import json
import os
import re
import sys

from playwright.sync_api import sync_playwright

BASE = sys.argv[1].rstrip("/")
OUT = sys.argv[2]
DARK = "dark" in sys.argv[3:]
VIEWPORT = {"width": 1280, "height": 800}
ACHIEVEMENTS = "#achievements li.row, #achievements .sam-set"
PHONE = {"width": 390, "height": 844}

# Steam's CDN addresses the pages use, served from the demo server instead
ART = re.compile(r"https://[a-z.]*steamstatic\.com/.*?/apps/(\d+)/header\.jpg")
AVATAR = re.compile(r"https://avatars\.[a-z.]*steamstatic\.com/([a-z0-9]+)_full\.jpg")


def route_steam(context):
    # Anything outside the demo server (fonts, analytics) is cut off, so nothing real is fetched. Registered first:
    # Playwright tries the most recently added route first, so the art and avatar routes below take precedence.
    context.route(re.compile(r"^https?://(?!127\.0\.0\.1).*"), lambda route: route.abort())

    def serve(route, url):
        route.fulfill(response=route.fetch(url=url))

    def art(route):
        serve(route, f"{BASE}/demo/header/{ART.match(route.request.url).group(1)}")

    def avatar(route):
        serve(route, f"{BASE}/demo/avatar/{AVATAR.match(route.request.url).group(1)}")

    context.route(ART, art)
    context.route(AVATAR, avatar)


def shot(page, name, **options):
    path = f"{OUT}/{name}.png"
    os.makedirs(os.path.dirname(path), exist_ok=True)
    page.screenshot(path=path, **options)
    print(path)


def sam_frame(page):
    page.wait_for_selector("#sam-embed iframe")
    return page.frame_locator("#sam-embed iframe")


def settle(page, ms=600):
    page.wait_for_load_state("networkidle")
    page.wait_for_timeout(ms)


def scroll_to(locator, above):
    """Scroll to an element, leaving this much of the page above it. Flush against ASF-ui's header, a box looks cut off."""
    locator.evaluate("""(element, above) => {
        element.style.scrollMarginTop = `${above}px`;
        element.scrollIntoView({ block: 'start', behavior: 'instant' });
        element.style.scrollMarginTop = '';
    }""", above)


def fit(page, frame):
    """Make the window tall enough for the whole page, so nothing is scrolled out of the picture."""
    height = frame.locator("body").evaluate("body => body.scrollHeight")
    page.set_viewport_size({"width": VIEWPORT["width"], "height": max(VIEWPORT["height"], height + 90)})


def whole_rows(page, frame, rows, size=VIEWPORT):
    """Change the window's height so it ends between two rows instead of through one. A page that nearly fits is shown whole."""
    page.set_viewport_size(size)
    page.wait_for_timeout(200)
    change = frame.locator("body").evaluate("""(body, rows) => {
        const rest = document.documentElement.scrollHeight - scrollY - innerHeight;
        if (rest <= 120) return Math.max(0, rest);

        const bar = document.getElementById("actions").getBoundingClientRect();
        const end = bar.height ? bar.top : innerHeight; // the Commit bar covers the bottom of a game's page
        const boxes = [...body.querySelectorAll(rows)].map((row) => row.getBoundingClientRect()).filter((box) => box.height);
        const cut = boxes.find((box) => box.top < end && box.bottom > end);
        if (!cut) return 0;

        // Whichever is nearer: after the row that is cut, or before it. Half the gap between rows is kept
        const above = Math.max(...boxes.filter((box) => box.bottom <= cut.top).map((box) => box.bottom));
        const gap = Number.isFinite(above) ? Math.min(8, (cut.top - above) / 2) : 0;
        return Math.round(cut.bottom - end < end - cut.top ? cut.bottom + gap - end : cut.top - gap - end);
    }""", rows)
    page.set_viewport_size({"width": size["width"], "height": size["height"] + change})
    page.wait_for_timeout(300)


def new_context(browser, theme="blue", dark=DARK, viewport=None, scale=1, mobile=False):
    """A fresh browser profile with ASF-ui's theme and dark mode set, as ASF-ui's UI Config saves them."""
    context = browser.new_context(
        viewport=viewport or VIEWPORT, device_scale_factor=scale, is_mobile=mobile, has_touch=mobile,
        color_scheme="dark" if dark else "light", locale="en-GB",
    )
    settings = {"asf-ui:first-time": "false", "asf-ui:layout:theme": json.dumps(theme), "asf-ui:layout:dark-mode": json.dumps(dark)}
    context.add_init_script(f"try {{ for (const [k, v] of Object.entries({json.dumps(settings)})) localStorage.setItem(k, v); }} catch {{}}")
    route_steam(context)
    return context


def open_sam(context, bot="Alpha"):
    page = context.new_page()
    page.goto(f"{BASE}/bots#sam={bot}")
    frame = sam_frame(page)
    frame.locator("#games > *").first.wait_for()
    settle(page, 1200)
    return page, frame


def open_game(page, frame, name):
    frame.locator("#games > *", has_text=name).first.click()
    frame.locator("#achievements > *").first.wait_for()
    settle(page, 800)


def open_schedules(page, frame):
    frame.locator("#open-schedules").click()
    frame.locator("#schedules > *").first.wait_for()
    settle(page, 800)


def open_commands(page):
    page.set_viewport_size(VIEWPORT)
    page.goto(f"{BASE}/commands")
    terminal = page.locator(".terminal__input:not(.terminal__input--autocomplete)")
    terminal.wait_for()
    settle(page, 800)
    return terminal


def tick_locked(frame, count):
    boxes = frame.locator("#achievements li.row:not(.protected) input[type=checkbox]:not(:checked)")
    for _ in range(count):
        boxes.nth(0).evaluate("box => box.click()")  # the first unticked one each time


def load_player(page, frame, game):
    open_game(page, frame, game)
    frame.locator("button[data-tab=schedule]").click()
    frame.locator("#sched-url").fill("https://steamcommunity.com/id/wanderer")
    frame.locator("#sched-preview").click()
    frame.locator("#sched-preview-items > *").first.wait_for()


def docs(browser):
    context = new_context(browser)
    page = context.new_page()

    # ASF-ui's Bots page: the SAM menu entry and each bot card's trophy button
    page.goto(f"{BASE}/bots")
    page.wait_for_selector(".sam-bot-action")
    settle(page)
    shot(page, "asf-ui-integration", clip={"x": 0, "y": 0, "width": VIEWPORT["width"], "height": 240})

    # SAM's games list inside ASF-ui
    page.locator(".bot").first.locator(".sam-bot-action").click()
    frame = sam_frame(page)
    frame.locator("#games > *").first.wait_for()
    settle(page, 1200)
    whole_rows(page, frame, "#games > *")
    shot(page, "games-list")

    # A game's achievements, with two locked ones ticked so the pending changes and Commit show
    open_game(page, frame, "Clockwork Orchard")
    tick_locked(frame, 2)
    settle(page, 600)
    whole_rows(page, frame, ACHIEVEMENTS)
    shot(page, "game-achievements")
    frame.locator("#discard").click()

    # A game's Schedule tab with a player loaded, scrolled to the player and its list
    frame.locator("#back").click()
    load_player(page, frame, "Lanternfield")
    scroll_to(frame.locator("#sched-preview-box"), 14)
    page.mouse.move(1, VIEWPORT["height"] - 1)
    settle(page, 800)
    whole_rows(page, frame, "#sched-preview-items > *")
    shot(page, "schedule-preview")

    # The Schedules page
    open_schedules(page, frame)
    fit(page, frame)
    shot(page, "schedules")

    # ASF-ui's Commands page completing a SAM command
    terminal = open_commands(page)
    terminal.type("samunlock Alpha 4100010 ACH_03_GREEN_THUMB,")
    page.locator(".sam-matches__item").first.wait_for()
    page.wait_for_timeout(300)
    shot(page, "commands-autocomplete", clip={"x": 0, "y": 0, "width": VIEWPORT["width"], "height": 380})
    context.close()


def gallery(browser):
    if not DARK:
        # Dark mode: the page follows ASF-ui's
        context = new_context(browser, dark=True)
        page, frame = open_sam(context)
        whole_rows(page, frame, "#games > *")
        shot(page, "gallery/dark-games")
        open_game(page, frame, "Clockwork Orchard")
        whole_rows(page, frame, ACHIEVEMENTS)
        shot(page, "gallery/dark-game")
        context.close()

    # ASF-ui's theme colours
    context = new_context(browser, theme="purple")
    page, frame = open_sam(context)
    open_game(page, frame, "Frostline Couriers")
    whole_rows(page, frame, ACHIEVEMENTS)
    shot(page, "gallery/theme-purple")
    context.close()
    if not DARK:
        context = new_context(browser, theme="orange", dark=True)
        page, frame = open_sam(context)
        open_schedules(page, frame)
        fit(page, frame)
        shot(page, "gallery/theme-orange-dark")
        context.close()

    context = new_context(browser)
    page, frame = open_sam(context)

    # Sorting by completion with completed games hidden
    frame.locator("#game-sort").select_option("progress-desc")
    frame.locator("#hide-complete").click()
    settle(page, 800)
    whole_rows(page, frame, "#games > *")
    shot(page, "gallery/sort-and-hide")

    # Opening a game by its AppID
    frame.locator("#hide-complete").click()
    frame.locator("#game-sort").select_option("name-asc")
    frame.locator("#game-search").fill("4100999")
    # The toolbar reflows under the pointer once the sort list resets, so move it off the buttons (no tooltip)
    page.mouse.move(1, VIEWPORT["height"] - 1)
    settle(page, 600)
    shot(page, "gallery/open-appid", clip={"x": 0, "y": 0, "width": VIEWPORT["width"], "height": 363})
    frame.locator("#game-search").fill("")

    # Filtering a game's achievements
    open_game(page, frame, "Clockwork Orchard")
    frame.locator("#ach-search").fill("clock")
    settle(page, 600)
    whole_rows(page, frame, ACHIEVEMENTS)
    shot(page, "gallery/achievement-filter")
    frame.locator("#ach-search").fill("")

    # Grouped by DLC: the base game, then each DLC set under its heading, with an unowned DLC's achievements marked.
    # The page remembers the choice, so it's switched off again before going back to Clockwork Orchard.
    frame.locator("#back").click()
    open_game(page, frame, "Frostline Couriers")
    frame.locator("#group-by-set").click()
    scroll_to(frame.locator("#achievements .sam-set").nth(1), 70)
    page.mouse.move(1, VIEWPORT["height"] - 1)
    settle(page, 800)
    whole_rows(page, frame, ACHIEVEMENTS)
    shot(page, "gallery/dlc-groups")
    frame.locator("#group-by-set").click()
    frame.locator("#back").click()
    open_game(page, frame, "Clockwork Orchard")

    # Committing: the changes are listed first, then the result shows as a toast, and Revert offers to put them back
    whole_rows(page, frame, ACHIEVEMENTS)
    tick_locked(frame, 3)
    frame.locator("#commit").click()
    frame.locator("#commit-dialog").wait_for(state="visible")
    page.wait_for_timeout(300)
    shot(page, "gallery/commit-check")
    frame.locator("#commit-ok").click()
    frame.locator("#toast").wait_for(state="visible")
    frame.locator("#revert").wait_for(state="visible")
    page.wait_for_timeout(300)
    shot(page, "gallery/commit")
    frame.locator("#revert").click()
    frame.locator("#revert-dialog").wait_for(state="visible")
    page.wait_for_timeout(300)
    shot(page, "gallery/revert")
    frame.locator("#revert-dialog").press("Escape")
    frame.locator("#toast").wait_for(state="hidden", timeout=15000)
    frame.locator("#back").click()
    open_game(page, frame, "Clockwork Orchard")
    settle(page, 600)

    # Stats, unlocked for editing, with one value changed
    frame.locator("button[data-tab=stats]").click()
    frame.locator("#stats-ack").evaluate("box => box.click()")
    field = frame.locator("#stats input:not([type=checkbox]):not([disabled])").nth(1)
    field.fill("50")
    field.dispatch_event("change")
    settle(page, 600)
    whole_rows(page, frame, "#stats li.row")
    shot(page, "gallery/stats")
    frame.locator("#discard").click()

    # Reset
    frame.locator("#reset").click()
    frame.locator("#reset-dialog").wait_for(state="visible")
    page.wait_for_timeout(300)
    shot(page, "gallery/reset")
    frame.locator("#reset-dialog").press("Escape")

    # A running schedule on its game's Schedule tab
    frame.locator("button[data-tab=schedule]").click()
    frame.locator("#sched-items > *").first.wait_for()
    fit(page, frame)
    settle(page, 800)
    shot(page, "gallery/running-schedule")
    page.set_viewport_size(VIEWPORT)

    # Paused, with one wait edited and its panel open
    frame.locator("#sched-pause").click()
    frame.locator("#toast").wait_for(state="hidden", timeout=15000)
    row = frame.locator("#sched-items li", has_text="Orchard Keeper")
    row.locator(".sam-wait").click()
    frame.locator("#wait-minutes").fill("20")
    frame.locator("#wait-hours").fill("0")
    frame.locator("#wait-save").click()
    frame.locator("#sched-items .wait.edited").wait_for()
    frame.locator("#toast").wait_for(state="hidden", timeout=15000)
    fit(page, frame)
    row.locator(".sam-wait").click()
    page.mouse.move(1, VIEWPORT["height"] - 1)
    settle(page, 600)
    shot(page, "gallery/edit-wait")
    page.set_viewport_size(VIEWPORT)
    frame.locator("#wait-dialog").press("Escape")
    frame.locator("#sched-resume").click()

    # Ask each time: starting a schedule while the bot's queue is busy
    page.request.post(f"{BASE}/Api/SAM/Alpha/ScheduleMode", data={"Mode": "ask"})
    page.close()
    page, frame = open_sam(context)
    load_player(page, frame, "Lanternfield")
    scroll_to(frame.locator("#sched-preview-box"), 14)
    settle(page, 800)
    whole_rows(page, frame, "#sched-preview-items > *")
    page.once("dialog", lambda dialog: dialog.accept())  # "Start this schedule?"
    frame.locator("#sched-start").click()
    frame.locator("#start-dialog").wait_for(state="visible")
    page.wait_for_timeout(300)
    shot(page, "gallery/ask-each-time")
    page.request.post(f"{BASE}/Api/SAM/Alpha/ScheduleMode", data={"Mode": "queue"})

    # Commands answered in ASF-ui's Commands page
    terminal = open_commands(page)
    for command in ("samschedule", "samlist Alpha 4100010"):
        terminal.type(command)
        terminal.press("Enter")
        page.wait_for_timeout(400)
    shot(page, "gallery/commands")
    context.close()

    # Phone: the games list, a game and the Schedules page on a narrow screen
    context = new_context(browser, viewport=PHONE, scale=2, mobile=True)
    page, frame = open_sam(context)
    whole_rows(page, frame, "#games > *", PHONE)
    shot(page, "gallery/phone-games")
    open_game(page, frame, "Clockwork Orchard")
    whole_rows(page, frame, ACHIEVEMENTS, PHONE)
    shot(page, "gallery/phone-game")
    open_schedules(page, frame)
    whole_rows(page, frame, "#schedules > *", PHONE)
    shot(page, "gallery/phone-schedules")
    context.close()


def main():
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch()
        docs(browser)
        gallery(browser)
        browser.close()


if __name__ == "__main__":
    main()

"use strict";

// Contains the Font Awesome Free "trophy" icon (Fonticons, Inc., CC BY 4.0). See THIRD-PARTY-NOTICES.md.
// Loaded into ASF-ui's page by ASFSamPlugin. Adds:
//  - a "SAM" entry in the side menu that shows the SAM page inside ASF-ui's content area (URL hash #sam)
//  - side menu groups that fold, so the menu fits the window with more entries in it (see the end of this file)
//  - an achievements button on every bot card that opens SAM for that bot (#sam=<bot>)
//  - SAM's commands in the Commands page's Tab autocomplete, "help <command>" and "commands" list
// Everything is best effort: if ASF-ui's markup isn't what we expect, nothing is changed.
(() => {
	const LINK_ID = "sam-asf-menu-link";
	const EMBED_ID = "sam-embed";
	const STYLE_ID = "sam-embed-style";
	const BOT_BUTTON_CLASS = "sam-bot-action";
	const ACTIVE_CLASS = "sam-embedded";
	const HIDDEN_CLASS = "sam-embed--hidden";

	// Font Awesome 5 "trophy" (solid), the icon family ASF-ui uses
	const TROPHY = "M552 64H448V24c0-13.3-10.7-24-24-24H152c-13.3 0-24 10.7-24 24v40H24C10.7 64 0 74.7 0 88v56c0 35.7 22.5 72.4 61.9 100.7 31.5 22.7 69.8 37.1 110 41.7C203.3 338.5 240 360 240 360v72h-48c-35.3 0-64 20.7-64 56v12c0 6.6 5.4 12 12 12h296c6.6 0 12-5.4 12-12v-12c0-35.3-28.7-56-64-56h-48v-72s36.7-21.5 68.1-73.6c40.3-4.6 78.6-19 110-41.7 39.3-28.3 61.9-65 61.9-100.7V88c0-13.3-10.7-24-24-24zM99.3 192.8C74.9 175.2 64 155.6 64 144v-16h64.2c1 32.6 5.8 61.2 12.8 86.2-15.1-5.2-29.2-12.4-41.7-21.4zM512 144c0 16.1-17.7 36.1-35.3 48.8-12.5 9-26.7 16.2-41.8 21.4 7-25 11.8-53.6 12.8-86.2H512v16z";

	const basePath = () => {
		const base = typeof window.__BASE_PATH__ === "string" ? window.__BASE_PATH__ : "/";
		return base.endsWith("/") ? base : base + "/";
	};

	// ---------- routing: #sam or #sam=<bot> on top of whatever ASF-ui page is open ----------
	function samTarget() {
		const hash = decodeURIComponent(location.hash || "");
		if (hash === "#sam") return { bot: null };
		if (hash.startsWith("#sam=")) return { bot: hash.slice(5) };
		return null;
	}

	// Set while leaving SAM for another ASF-ui page: SAM hides at once, before ASF-ui's router changes the URL
	let leavingFrom = null;
	const showingSam = () => (leavingFrom !== null && leavingFrom === location.href ? null : samTarget());
	// Set while SAM is opened on a new history entry (the menu or a bot card), not by Back or Forward
	let reopening = false;

	function openSam(bot) {
		leavingFrom = null;
		const hash = bot ? `#sam=${encodeURIComponent(bot)}` : "#sam";
		if (location.hash !== hash) {
			reopening = true;
			history.pushState(history.state, "", location.pathname + location.search + hash);
			// Tell ASF-ui's router about the new URL, as the browser does on Back: it then knows SAM's URL, and picking
			// the page SAM is open over is a navigation for it (its own entry), not a rewrite of SAM's entry
			window.dispatchEvent(new PopStateEvent("popstate", { state: history.state }));
		}
		sync();
		reopening = false;
	}

	// Another ASF-ui page was picked while SAM shows: hide SAM at once and let ASF-ui's router add its entry.
	// SAM's history entries are left as they are, so Back returns to SAM as it was (on a game, say). Never rewrite
	// the current entry: while a game is open SAM's frame has entries of its own that share this page's URL, so
	// replacing it would drop #sam from all of them.
	function closeSam() {
		if (!samTarget()) return;
		leavingFrom = location.href;
		sync();
	}

	// ---------- embedded view ----------
	// The SAM frame lives in our own element on <body>, outside ASF-ui's Vue tree, so ASF-ui re-renders
	// (theme colour, navigation toggle, boxed layout, dark mode) can't move or duplicate it. It is positioned
	// over ASF-ui's content area, and the page underneath is hidden with a class on <html>, which Vue never touches.
	function ensureStyle() {
		if (document.getElementById(STYLE_ID)) return;
		const style = document.createElement("style");
		style.id = STYLE_ID;
		style.textContent = `
			html.${ACTIVE_CLASS} .app .content > main { visibility: hidden !important; }
			#${EMBED_ID} { position: fixed; z-index: 20; display: flex; background: var(--color-background); }
			#${EMBED_ID} iframe { flex: 1; width: 100%; height: 100%; border: 0; background: none; }
			#${EMBED_ID}.${HIDDEN_CLASS} { display: none; }
			html.${ACTIVE_CLASS} .navigation-link--active:not(#${LINK_ID}) { background: none; border-left-color: transparent; }
			#${LINK_ID}.sam-active { border-left-color: var(--color-theme); background: var(--color-navigation-dark); color: var(--color-text); }
			.${BOT_BUTTON_CLASS} svg { pointer-events: none; }
		`;
		document.head.appendChild(style);
	}

	// Rectangle of ASF-ui's page area: inside .content's padding (which makes room for the header and side menu),
	// above its footer, and clipped to the window
	function contentRect() {
		const content = document.querySelector(".app .content");
		if (!content) return null;
		const box = content.getBoundingClientRect();
		const css = getComputedStyle(content);
		const left = Math.max(0, box.left + parseFloat(css.paddingLeft || "0"));
		const top = Math.max(0, box.top + parseFloat(css.paddingTop || "0"));
		const right = Math.min(window.innerWidth, box.right - parseFloat(css.paddingRight || "0"));
		const footer = content.lastElementChild && content.lastElementChild.tagName !== "MAIN" ? content.lastElementChild : null;
		const footerTop = footer ? footer.getBoundingClientRect().top : box.bottom;
		const bottom = Math.min(window.innerHeight, footerTop);
		return { left, top, width: Math.max(0, right - left), height: Math.max(0, bottom - top) };
	}

	function position() {
		const embed = document.getElementById(EMBED_ID);
		if (!embed) return;
		const rect = contentRect();
		if (!rect) return;
		const style = embed.style;
		const next = { left: `${rect.left}px`, top: `${rect.top}px`, width: `${rect.width}px`, height: `${rect.height}px` };
		for (const [key, value] of Object.entries(next)) {
			if (style[key] !== value) style[key] = value;
		}
	}

	// Our element sits on <body>, outside .app, where ASF-ui's dark mode doesn't reach its colour tokens:
	// take the page colour and colour scheme from .app itself, so the area behind the frame matches ASF-ui
	function matchTheme(embed) {
		const app = document.querySelector(".app");
		if (!app) return;
		const css = getComputedStyle(app);
		const background = css.getPropertyValue("--color-background").trim() || css.backgroundColor;
		if (embed.style.background !== background) embed.style.background = background;
		if (embed.style.colorScheme !== css.colorScheme) embed.style.colorScheme = css.colorScheme;
	}

	// Keep the frame hidden while it loads: until the SAM page is drawn, a browser fills the frame with a light
	// canvas (white flash). The page says when it's ready (app.js), and the load event is a fallback.
	function loadFrame(frame, src) {
		frame.style.visibility = "hidden";
		const show = () => { frame.style.visibility = ""; };
		frame.addEventListener("sam-ready", show, { once: true });
		frame.addEventListener("load", show, { once: true });
		frame.src = src;
	}

	// The SAM page's own hooks (app.js), once it has loaded; null while it's loading or if it's another page
	function samPage(embed) {
		try {
			const page = embed.firstChild.contentWindow.samEmbed;
			return page && typeof page.openBot === "function" ? page : null;
		} catch {
			return null;
		}
	}

	// Leaving SAM only hides it: the page stays loaded (open game, tab, scroll, search), so coming back is instant
	function hideEmbed(embed) {
		if (embed.classList.contains(HIDDEN_CLASS)) return;
		embed.classList.add(HIDDEN_CLASS);
		const page = samPage(embed);
		if (page) page.hidden();
	}

	function sync() {
		const target = showingSam();
		const link = document.getElementById(LINK_ID);
		let embed = document.getElementById(EMBED_ID);

		if (!target || !document.querySelector(".app .content")) {
			if (embed) {
				// ASF-ui's content area gone (it re-rendered without one): drop the page and start fresh next time
				if (document.querySelector(".app .content")) hideEmbed(embed);
				else embed.remove();
			}
			document.documentElement.classList.remove(ACTIVE_CLASS);
			if (link) link.classList.remove("sam-active");
			return;
		}

		ensureStyle();
		const bot = target.bot || "";
		const src = `${basePath()}SAM/?embedded=1${bot ? `&bot=${encodeURIComponent(bot)}` : ""}`;

		if (!embed) {
			embed = document.createElement("div");
			embed.id = EMBED_ID;
			const frame = document.createElement("iframe");
			frame.title = "Steam Achievement Manager";
			embed.appendChild(frame);
			loadFrame(frame, src);
			document.body.appendChild(embed);
		} else {
			const wasHidden = embed.classList.contains(HIDDEN_CLASS);
			embed.classList.remove(HIDDEN_CLASS);
			const page = samPage(embed);
			// Reopened on a new entry: the page restarts its history there, so Back returns to its games list first
			if (wasHidden && page) page.shown(reopening);
			// A different bot was asked for (a bot card's button): switch inside the page, or reload it if it can't.
			// Only when the request changes, so a bot picked in the page's own list isn't switched back.
			if (bot && bot !== embed.dataset.bot && !(page && page.openBot(bot))) loadFrame(embed.firstChild, src);
		}
		matchTheme(embed);

		if (bot) embed.dataset.bot = bot;
		document.documentElement.classList.add(ACTIVE_CLASS);
		if (link && !link.classList.contains("sam-active")) link.classList.add("sam-active");
		position();
	}

	// ---------- side menu entry ----------
	function setIcon(svg) {
		if (!svg) return;
		svg.setAttribute("viewBox", "0 0 576 512");
		svg.setAttribute("data-icon", "trophy");
		const path = svg.querySelector("path");
		if (path) path.setAttribute("d", TROPHY);
	}

	function addMenuLink() {
		if (document.getElementById(LINK_ID)) return;
		const template = document.querySelector(".side-navigation .navigation-category .navigation-link");
		if (!template || !template.parentElement) return;

		const link = template.cloneNode(true); // listeners aren't cloned
		link.id = LINK_ID;
		link.setAttribute("href", `${basePath()}SAM/`);
		link.classList.remove("navigation-link--active", "router-link-active", "router-link-exact-active");
		link.removeAttribute("aria-current");
		link.removeAttribute("title");
		link.setAttribute("aria-label", "SAM (Steam Achievement Manager)");
		const name = link.querySelector(".navigation-link__name");
		if (name) name.textContent = "SAM";
		setIcon(link.querySelector(".navigation-link__icon svg"));
		link.addEventListener("click", (event) => {
			// Ctrl/middle click still opens the standalone page in a new tab
			if (event.ctrlKey || event.metaKey || event.shiftKey || event.button !== 0) return;
			event.preventDefault();
			openSam(null);
		});
		template.parentElement.appendChild(link);
		if (samTarget()) link.classList.add("sam-active");
	}

	// ---------- bot card buttons ----------
	function addBotButtons() {
		for (const card of document.querySelectorAll(".bot")) {
			const actions = card.querySelector(".bot__actions");
			if (!actions || actions.querySelector(`.${BOT_BUTTON_CLASS}`)) continue;

			const avatar = card.querySelector("img.bot__avatar");
			const nameNode = card.querySelector(".bot__status-property--name");
			const botName = (avatar && avatar.getAttribute("alt")) || (nameNode && nameNode.textContent.trim());
			const template = actions.querySelector(".bot__action");
			if (!botName || !template) continue;

			const button = template.cloneNode(true);
			button.classList.add(BOT_BUTTON_CLASS);
			button.removeAttribute("title");
			button.dataset.tooltip = `Achievements (SAM) for ${botName}`;
			button.setAttribute("data-sam-tooltip", "");
			button.setAttribute("aria-label", button.dataset.tooltip);
			button.setAttribute("role", "button");
			button.tabIndex = 0;
			setIcon(button.querySelector("svg"));
			const open = (event) => {
				event.preventDefault();
				event.stopPropagation();
				openSam(botName);
			};
			button.addEventListener("click", open);
			button.addEventListener("keydown", (event) => { if (event.key === "Enter") open(event); });
			actions.insertBefore(button, actions.firstChild);
		}
	}

	// ---------- Commands page autocomplete ----------
	// ASF-ui builds its command list from the wiki's Commands table (asfCommands on the Commands page component,
	// "command" holding the name and parameters as in the wiki). [Bots] also gets ASF-ui's bot name completion.
	const SAM_COMMANDS = [
		{ command: "samhelp", access: "FamilySharing", description: "Lists ASF-SAM's commands." },
		{ command: "samlist [Bots] <AppID>", access: "Master", description: "Lists the achievements of the game with <AppID> for the given bot instances; [x] marks unlocked ones." },
		{ command: "samunlock [Bots] <AppID> <ApiNames>", access: "Master", description: "Unlocks the given achievements (API names, separated by commas, or all) of the game with <AppID> for the given bot instances. Protected achievements are never changed." },
		{ command: "samlock [Bots] <AppID> <ApiNames>", access: "Master", description: "Locks the given achievements (API names, separated by commas, or all) of the game with <AppID> for the given bot instances. Protected achievements are never changed." },
		{ command: "samschedule [Bots]", access: "Master", description: "Shows the status of achievement schedules for the given bot instances (manage them on the SAM page)." },
	];
	const isSamCommand = (entry) => entry && typeof entry.command === "string" && entry.command.split(" ")[0] === "samhelp";

	// The Commands page component: the Vue 2 instance on its <main>, or a component sharing that element
	// (a wrapper such as <transition> takes over __vue__)
	function commandsComponent(element) {
		let vm = element.__vue__;
		for (let depth = 0; vm && depth < 5; depth++) {
			if (vm.$data && Array.isArray(vm.$data.asfCommands)) return vm;
			vm = (vm.$children || []).find((child) => child.$el === element);
		}
		return null;
	}

	// Watch the list rather than add once: it starts empty and is replaced when ASF-ui has read the wiki (from its
	// cache, or a fresh download when the cache has expired), so SAM's commands are added back every time.
	// Only the page's copy changes: ASF-ui's cache of the wiki stays as it is.
	const watched = new WeakSet();
	function addCommands() {
		const element = document.querySelector(".app main.commands");
		if (!element) return;
		const vm = commandsComponent(element);
		if (!vm || watched.has(vm) || typeof vm.$watch !== "function") return;
		watched.add(vm);
		vm.$watch("asfCommands", (list) => {
			if (Array.isArray(list) && !list.some(isSamCommand)) vm.asfCommands = list.concat(SAM_COMMANDS);
		}, { immediate: true });
	}

	// Any other side-menu click leaves the SAM view (ASF-ui may not change the URL if it's already on that page)
	document.addEventListener("click", (event) => {
		const other = event.target.closest && event.target.closest(".side-navigation a, .side-menu a, .app-header a");
		if (other && other.id !== LINK_ID && samTarget()) closeSam();
	}, true);

	// A new URL (Back, Forward, ASF-ui's router) says again whether SAM shows
	const urlChanged = () => {
		leavingFrom = null;
		sync();
	};
	window.addEventListener("popstate", urlChanged);
	window.addEventListener("hashchange", urlChanged);

	// ASF-ui's router changes the URL without events we can hook, and re-renders the menu and cards; keep up with both
	// Both checks pause while the browser tab is hidden (nothing changes on screen then) and run once on return.
	let lastUrl = location.href;
	const checkUrl = () => {
		if (location.href !== lastUrl) {
			lastUrl = location.href;
			urlChanged();
		}
	};
	setInterval(() => {
		if (!document.hidden) checkUrl();
	}, 250);

	// Idle safety net for layout changes we didn't hear about (frame-by-frame tracking handles animations)
	const checkLayout = () => {
		if (samTarget() && !tracking) position();
	};
	setInterval(() => {
		if (!document.hidden) checkLayout();
	}, 1000);

	document.addEventListener("visibilitychange", () => {
		if (document.hidden) return;
		checkUrl();
		checkLayout();
	});

	// Follow ASF-ui's own animations frame by frame (the side menu slides over .3s), so the SAM view moves
	// together with the navigation instead of jumping after it
	let trackUntil = 0;
	let tracking = false;
	function track(ms) {
		if (!samTarget()) return;
		trackUntil = Math.max(trackUntil, performance.now() + ms);
		if (tracking) return;
		tracking = true;
		const step = () => {
			position();
			if (performance.now() < trackUntil) {
				requestAnimationFrame(step);
			} else {
				tracking = false;
			}
		};
		requestAnimationFrame(step);
	}

	window.addEventListener("resize", () => track(100));
	document.addEventListener("transitionrun", () => track(700), true);
	document.addEventListener("transitionend", () => track(50), true);
	// Navigation toggle, boxed layout and theme change switch classes on ASF-ui's root before animating
	// (ignore our own frame and tooltips, or moving the frame would keep re-triggering this)
	new MutationObserver((mutations) => {
		for (const mutation of mutations) {
			const target = mutation.target;
			if (target.id === EMBED_ID || (target.closest && target.closest(`#${EMBED_ID}, .sam-tooltip`))) continue;
			track(700);
			return;
		}
	}).observe(document.body, { attributes: true, attributeFilter: ["class", "style"], subtree: true });
	if (typeof ResizeObserver === "function") {
		new ResizeObserver(position).observe(document.documentElement);
	}

	let scheduled = false;
	new MutationObserver(() => {
		if (scheduled) return;
		scheduled = true;
		requestAnimationFrame(() => {
			scheduled = false;
			try {
				addMenuLink();
				addBotButtons();
				addCommands();
				if (samTarget()) sync();
			} catch { /* leave ASF-ui alone */ }
		});
	}).observe(document.documentElement, { childList: true, subtree: true });

	// ASF-ui style tooltips for our own buttons only (ASF-ui's own elements keep v-tooltip)
	try {
		const script = document.createElement("script");
		script.src = `${basePath()}SAM/tooltip.js?v=${encodeURIComponent((document.currentScript && new URL(document.currentScript.src).searchParams.get("v")) || "")}`;
		script.onload = () => window.SamTooltip && window.SamTooltip.enable("[data-sam-tooltip]");
		document.head.appendChild(script);
	} catch { /* tooltips are optional */ }

	try {
		addMenuLink();
		addBotButtons();
		addCommands();
		sync();
	} catch { /* leave ASF-ui alone */ }
})();

// ---------- side menu groups that fold ----------
// ASF-ui's side menu can't scroll, so with plugin entries added its last lines can end up below the window. Clicking a
// heading (Control, Config, Statistics) folds its group, and Config starts folded while everything doesn't fit.
// Self-contained, so more than one plugin can carry the same block: the first one on the page does the work for all.
(() => {
	const root = document.documentElement;
	if (root.dataset.asfMenuFolds) return;
	root.dataset.asfMenuFolds = "1";

	const STORE = "asf-menu-folds"; // group number -> folded, only where the user's choice differs from the automatic one
	const CONFIG = 1; // the second group, the least used one
	const WIDE = ".app:not(.app--small-navigation)"; // the icon-only menu has no headings to click

	const style = document.createElement("style");
	style.textContent = `
		${WIDE} .side-navigation { overflow-x: hidden; overflow-y: auto; scrollbar-width: thin; scrollbar-color: var(--color-text-disabled) transparent; }
		${WIDE} .side-navigation > .navigation-category { flex-shrink: 0; }
		.navigation-category__title[aria-expanded] { box-sizing: border-box; width: 100%; cursor: pointer; user-select: none; }
		.navigation-category__title[aria-expanded]:hover { color: var(--color-text-secondary); }
		.navigation-category__title[aria-expanded]:focus-visible { outline: 2px solid var(--color-theme); outline-offset: -2px; }
		.navigation-category__title[aria-expanded]::after { content: ""; flex: none; width: .4em; height: .4em; margin: -.2em .2em 0 auto; border: solid currentColor; border-width: 0 1.5px 1.5px 0; transform: rotate(45deg); }
		.navigation-category__title[aria-expanded="false"]::after { margin-top: 0; transform: rotate(-45deg); }
		${WIDE} .navigation-category[data-folded] > :not(.navigation-category__title) { display: none !important; }
		html:not(.freebies-embedded):not(.sam-embedded) .navigation-category[data-folded]:has(.navigation-link--active) > .navigation-category__title,
		.navigation-category[data-folded]:has(.freebies-active, .sam-active) > .navigation-category__title { box-shadow: inset 3px 0 var(--color-theme); }
	`;
	document.head.appendChild(style);

	let choices = {};
	try {
		choices = JSON.parse(localStorage.getItem(STORE)) || {};
	} catch { /* no storage: choices last until the page is reloaded */ }

	const groupsOf = (nav) => [...nav.children].filter((group) => group.classList.contains("navigation-category"));
	const automatic = new Map(); // group number -> folded, if it were up to us
	let observed = null;
	let last = "";

	function fold(group, folded) {
		if (group.hasAttribute("data-folded") !== folded) group.toggleAttribute("data-folded", folded);
		const title = group.querySelector(".navigation-category__title");
		if (!title) return;
		if (title.getAttribute("role") !== "button") {
			title.setAttribute("role", "button");
			title.tabIndex = 0;
		}
		if (title.getAttribute("aria-expanded") !== String(!folded)) title.setAttribute("aria-expanded", String(!folded));
	}

	const stateOf = (nav) => [nav.clientHeight, nav.clientWidth, nav.querySelectorAll(".navigation-link").length, nav.querySelectorAll("[aria-expanded]").length, JSON.stringify(choices)].join();

	function apply() {
		const nav = document.querySelector(".side-navigation");
		if (!nav) return;
		if (nav !== observed) {
			observed = nav;
			sizes.disconnect();
			sizes.observe(nav);
		}
		const groups = groupsOf(nav);
		if (groups.length === 0) return;

		// Measuring lays out the menu, so only do it when something that matters has changed
		if (stateOf(nav) === last) return;

		groups.forEach((group, index) => fold(group, choices[index] === true));
		automatic.clear();
		if (groups.length > CONFIG && nav.scrollHeight > nav.clientHeight) automatic.set(CONFIG, true);
		if (choices[CONFIG] === undefined && automatic.get(CONFIG)) fold(groups[CONFIG], true);
		last = stateOf(nav);
	}

	const sizes = new ResizeObserver(apply);

	function toggle(event) {
		const title = event.target.closest && event.target.closest(".side-navigation .navigation-category__title[aria-expanded]");
		if (!title) return;
		if (event.type === "keydown") {
			if (event.key !== "Enter" && event.key !== " ") return;
			event.preventDefault();
		}
		const group = title.parentElement;
		const index = groupsOf(group.parentElement).indexOf(group);
		if (index < 0) return;
		const folded = !group.hasAttribute("data-folded");
		if (folded === Boolean(automatic.get(index))) delete choices[index]; else choices[index] = folded;
		try {
			localStorage.setItem(STORE, JSON.stringify(choices));
		} catch { /* no storage */ }
		apply();
		title.scrollIntoView({ block: "nearest" });
	}
	document.addEventListener("click", toggle);
	document.addEventListener("keydown", toggle);

	// ASF-ui draws the menu after logging in, and plugins add their entries after that
	let queued = false;
	new MutationObserver(() => {
		if (queued) return;
		queued = true;
		requestAnimationFrame(() => {
			queued = false;
			apply();
		});
	}).observe(document.body, { childList: true, subtree: true });
	apply();
})();

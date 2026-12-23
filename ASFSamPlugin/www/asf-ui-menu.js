"use strict";

// Contains the Font Awesome Free "trophy" icon (Fonticons, Inc., CC BY 4.0). See THIRD-PARTY-NOTICES.md.
// Loaded into ASF-ui's page by ASFSamPlugin. Adds:
//  - a "SAM" entry in the side menu that shows the SAM page inside ASF-ui's content area (URL hash #sam)
//  - a side menu with one group open at a time, and UI Config settings for plugin pages (see the end of this file)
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

// ---------- side menu and plugin pages ----------
// ASF-ui's side menu can't scroll, so with plugin entries added its last lines can end up below the window. Here one group
// is open at a time, a group that is still too long scrolls by itself, and the statistics always stay in the window.
// Also adds plugin pages to UI Config: as the default page, and listed under Control or inside the Plugins entry.
// A plugin page is a menu entry with the id "<name>-asf-menu-link" that shows on the URL hash #<name>.
// Self-contained, so more than one plugin can carry the same block: the first one on the page does the work for all.
(() => {
	const root = document.documentElement;
	if (root.dataset.asfPluginMenu) return;
	root.dataset.asfPluginMenu = "1";
	const older = Boolean(root.dataset.asfMenuFolds); // another plugin's older block (menu groups that fold) runs already
	root.dataset.asfMenuFolds = "1"; // and one that loads later leaves the menu to this block

	const STORE = "asf-plugin-menu"; // { page, inside, open, last }, set on UI Config (page, inside) or by use (open, last)
	const TIME = 260;
	const EASE = "cubic-bezier(.4, 0, .2, 1)";
	const WIDE = ".app:not(.app--small-navigation)";
	const SMALL = ".app--small-navigation"; // icons only: no headings, and names pop out sideways, so nothing may scroll
	const GROUP = ".navigation-category:not(.navigation-category--pull-bottom)";
	const TITLE = ".navigation-category__title";
	const PAGE_LINK = ".side-navigation [id$='-asf-menu-link']";

	const style = document.createElement("style");
	style.textContent = `
		.side-navigation > .navigation-category--pull-bottom { flex: none; }
		${WIDE} .side-navigation { overflow: hidden; }
		${WIDE} .side-navigation > ${GROUP} { flex: 0 1 auto; min-height: 0; overflow: hidden auto; scrollbar-width: thin; scrollbar-color: var(--color-text-disabled) transparent; }
		${WIDE} .side-navigation > ${GROUP}:is([data-shut], [data-moving]) { flex: none; overflow: hidden; }
		${WIDE} .side-navigation > ${GROUP} > ${TITLE} { position: sticky; top: 0; z-index: 1; }
		${WIDE} .side-navigation > ${GROUP}[data-shut]:not([data-moving]) > :not(${TITLE}) { display: none !important; }
		${GROUP} > ${TITLE}[aria-expanded] { box-sizing: border-box; width: 100%; cursor: pointer; user-select: none; }
		${GROUP} > ${TITLE}[aria-expanded]:hover { color: var(--color-text-secondary); }
		${GROUP} > ${TITLE}[aria-expanded]:focus-visible, .asf-plugin-arrow:focus-visible { outline: 2px solid var(--color-theme); outline-offset: -2px; }
		${GROUP} > ${TITLE}[aria-expanded]::after, .asf-plugin-arrow::after { content: ""; flex: none; width: .4em; height: .4em; border: solid currentColor; border-width: 0 1.5px 1.5px 0; transform: rotate(45deg); transition: transform ${TIME}ms ${EASE}; }
		${GROUP} > ${TITLE}[aria-expanded]::after { margin: 0 .2em 0 auto; }
		${GROUP}[data-shut] > ${TITLE}::after, .asf-plugin-arrow[aria-expanded="false"]::after { transform: rotate(-45deg); }
		.asf-plugin-arrow { display: flex; align-items: center; align-self: stretch; margin: 0 -1.2em 0 auto; padding: 0 1.05em; border: 0; background: none; color: inherit; font: inherit; cursor: pointer; }
		.asf-plugin-list { overflow: hidden; }
		${WIDE} .asf-plugin-list[data-shut]:not([data-moving]) { display: none; }
		${WIDE} .asf-plugin-list .navigation-link { box-sizing: border-box; padding-left: 2.1em; }
		${SMALL} .side-navigation > ${GROUP} { display: flex; flex-direction: column; min-height: 0; }
		${SMALL} .side-navigation > ${GROUP} .navigation-link { flex: 0 1 2.9em; min-height: 1.4em; padding-block: 0; }
		${SMALL} .asf-plugin-list { display: contents; }
		${SMALL} .asf-plugin-arrow { display: none; }
		@media (prefers-reduced-motion: reduce) { ${GROUP} > ${TITLE}::after, .asf-plugin-arrow::after { transition: none !important; } }
	`;
	document.head.appendChild(style);

	let saved = {};
	try {
		saved = JSON.parse(localStorage.getItem(STORE)) || {};
		localStorage.removeItem("asf-menu-folds"); // the older block's choices
	} catch { /* no storage: ASF-ui's own settings need it too */ }
	function save(changes) {
		Object.assign(saved, changes);
		try {
			localStorage.setItem(STORE, JSON.stringify(saved));
		} catch { /* no storage */ }
	}

	// The plugin pages in the menu: name for the URL hash -> menu entry
	const pages = () => new Map([...document.querySelectorAll(PAGE_LINK)].map((link) => [link.id.slice(0, -"-asf-menu-link".length), link]));
	const isOn = (page) => location.hash === `#${page}` || location.hash.startsWith(`#${page}=`);

	// ---------- opening and closing ----------
	const calm = matchMedia("(prefers-reduced-motion: reduce)");
	const running = new Map(); // element -> its animation
	const heightOf = (element) => element.getBoundingClientRect().height;

	// Changes which elements are shut, then moves every height with the same timing, so nothing below them jumps
	function change(elements, isShut, animate) {
		const before = elements.map(heightOf);
		elements.forEach((element) => {
			if (running.has(element)) running.get(element).cancel();
			running.delete(element);
			element.removeAttribute("data-moving");
			element.toggleAttribute("data-shut", isShut(element));
		});
		if (!animate || calm.matches) return;
		const after = elements.map(heightOf);
		elements.forEach((element, index) => {
			if (Math.abs(before[index] - after[index]) < 1) return;
			element.setAttribute("data-moving", "");
			const move = element.animate([{ height: `${before[index]}px` }, { height: `${after[index]}px` }], { duration: TIME, easing: EASE });
			running.set(element, move);
			move.onfinish = () => {
				running.delete(element);
				element.removeAttribute("data-moving");
			};
		});
	}

	const groupsOf = (nav) => [...nav.children].filter((element) => element.matches(GROUP) && element.querySelector(TITLE));

	// Opens one group and shuts all others (or shuts them all, without a group)
	function openGroup(nav, open, animate) {
		const groups = groupsOf(nav);
		change(groups, (group) => group !== open, animate);
		for (const group of groups) {
			const title = group.querySelector(TITLE);
			title.setAttribute("role", "button");
			title.tabIndex = 0;
			title.setAttribute("aria-expanded", String(group === open));
		}
	}

	function openList(open, animate) {
		const list = document.querySelector(".asf-plugin-list");
		const arrow = document.querySelector(".asf-plugin-arrow");
		if (!list || !arrow) return;
		change([list], () => !open, animate);
		arrow.setAttribute("aria-expanded", String(open));
	}

	function onMenu(event) {
		const target = event.target;
		if (!target.closest || (event.type === "keydown" && event.key !== "Enter" && event.key !== " ")) return;
		const arrow = target.closest(".asf-plugin-arrow");
		if (arrow) {
			// The arrow sits in the Plugins link: neither ASF-ui nor a plugin may take this for a click on the link
			event.stopImmediatePropagation();
			if (event.type === "keydown") return; // the browser turns the key into a click
			event.preventDefault();
			const open = arrow.getAttribute("aria-expanded") !== "true";
			openList(open, true);
			save({ open });
			return;
		}
		const title = target.closest(`.side-navigation ${TITLE}[aria-expanded]`);
		if (!title) return;
		if (older) event.stopImmediatePropagation();
		const group = title.parentElement;
		if (!group.matches(GROUP)) return;
		if (event.type === "keydown") event.preventDefault();
		settled = true;
		openGroup(group.parentElement, group.hasAttribute("data-shut") ? group : null, true);
	}
	window.addEventListener("click", onMenu, true);
	window.addEventListener("keydown", onMenu, true);

	// ASF-ui draws the menu after logging in: start with the group of the page that is open. Plugin pages show on a hash
	// over another page, and their entries are in the first group.
	let settled = false; // the first group to show is decided, by the page or by a click
	function startMenu(nav) {
		if (older) document.querySelectorAll("style").forEach((element) => {
			if (element.textContent.includes("[data-folded]")) element.remove();
		});
		const groups = groupsOf(nav);
		if (groups.length < 2) return;
		const drawn = !groups.every((group) => group.querySelector(TITLE).hasAttribute("aria-expanded"));
		if (drawn) settled = false;
		if (settled) return;
		// The current page's entry is marked a moment after the menu is drawn
		const current = location.hash ? groups[0] : groups.find((group) => group.querySelector(".navigation-link--active"));
		if (current) settled = true;
		if (drawn || current) openGroup(nav, current || groups[0], false);
	}

	// ---------- plugin pages inside the Plugins entry ----------
	function placePages(nav) {
		if (!saved.inside) return;
		const links = [...pages()];
		const outside = links.filter(([, link]) => !link.closest(".asf-plugin-list"));
		if (outside.length === 0) return;
		let list = nav.querySelector(".asf-plugin-list");
		if (!list) {
			const plugins = nav.querySelector(".navigation-link[href$='/plugins']");
			if (!plugins) return;
			list = document.createElement("div");
			list.className = "asf-plugin-list";
			plugins.after(list);
			const arrow = document.createElement("button");
			arrow.type = "button";
			arrow.className = "asf-plugin-arrow";
			arrow.setAttribute("aria-label", "Plugin pages");
			plugins.appendChild(arrow);
		}
		list.append(...outside.map(([, link]) => link));
		openList(Boolean(saved.open) || links.some(([page]) => isOn(page)), false);
	}

	// ---------- default page ----------
	// ASF-ui picks its default page when it is opened at its root, and resets one it doesn't know to Bots. So a plugin page
	// is kept here, and opened over ASF-ui's own default page, which is also what shows once the plugin is gone.
	let waiting = null; // the plugin page to open, until its entry is in the menu
	(function findStartPage() {
		const opened = performance.getEntriesByType("navigation")[0];
		if (!opened) return;
		const base = `/${String(window.__BASE_PATH__ || "").replace(/^\/|\/$/g, "")}/`.replace("//", "/");
		const url = new URL(opened.name);
		const path = `${url.pathname.replace(/\/$/, "")}/`;
		if (url.hash || ![base, `${base}home/`, `${base}setup/`].includes(path)) return;
		let view = null;
		try {
			view = JSON.parse(localStorage.getItem("asf-ui:settings:default-view"));
		} catch { /* not set */ }
		waiting = saved.page || (view === "_last-visited-page" && saved.last) || null;
	})();
	const stopWaiting = () => { waiting = null; };
	window.addEventListener("pointerdown", stopWaiting, { capture: true, once: true });
	window.addEventListener("popstate", stopWaiting, { once: true });

	function openStartPage() {
		if (!waiting) return;
		const page = waiting;
		// Not before ASF-ui has opened a page from its menu (setup and welcome aren't in it)
		if (!pages().has(page) || !document.querySelector(".side-navigation .navigation-link--active")) return;
		stopWaiting();
		history.replaceState(history.state, "", `${location.pathname}${location.search}#${page}`);
		window.dispatchEvent(new PopStateEvent("popstate", { state: history.state }));
		const nav = document.querySelector(".side-navigation");
		openGroup(nav, pages().get(page).closest(GROUP), false);
		openList(true, false);
	}

	// For ASF-ui's "Last visited page", which only knows its own pages
	function rememberPage() {
		if (waiting) return;
		const last = [...pages().keys()].find(isOn) || null;
		if (last !== (saved.last || null)) save({ last });
	}
	window.addEventListener("hashchange", rememberPage);
	window.addEventListener("popstate", rememberPage);
	window.addEventListener("pagehide", rememberPage);

	// ---------- UI Config ----------
	// Both settings are saved with ASF-ui's own Save button, which then reloads the page
	let form = null; // { select, page, place, picked }: the Default page list on screen, and what is chosen in it
	const VALUE = "plugin:";

	function addSettings() {
		const select = document.querySelector("main select#defaultView");
		const links = select ? pages() : null;
		if (!select || links.size === 0) {
			form = null;
			return;
		}
		if (!form || form.select !== select) form = { select, page: links.has(saved.page) ? saved.page : null, place: null, picked: false };

		for (const [page, link] of links) {
			if ([...select.options].some((option) => option.value === VALUE + page)) continue;
			const option = document.createElement("option");
			option.value = VALUE + page;
			option.textContent = link.querySelector(".navigation-link__name").textContent.trim();
			const added = [...select.options].filter((other) => other.value.startsWith(VALUE)).pop();
			(added || select.options[0]).after(option);
		}
		// ASF-ui puts its own choice back when it redraws the list
		if (form.page && select.value !== VALUE + form.page) select.value = VALUE + form.page;

		const row = select.closest(".form-item");
		if (!row || document.getElementById("asfPluginPlace")) return;
		const copy = row.cloneNode(true);
		const place = copy.querySelector("select");
		place.id = place.name = "asfPluginPlace";
		place.replaceChildren(new Option("Under Control", "control"), new Option("Inside Plugins", "inside"));
		place.value = (form.place || (saved.inside ? "inside" : "control"));
		place.addEventListener("change", () => { form.place = place.value; });
		const label = copy.querySelector(".form-item__label");
		if (label) label.firstChild.textContent = "Plugin pages ";
		const help = copy.querySelector(".form-item__description");
		if (help) {
			(help.firstElementChild || help).textContent = "Decide where the side menu lists the pages that plugins add.";
			help.style.display = "none";
			const icon = copy.querySelector(".form-item__description-icon");
			if (icon) icon.addEventListener("click", () => { help.style.display = help.style.display ? "" : "none"; });
		}
		row.after(copy);
	}

	window.addEventListener("change", (event) => {
		if (!form || event.target !== form.select) return;
		const value = form.select.value;
		form.picked = true;
		form.page = value.startsWith(VALUE) ? value.slice(VALUE.length) : null;
		if (form.page) event.stopImmediatePropagation(); // ASF-ui keeps its own page, to fall back on
	}, true);

	window.addEventListener("click", (event) => {
		if (!form || !event.target.closest || !event.target.closest("main .button--confirm")) return;
		if (form.picked) save({ page: form.page }); // else a page whose plugin isn't here now stays chosen
		if (form.place) save({ inside: form.place === "inside", open: form.place === "inside" });
	}, true);

	// ---------- keeping up with ASF-ui ----------
	function apply() {
		const nav = document.querySelector(".side-navigation");
		if (!nav) return;
		startMenu(nav);
		placePages(nav);
		openStartPage();
		rememberPage();
		addSettings();
	}
	let queued = false;
	new MutationObserver(() => {
		if (queued) return;
		queued = true;
		requestAnimationFrame(() => {
			queued = false;
			try {
				apply();
			} catch { /* leave ASF-ui alone */ }
		});
	}).observe(document.body, { childList: true, subtree: true });
	try {
		apply();
	} catch { /* leave ASF-ui alone */ }
})();

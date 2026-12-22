"use strict";

// SAM for ASF: talks to the plugin's /Api/SAM endpoints on the same ASF IPC server.
(() => {
	const $ = (id) => document.getElementById(id);
	const API = "../Api/SAM";
	// Must match the plugin DLL's version (checked by the build); a mismatch means www and the DLL were copied from different builds
	const PAGE_VERSION = "6.1.0.13";
	const STORE_PASSWORD = "sam-ipc-password";
	const STORE_BOT = "sam-bot";
	const STORE_GAME_SORT = "sam-game-sort";
	const STORE_HIDE_COMPLETE = "sam-hide-complete";
	// On unless switched off, so only "0" is stored
	const STORE_HIDE_NO_ACHIEVEMENTS = "sam-hide-no-achievements";
	const STORE_GROUP_BY_SET = "sam-group-by-dlc";
	const STORE_SCHEDULES_SHOW = "sam-schedules-show"; // "" for all bots, or one bot's name
	const STORE_GAMES = "sam-games:"; // + bot name: that bot's last games list, shown at once on the next visit
	const GAMES_FORMAT = 1; // bump when the saved shape changes; older saves are then ignored
	const GAME_SORTS = ["name-asc", "name-desc", "progress-desc", "progress-asc"];
	// ASF-ui keeps its settings in the same origin's localStorage, JSON encoded, under "asf-ui:<key>"
	const ASF_UI_PASSWORD = "asf-ui:ipc-password";

	const params = new URLSearchParams(location.search);
	const EMBEDDED = params.get("embedded") === "1" && window.parent !== window;
	const REQUESTED_BOT = params.get("bot");

	const state = {
		bots: [],
		bot: null,
		games: [],
		gamesLoading: false, // no list yet: placeholders show
		gamesRefreshing: false, // showing the saved list while a fresh one loads
		gamesNote: "", // why the list shown may be out of date
		game: null, // { appID, name, achievements, stats }
		achFilter: "all",
		achChanges: new Map(), // apiName -> desired unlocked
		statChanges: new Map(), // name -> desired value
		committed: false, // sent to Steam, but still listed as pending until the game reloads
		tab: "achievements",
		view: "games"
	};

	// ---------- storage (may be unavailable) ----------
	function load(key) {
		try { return localStorage.getItem(key); } catch { return null; }
	}

	function save(key, value) {
		try {
			if (value === null) localStorage.removeItem(key); else localStorage.setItem(key, value);
		} catch { /* ignore */ }
	}

	// ---------- API ----------
	async function api(path, options = {}, retried = false) {
		const headers = { "Accept": "application/json" };
		// Our own saved password first, else the one ASF-ui saved; we only ask when both are missing or rejected
		const password = load(STORE_PASSWORD) || asfUiPassword();
		if (password) headers["Authentication"] = password;
		if (options.body !== undefined) headers["Content-Type"] = "application/json";

		const response = await fetch(`${API}${path}`, {
			method: options.method || "GET",
			cache: "no-store",
			headers,
			body: options.body !== undefined ? JSON.stringify(options.body) : undefined
		});

		if ((response.status === 401 || response.status === 403) && !retried) {
			if (response.status === 403) save(STORE_PASSWORD, null);
			if (await askPassword(response.status === 403)) return api(path, options, true);
			throw new Error("IPC password required.");
		}

		let json = null;
		try { json = await response.json(); } catch { /* not JSON */ }

		if (!response.ok || !json || json.Success === false) {
			throw new Error((json && json.Message) || `Request failed (HTTP ${response.status}).`);
		}

		return json;
	}

	function askPassword(wrong) {
		return new Promise((resolve) => {
			const dialog = $("password-dialog");
			dialog.querySelector("p").textContent = wrong
				? "That password was rejected. Too many wrong attempts make ASF block this IP for a while."
				: "ASF asks for its IPC password. It's stored in this browser only.";
			$("password").value = "";
			dialog.returnValue = "";
			dialog.addEventListener("close", () => {
				const ok = dialog.returnValue === "ok" && $("password").value.length > 0;
				if (ok) save(STORE_PASSWORD, $("password").value);
				resolve(ok);
			}, { once: true });
			dialog.showModal();
		});
	}

	function asfUiPassword() {
		const raw = load(ASF_UI_PASSWORD);
		if (!raw) return null;
		try {
			const value = JSON.parse(raw);
			return typeof value === "string" && value ? value : null;
		} catch {
			return raw;
		}
	}

	// ---------- look like ASF-ui ----------
	// theme.js (loaded in <head>) has already applied ASF-ui's theme and keeps following it
	if (EMBEDDED) document.body.classList.add("embedded");
	// ---------- icons (ASF-ui's Font Awesome set, see icons.js) ----------
	function icon(name) {
		const span = document.createElement("span");
		span.className = "icon";
		const data = window.SAM_ICONS && window.SAM_ICONS[name];
		if (data) {
			const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
			svg.setAttribute("viewBox", `0 0 ${data[0]} ${data[1]}`);
			svg.setAttribute("aria-hidden", "true");
			const path = document.createElementNS("http://www.w3.org/2000/svg", "path");
			path.setAttribute("d", data[2]);
			svg.appendChild(path);
			span.appendChild(svg);
		}
		return span;
	}

	// ASF-ui style tooltips for everything with a title (including rows and buttons created later)
	if (window.SamTooltip) window.SamTooltip.enable("[title], [data-tooltip]");

	for (const placeholder of document.querySelectorAll(".icon[data-icon]")) {
		placeholder.replaceWith(icon(placeholder.dataset.icon));
	}

	// ---------- UI helpers ----------
	let toastTimer = 0;

	function toast(message, isError = false) {
		const el = $("toast");
		el.textContent = message;
		el.classList.toggle("error", isError);
		el.hidden = false;
		clearTimeout(toastTimer);
		toastTimer = setTimeout(() => { el.hidden = true; }, isError ? 8000 : 4000);
	}

	function el(tag, props = {}, ...children) {
		const node = document.createElement(tag);
		for (const [key, value] of Object.entries(props)) {
			if (key === "class") node.className = value;
			else if (key.startsWith("on")) node.addEventListener(key.slice(2), value);
			else if (value !== undefined && value !== null && value !== false) node.setAttribute(key, value === true ? "" : value);
		}
		for (const child of children) {
			if (child !== null && child !== undefined) node.append(child);
		}
		return node;
	}

	const headerImage = (appID) => `https://cdn.cloudflare.steamstatic.com/steam/apps/${appID}/header.jpg`;
	// Steam's newer store asset address, for games whose art isn't at the classic one
	const headerImageAlt = (appID) => `https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/${appID}/header.jpg`;

	// Pictures that don't give up after one failure: each address in turn, the last one after a pause (CDN hiccups
	// while many images load at once). onGiveUp runs when all of them failed.
	const ART_RETRY_MS = 2000;

	function loadArt(img, urls, onGiveUp) {
		let attempt = 0;
		let waiting = false;
		const onError = () => {
			// Only the latest loadArt for this image counts (the game page's logo and achievement icons are reused),
			// and errors while a retry is pending don't use up attempts
			if (img.onerror !== onError || waiting) return;
			attempt++;
			if (attempt >= urls.length) {
				if (onGiveUp) onGiveUp();
				return;
			}
			const next = urls[attempt];
			if (attempt < urls.length - 1) {
				img.src = next;
				return;
			}
			waiting = true;
			setTimeout(() => {
				waiting = false;
				if (img.onerror === onError) img.src = next;
			}, ART_RETRY_MS);
		};
		img.onerror = onError;
		img.src = urls[0];
	}

	// ---------- pictures on a letter tile ----------
	// Every game picture (grid cards, the game page's logo, schedule rows) and achievement icon sits on a tile with
	// the game's or achievement's initial. The tile shows at once; the picture fades in over it when it arrives (at once
	// if the browser has it cached). If Steam has no picture, the tile simply stays. Pictures that failed are remembered,
	// here and between visits, so their tile shows without trying Steam again; they get a quiet re-check now and then,
	// and if the picture loads then, it fades in and is forgotten.
	const STORE_ART_MISSING = "sam-art-missing"; // { AppID: time its art last failed }
	const STORE_ICON_MISSING = "sam-icon-missing"; // { icon address: time it last failed }
	const ART_RETRY_AFTER = 60000; // failed on this visit: try again when the picture is next shown, this long after
	const ART_RECHECK_AFTER = 24 * 60 * 60 * 1000; // failed on an earlier visit: try again after a day
	const ART_FORGET_AFTER = 30 * 24 * 60 * 60 * 1000; // not re-checked for this long (gone): drop the entry
	const ART_INSTANT_MS = 80; // a picture that arrives this quickly came from the cache: no fade

	// Pictures known to be missing, saved under storeKey: key -> { at, earlier }; earlier: from an earlier visit
	function missingList(storeKey) {
		const entries = new Map();
		let saveTimer = 0;
		let saved = null;
		try { saved = JSON.parse(load(storeKey) || "null"); } catch { /* unreadable: start over */ }
		const now = Date.now();
		if (saved && typeof saved === "object") {
			for (const [key, at] of Object.entries(saved)) {
				if (typeof at === "number" && now - at < ART_FORGET_AFTER) entries.set(key, { at, earlier: true });
			}
		}
		// Batched: a grid full of failures writes once
		const persist = () => {
			clearTimeout(saveTimer);
			saveTimer = setTimeout(() => {
				const rows = {};
				for (const [key, { at }] of entries) rows[key] = at;
				save(storeKey, entries.size ? JSON.stringify(rows) : null);
			}, 1000);
		};
		return {
			due(key) {
				const missing = entries.get(key);
				return !missing || Date.now() - missing.at > (missing.earlier ? ART_RECHECK_AFTER : ART_RETRY_AFTER);
			},
			failed(key) {
				entries.set(key, { at: Date.now(), earlier: false });
				persist();
			},
			loaded(key) {
				if (entries.delete(key)) persist();
			}
		};
	}

	const artMissing = missingList(STORE_ART_MISSING);
	const iconMissing = missingList(STORE_ICON_MISSING);

	const initial = (name) => ((name || "").match(/[\p{L}\p{N}]/u) || ["?"])[0].toUpperCase();

	// An empty tile; showArt puts a picture on it. size: "card", "logo", "row" or "icon"
	function artTile(name, size, lazy = false) {
		return el("span", { class: `sam-art sam-art--${size}` },
			el("i", { class: "sam-art__letter", "aria-hidden": "true" }, initial(name)),
			el("img", { alt: "", loading: lazy ? "lazy" : null }));
	}

	function gameArt(appID, name, size, lazy = false) {
		const art = artTile(name, size, lazy);
		art.dataset.appid = appID;
		showArt(art, { missing: artMissing, key: String(appID), urls: [headerImage(appID), headerImageAlt(appID), headerImage(appID)] });
		return art;
	}

	// Ask Steam for the picture, unless there's none or it's known to be missing and not due for a re-check.
	// source: { missing (a missingList), key (null: no picture), urls (tried in turn), grey (an address shown greyed when
	// another of urls loads instead) }. art.dataset.art: "loading", "loaded" or "missing" (the tile stays)
	function showArt(art, source) {
		art.samArt = source;
		const img = art.querySelector("img");
		if (!source.key || !source.missing.due(source.key)) {
			img.onload = img.onerror = null;
			img.removeAttribute("src");
			art.dataset.art = "missing";
			return;
		}
		// A picture swapped for another (an achievement's colour and grey icons) stays until the new one arrives,
		// then the new one fades up from it, so the letter never shows in between
		const swapping = art.dataset.art === "loaded";
		if (!swapping) art.dataset.art = "loading";
		let started = performance.now();
		const onLoad = () => {
			if (img.onload !== onLoad) return;
			// Still showing the picture it replaces: no tile fade, the new picture fades up from the old one instead
			const replacing = swapping && art.dataset.art === "loaded";
			art.classList.toggle("sam-art--instant", replacing || performance.now() - started < ART_INSTANT_MS);
			art.classList.toggle("sam-art--grey", Boolean(source.grey) && img.getAttribute("src") !== source.grey);
			const fade = replacing && art.isConnected && !reducedMotion();
			art.dataset.art = "loaded";
			if (fade) img.animate([{ opacity: .35 }, { opacity: 1 }], MOTION);
			source.missing.loaded(source.key);
		};
		img.onload = onLoad;
		// A picture that only came on a later attempt wasn't the cache answering; a failed one mustn't show as broken
		img.addEventListener("error", () => {
			if (img.onload !== onLoad) return;
			started = -Infinity;
			art.dataset.art = "loading";
		}, { once: true });
		loadArt(img, source.urls, () => {
			art.dataset.art = "missing";
			source.missing.failed(source.key);
		});
	}

	// Reused art (a card kept between renders): re-check it if it's missing and due
	function refreshArt(art) {
		if (art.dataset.art === "missing" && art.samArt) showArt(art, art.samArt);
	}

	// An achievement's icon: colour when unlocked, grey when locked. A missing grey icon falls back to the colour one,
	// greyed by CSS
	function showIcon(art, achievement, unlocked) {
		const colour = achievement.IconUrl || null;
		const grey = unlocked ? null : (achievement.IconGrayUrl || null);
		const key = grey || colour;
		const current = art.samArt;
		if (current && current.key === key && art.dataset.art !== "missing") return;
		if (current && current.key === key && key && !iconMissing.due(key)) return;
		showArt(art, { missing: iconMissing, key, grey, urls: grey && colour ? [grey, colour, colour] : [key, key] });
	}

	const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

	// Steam can take a moment before a read reflects a write we just made
	const SETTLE_MS = 1500;

	function busy(on) {
		document.body.style.cursor = on ? "progress" : "";
	}

	// ---------- loading placeholders ----------
	// Grey "bones" in the shape of the real content, with a shimmer (static under prefers-reduced-motion).
	// The list is marked aria-busy until real content replaces them; the text next to it says what's loading.
	const bone = (cls) => el("i", { class: `sam-bone ${cls}` });

	const skeletons = {
		card: () => el("div", { class: "card sam-skeleton" },
			bone("sam-bone--image"),
			el("span", {}, bone("sam-bone--line"), bone("sam-bone--line sam-bone--short"))),
		row: () => el("li", { class: "row sam-skeleton" },
			bone("sam-bone--icon"),
			el("div", { class: "text" }, bone("sam-bone--line"), bone("sam-bone--line sam-bone--short"))),
		wideRow: () => el("li", { class: "row sam-skeleton" },
			bone("sam-bone--header"),
			el("div", { class: "text" }, bone("sam-bone--line"), bone("sam-bone--line sam-bone--short")))
	};

	function showSkeleton(list, kind, count) {
		list.setAttribute("aria-busy", "true");
		const rows = Array.from({ length: count }, skeletons[kind]);
		for (const row of rows) row.setAttribute("aria-hidden", "true");
		list.replaceChildren(...rows);
	}

	// Replace a list's content and clear its loading state
	function fill(list, ...children) {
		list.removeAttribute("aria-busy");
		list.replaceChildren(...children);
	}

	// Like fill, but rows already in place stay in the page, so their CSS transitions (a box being ticked) carry on;
	// only rows that are new, gone or out of order are moved
	function syncChildren(list, children) {
		list.removeAttribute("aria-busy");
		const keep = new Set(children);
		for (const child of [...list.children]) if (!keep.has(child)) child.remove();
		children.forEach((child, index) => {
			if (list.children[index] !== child) list.insertBefore(child, list.children[index] || null);
		});
	}

	function loadingText(target, text) {
		const spinner = icon("spinner");
		spinner.classList.add("sam-spin");
		target.replaceChildren(spinner, text);
	}

	// ---------- bots ----------
	async function loadBots() {
		const json = await api("/Bots");
		state.bots = json.Result || [];
		const select = $("bot");
		select.replaceChildren(...state.bots.map((bot) =>
			el("option", { value: bot.Name, disabled: !bot.Connected }, bot.Connected ? bot.Name : `${bot.Name} (offline)`)));

		forgetRemovedBots();

		const remembered = REQUESTED_BOT || load(STORE_BOT);
		const pick = state.bots.find((bot) => bot.Name === remembered && bot.Connected) || state.bots.find((bot) => bot.Connected);
		state.bot = pick ? pick.Name : null;
		if (state.bot) select.value = state.bot;

		if (!state.bot) {
			$("games-status").textContent = state.bots.length ? "No connected bots." : "ASF has no bots.";
		}
	}

	// ---------- games ----------
	// Only the latest request may fill the grid (switching bots while a library loads)
	let gamesRequest = 0;

	async function loadGames() {
		const request = ++gamesRequest;
		settleAnimations();
		cardCache.clear();
		forgetPrefetches();
		$("n-complete").textContent = "";
		state.games = [];
		state.gamesLoading = false;
		state.gamesRefreshing = false;
		state.gamesNote = "";
		renderOverall();
		if (!state.bot) {
			fill($("games"));
			busy(false);
			return;
		}
		const bot = state.bot;
		const saved = readSavedGames(bot);
		if (saved) {
			// Last visit's list right away; the fresh one replaces it in place when it arrives
			state.games = saved.games;
			state.gamesRefreshing = true;
			renderGames();
		} else {
			state.gamesLoading = true;
			loadingText($("games-status"), "Loading games…");
			showSkeleton($("games"), "card", 12);
		}
		busy(true);
		try {
			const json = await api(`/${encodeURIComponent(bot)}/Games`);
			if (request !== gamesRequest) return;
			const fresh = json.Result || [];
			saveGames(bot, fresh);
			replaceGames(fresh);
		} catch (error) {
			if (request !== gamesRequest) return;
			state.gamesLoading = false;
			state.gamesRefreshing = false;
			if (saved) {
				// Keep showing the saved list, and say how old it is
				state.gamesNote = `list from ${savedTime(saved.savedAt)}, couldn't update: ${error.message}`;
				renderGames();
			} else {
				fill($("games"));
				$("games-status").textContent = error.message;
			}
		} finally {
			if (request === gamesRequest) busy(false);
		}
	}

	// Swap in a fresh list. Only cards whose game changed are rebuilt, so the grid updates in place.
	function replaceGames(fresh) {
		const before = new Map(state.games.map((game) => [game.AppID, game]));
		for (const game of fresh) {
			const old = before.get(game.AppID);
			if (old && !sameGame(old, game)) cardCache.delete(game.AppID);
		}
		state.games = fresh;
		state.gamesLoading = false;
		state.gamesRefreshing = false;
		state.gamesNote = "";
		renderGames();
	}

	const sameGame = (a, b) => a.Name === b.Name && (a.Unlocked ?? null) === (b.Unlocked ?? null)
		&& (a.Total ?? null) === (b.Total ?? null) && (a.Percentage ?? null) === (b.Percentage ?? null);

	// After a game loads (or a commit, reset or scheduled unlock reloads it), its achievements are the latest word on
	// its progress: update its card and the saved list, so neither goes back to an old percentage
	function noteProgress(appID, achievements) {
		const game = state.games.find((candidate) => candidate.AppID === appID);
		if (!game || achievements.length === 0) return;
		const unlocked = achievements.filter((achievement) => achievement.Unlocked).length;
		const total = achievements.length;
		if (game.Unlocked === unlocked && game.Total === total) return;
		const updated = { ...game, Unlocked: unlocked, Total: total, Percentage: 100 * unlocked / total };
		state.games = state.games.map((candidate) => candidate === game ? updated : candidate);
		cardCache.delete(appID);
		if (!state.gamesLoading && !state.gamesRefreshing) saveGames(state.bot, state.games);
		renderGames();
	}

	// ---------- saved games lists ----------
	// One entry per bot: { v, savedAt, games: [[AppID, Name, Unlocked, Total, Percentage], ...] }, about 60 bytes a game.
	// Storage may be full or unavailable: then lists simply aren't saved, and every visit loads from Steam as before.
	function readSavedGames(bot) {
		try {
			const saved = JSON.parse(load(STORE_GAMES + bot) || "null");
			if (!saved || saved.v !== GAMES_FORMAT || !Array.isArray(saved.games)) return null;
			const games = saved.games.map(([AppID, Name, Unlocked, Total, Percentage]) => ({ AppID, Name, Unlocked, Total, Percentage }));
			return { savedAt: saved.savedAt, games };
		} catch {
			return null;
		}
	}

	function saveGames(bot, games) {
		const rows = games.map((game) => [game.AppID, game.Name, game.Unlocked ?? null, game.Total ?? null, game.Percentage ?? null]);
		save(STORE_GAMES + bot, JSON.stringify({ v: GAMES_FORMAT, savedAt: Date.now(), games: rows }));
	}

	function forgetRemovedBots() {
		try {
			const known = new Set(state.bots.map((bot) => STORE_GAMES + bot.Name));
			for (let i = localStorage.length - 1; i >= 0; i--) {
				const key = localStorage.key(i);
				if (key && key.startsWith(STORE_GAMES) && !known.has(key)) localStorage.removeItem(key);
			}
		} catch { /* storage unavailable */ }
	}

	// "14:05" for today, else date and time
	function savedTime(savedAt) {
		const date = new Date(savedAt);
		const today = date.toDateString() === new Date().toDateString();
		return today ? date.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" }) : date.toLocaleString([], { dateStyle: "medium", timeStyle: "short" });
	}

	const isComplete = (game) => typeof game.Percentage === "number" && game.Percentage >= 100;
	// Steam's progress says this game has no achievements (free licences, tools and other apps are listed too)
	const hasNoAchievements = (game) => game.Total === 0;

	// Cards are built once per library load and reused, so the hide animation can move the same elements
	const cardCache = new Map(); // AppID -> card

	function gameCard(game) {
		let card = cardCache.get(game.AppID);
		if (card) {
			// Missing art gets another go when the card is reused a while later (a re-render, the saved list's refresh)
			refreshArt(card.querySelector(".sam-art"));
			return card;
		}
		const known = typeof game.Percentage === "number";
		const percent = known ? Math.floor(game.Percentage) : null;
		const detail = known ? `AppID ${game.AppID} · ${game.Unlocked} of ${game.Total} achievements`
			: hasNoAchievements(game) ? `AppID ${game.AppID} · No achievements` : `AppID ${game.AppID}`;
		card = el("button", { class: "card", type: "button", "data-appid": game.AppID, onclick: () => openGame(game.AppID, game.Name) },
			gameArt(game.AppID, game.Name, "card", true),
			known ?el("b", { class: percent >= 100 ? "sam-progress complete" : "sam-progress", title: `${game.Unlocked} of ${game.Total} achievements` }, `${percent}%`) : null,
			el("span", {}, game.Name, el("small", {}, detail)));
		cardCache.set(game.AppID, card);
		return card;
	}

	const hidingComplete = () => $("hide-complete").getAttribute("aria-pressed") === "true";

	function setHideComplete(on) {
		const button = $("hide-complete");
		button.setAttribute("aria-pressed", String(on));
		button.querySelector(".icon").replaceWith(icon(on ? "eye-slash" : "eye"));
	}

	const hidingNoAchievements = () => $("hide-no-achievements").getAttribute("aria-pressed") === "true";

	function setHideNoAchievements(on) {
		$("hide-no-achievements").setAttribute("aria-pressed", String(on));
	}

	// animate: slide the grid into its new layout (the hide completed toggle, a sort change); otherwise it changes at once
	function renderGames(animate = false) {
		renderOverall();
		const grid = $("games");
		const before = animate && !reducedMotion() ? captureLayout(grid) : null;
		settleAnimations();
		const query = $("game-search").value.trim().toLowerCase();
		const isAppID = /^\d+$/.test(query);
		$("open-appid").hidden = !isAppID;
		// Keep the placeholders until the library arrives
		if (state.gamesLoading) return;

		const matches = query
			? state.games.filter((game) => game.Name.toLowerCase().includes(query) || String(game.AppID) === query)
			: state.games;

		// Hide finished games and games Steam reports without achievements, but never one searched for by its exact
		// AppID. Games with unknown progress stay visible.
		const hideComplete = hidingComplete();
		const hideNone = hidingNoAchievements();
		let hiddenComplete = 0;
		let hiddenNone = 0;
		const shown = matches.filter((game) => {
			if (String(game.AppID) === query) return true;
			if (hideComplete && isComplete(game)) {
				hiddenComplete++;
				return false;
			}
			if (hideNone && hasNoAchievements(game)) {
				hiddenNone++;
				return false;
			}
			return true;
		});
		shown.sort(compareGames($("game-sort").value));

		const hiddenParts = [];
		if (hiddenComplete) hiddenParts.push(`${hiddenComplete} completed`);
		if (hiddenNone) hiddenParts.push(`${hiddenNone} without achievements`);
		let status = `${shown.length} of ${state.games.length} games${hiddenParts.length ? ` (${hiddenParts.join(", ")} hidden)` : ""}`;
		if (state.gamesNote) status += ` · ${state.gamesNote}`;
		if (state.gamesRefreshing) loadingText($("games-status"), `${status} · updating…`);
		else $("games-status").textContent = status;
		$("n-complete").textContent = state.games.filter(isComplete).length || "";
		$("n-no-achievements").textContent = state.games.filter(hasNoAchievements).length || "";

		// Re-rendering (a refresh arriving, say) mustn't drop keyboard focus from the card it was on
		const focused = grid.contains(document.activeElement) ? document.activeElement : null;
		fill(grid, ...shown.map(gameCard));
		if (focused && focused.isConnected) focused.focus({ preventScroll: true });
		if (before) playLayoutChange(grid, before);
	}

	// The bot's whole library, in the title box: every game with achievements whose progress is known, hidden ones too
	let ringFilled = false; // the ring fills from empty the first time only

	function renderOverall() {
		const known = state.games.filter((game) => game.Total > 0 && typeof game.Unlocked === "number");
		$("overall").hidden = state.view !== "games" || known.length === 0;
		if (known.length === 0) return;

		const unlocked = known.reduce((sum, game) => sum + game.Unlocked, 0);
		const total = known.reduce((sum, game) => sum + game.Total, 0);
		const share = 100 * unlocked / total;
		$("overall-percent").textContent = `${Math.floor(share)}%`;
		$("overall-unlocked").textContent = unlocked.toLocaleString();
		$("overall-total").textContent = total.toLocaleString();
		$("overall-complete").textContent = known.filter(isComplete).length.toLocaleString();
		$("overall-games").textContent = known.length.toLocaleString();

		const ring = $("overall-ring");
		ring.classList.toggle("empty", unlocked === 0);
		ring.style.strokeDasharray = `${share} 100`;
		if (!ringFilled && !$("overall").hidden) {
			ringFilled = true;
			if (!reducedMotion()) ring.animate([{ strokeDasharray: "0 100" }, { strokeDasharray: `${share} 100` }], { duration: 700, easing: MOTION.easing });
		}
	}

	// ---------- grid animation (FLIP: measure, change, then animate from the old place to the new one) ----------
	// Only cards on screen or close to it are measured and animated, so a big library stays cheap.
	const MOTION = { duration: 250, easing: "cubic-bezier(.2, 0, 0, 1)" };
	const running = []; // { animation, cleanup }

	const reducedMotion = () => window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;
	const onScreen = (rect) => rect.width > 0 && rect.bottom > -100 && rect.top < window.innerHeight + 100;

	function captureLayout(grid) {
		const rects = new Map();
		for (const card of grid.children) {
			const rect = card.getBoundingClientRect(); // includes a running animation, so a second click carries on from there
			if (!card.classList.contains("sam-leaving") && onScreen(rect)) rects.set(card, rect);
		}
		return rects;
	}

	function track(animation, cleanup) {
		const entry = { animation, cleanup };
		running.push(entry);
		animation.onfinish = () => {
			if (cleanup) cleanup();
			running.splice(running.indexOf(entry), 1);
		};
	}

	// End every animation at once: leaving cards go, moved cards sit in their places
	function settleAnimations() {
		for (const { animation, cleanup } of running.splice(0)) {
			animation.cancel();
			if (cleanup) cleanup();
		}
	}

	// A list rebuilt from new elements (the schedules list) gives them a data-key: a new element takes the place of the
	// old one with the same key, so it slides instead of one fading out and another fading in
	function playLayoutChange(grid, before) {
		const box = grid.getBoundingClientRect();
		const byKey = new Map();
		for (const [card, rect] of before) if (card.dataset.key) byKey.set(card.dataset.key, rect);
		const kept = new Set();

		// Cards that stay or come back: slide from where they were, or fade in if they weren't on screen
		for (const card of grid.children) {
			const now = card.getBoundingClientRect();
			let was = before.get(card);
			if (!was && card.dataset.key && byKey.has(card.dataset.key)) {
				was = byKey.get(card.dataset.key);
				kept.add(card.dataset.key);
			}
			if (was) {
				const dx = was.left - now.left, dy = was.top - now.top;
				if (dx || dy) track(card.animate([{ transform: `translate(${dx}px, ${dy}px)` }, { transform: "none" }], MOTION));
			} else if (onScreen(now)) {
				track(card.animate([{ opacity: 0, transform: "scale(.92)" }, { opacity: 1, transform: "none" }], MOTION));
			}
		}

		// Cards that left: put them back where they were, on top of the grid, and fade them out
		for (const [card, was] of before) {
			if (card.parentNode === grid || kept.has(card.dataset.key)) continue;
			card.classList.add("sam-leaving");
			card.setAttribute("aria-hidden", "true");
			card.tabIndex = -1;
			Object.assign(card.style, {
				left: `${was.left - box.left}px`, top: `${was.top - box.top}px`,
				width: `${was.width}px`, height: `${was.height}px`
			});
			grid.append(card);
			// Held at the end (fill) until removed, then cancelled: the same card is reused if it's shown again
			const fade = card.animate([{ opacity: 1, transform: "none" }, { opacity: 0, transform: "scale(.92)" }], { ...MOTION, fill: "forwards" });
			track(fade, () => {
				fade.cancel();
				card.remove();
				card.classList.remove("sam-leaving");
				card.removeAttribute("aria-hidden");
				card.removeAttribute("tabindex");
				card.removeAttribute("style");
			});
		}
	}

	// Name sorts are case-insensitive. Achievement sorts put games with a known percentage first
	// (ties by name), then games without one (no achievements, or Steam didn't say) by name.
	const nameCollator = new Intl.Collator(undefined, { sensitivity: "base", numeric: true });
	function compareGames(sort) {
		const byName = (a, b) => nameCollator.compare(a.Name, b.Name) || a.AppID - b.AppID;
		switch (sort) {
			case "name-desc":
				return (a, b) => byName(b, a);
			case "progress-desc":
			case "progress-asc": {
				const direction = sort === "progress-desc" ? -1 : 1;
				return (a, b) => {
					const knownA = typeof a.Percentage === "number";
					const knownB = typeof b.Percentage === "number";
					if (knownA !== knownB) return knownA ? -1 : 1;
					if (knownA && a.Percentage !== b.Percentage) return direction * (a.Percentage - b.Percentage);
					return byName(a, b);
				};
			}
			default:
				return byName;
		}
	}

	// ---------- prefetching a game ----------
	// Resting the pointer on a card (or focusing it) for a moment starts loading that game, so opening it is instant.
	// A quick sweep across the grid starts nothing (the delay), at most one prefetch runs at a time, and results are
	// kept briefly for the last few games only. Pressing a card starts at once (no hover on touch screens).
	const PREFETCH_DELAY = 150; // ms resting on a card
	const PREFETCH_TTL = 60000; // ms a result stays usable
	const PREFETCH_KEEP = 5; // games kept
	const prefetches = new Map(); // "<bot>/<appID>" -> { at, promise, data }, oldest first
	let prefetchWanted = null; // the card the pointer or focus is on
	let prefetchTimer = 0;
	let prefetchRunning = false;

	const prefetchKey = (appID) => `${state.bot}/${appID}`;

	function freshPrefetch(appID) {
		const key = prefetchKey(appID);
		const entry = prefetches.get(key);
		if (entry && Date.now() - entry.at > PREFETCH_TTL) {
			prefetches.delete(key);
			return null;
		}
		return entry || null;
	}

	// Used once: the game then has its own data, and any later reload asks Steam
	function takePrefetch(appID) {
		const entry = freshPrefetch(appID);
		if (entry) prefetches.delete(prefetchKey(appID));
		return entry;
	}

	function forgetPrefetch(appID) {
		prefetches.delete(prefetchKey(appID));
	}

	function forgetPrefetches() {
		prefetches.clear();
		prefetchWanted = null;
		clearTimeout(prefetchTimer);
	}

	function wantPrefetch(appID, delay = PREFETCH_DELAY) {
		if (appID === prefetchWanted && delay > 0) return; // still on the same card
		prefetchWanted = appID;
		clearTimeout(prefetchTimer);
		prefetchTimer = setTimeout(runPrefetch, delay);
	}

	function dropPrefetchWish(appID) {
		if (prefetchWanted !== appID) return;
		prefetchWanted = null;
		clearTimeout(prefetchTimer);
	}

	function runPrefetch() {
		const appID = prefetchWanted;
		if (appID === null || prefetchRunning || !state.bot || state.view !== "games" || freshPrefetch(appID)) return;
		prefetchRunning = true;
		const key = prefetchKey(appID);
		const entry = { at: Date.now(), data: null, promise: null };
		entry.promise = api(`/${encodeURIComponent(state.bot)}/Games/${appID}`).then((json) => {
			entry.data = json;
			return json;
		});
		prefetches.set(key, entry);
		while (prefetches.size > PREFETCH_KEEP) prefetches.delete(prefetches.keys().next().value);
		entry.promise.catch(() => {
			if (prefetches.get(key) === entry) prefetches.delete(key);
		}).finally(() => {
			prefetchRunning = false;
			// The pointer moved on to another card while this one loaded: that one is next
			if (prefetchWanted !== null && prefetchWanted !== appID) runPrefetch();
		});
	}

	// The grid's cards (not placeholders, not a card fading out) report where the pointer and focus are
	function cardAppID(target) {
		const card = target && target.closest ? target.closest(".card[data-appid]") : null;
		return card && !card.classList.contains("sam-leaving") ? Number(card.dataset.appid) : null;
	}

	const gamesGrid = $("games");
	gamesGrid.addEventListener("pointerover", (event) => {
		if (event.pointerType === "touch") return;
		const appID = cardAppID(event.target);
		if (appID !== null) wantPrefetch(appID);
	});
	gamesGrid.addEventListener("pointerout", (event) => {
		const appID = cardAppID(event.target);
		if (appID !== null && cardAppID(event.relatedTarget) !== appID) dropPrefetchWish(appID);
	});
	gamesGrid.addEventListener("pointerdown", (event) => {
		const appID = cardAppID(event.target);
		if (appID !== null) wantPrefetch(appID, 0);
	});
	gamesGrid.addEventListener("focusin", (event) => {
		const appID = cardAppID(event.target);
		if (appID !== null) wantPrefetch(appID);
	});
	gamesGrid.addEventListener("focusout", (event) => {
		const appID = cardAppID(event.target);
		if (appID !== null) dropPrefetchWish(appID);
	});
	// Cards sliding under a still pointer while scrolling aren't a choice
	window.addEventListener("scroll", () => {
		if (prefetchWanted !== null) dropPrefetchWish(prefetchWanted);
	}, { passive: true });

	// ---------- one game ----------
	// fromHistory: Back or Forward landed on this game's entry, which is already in place
	async function openGame(appID, name, fromHistory = false) {
		if (!fromHistory) {
			const entry = { view: "game", bot: state.bot, appID, name: name || null, tab: "achievements" };
			if (nav.view === "game") replaceNav({ ...entry, parent: nav.parent });
			else pushNav({ ...entry, parent: state.view });
		}
		state.achChanges.clear();
		state.statChanges.clear();
		state.game = { appID, name: name || `App ${appID}`, achievements: [], stats: [], sets: [] };
		if (typeof schedule !== "undefined") {
			schedule.view = null;
			schedule.preview = null;
			$("sched-url").value = "";
			$("sched-perfect").href = `https://steamhunters.com/apps/${appID}/users?state=perfect`;
			$("sched-preview-box").hidden = true;
		}
		showView("game");
		selectTab("achievements");
		gameProgress(null);
		$("game-logo").replaceChildren(gameArt(appID, name, "logo"));
		const early = takePrefetch(appID);
		if (early && early.data) {
			// Already loaded while the pointer rested on the card: it renders before the next paint, so no placeholders
			$("game-summary").textContent = "";
			fill($("achievements"));
			fill($("stats"));
		} else {
			loadingText($("game-summary"), "Loading achievements…");
			showSkeleton($("achievements"), "row", 6);
			showSkeleton($("stats"), "row", 3);
		}
		await reloadGame(early ? early.promise : null);
	}

	// pending: a prefetch of this game, used once when it opens (if it failed, Steam is asked again).
	// Without one (refresh, after a commit or reset) the game always comes fresh from Steam.
	async function reloadGame(pending = null) {
		if (!state.game) return;
		const path = `/${encodeURIComponent(state.bot)}/Games/${state.game.appID}`;
		if (!pending) forgetPrefetch(state.game.appID);
		busy(true);
		try {
			const json = await (pending ? pending.catch(() => api(path)) : api(path));
			state.game.achievements = json.Result.Achievements || [];
			state.game.stats = json.Result.Stats || [];
			state.game.sets = json.Result.Sets || [];
			state.achChanges.clear();
			state.statChanges.clear();
			renderGame();
			noteProgress(state.game.appID, state.game.achievements);
		} catch (error) {
			// A game Steam lists without achievements usually has no stats either: say so calmly instead of an error
			const listed = state.games.find((game) => game.AppID === state.game.appID);
			if (listed && hasNoAchievements(listed)) {
				$("game-summary").textContent = `AppID ${state.game.appID} · No achievements or stats`;
				fill($("achievements"), el("li", { class: "muted" }, "This game has no achievements, and Steam has no stats for it."));
				fill($("stats"), el("li", { class: "muted" }, "This game has no editable stats."));
				renderToolbar([]);
				return;
			}
			$("game-summary").textContent = error.message;
			for (const list of [$("achievements"), $("stats")]) {
				if (list.hasAttribute("aria-busy")) fill(list, el("li", { class: "error-text" }, error.message));
			}
			toast(error.message, true);
		} finally {
			busy(false);
		}
	}

	function desiredUnlocked(achievement) {
		return state.achChanges.has(achievement.ApiName) ? state.achChanges.get(achievement.ApiName) : achievement.Unlocked;
	}

	// Steam won't unlock these for the bot (DLC it doesn't own, or archived), and refuses a whole commit that asks for one
	const cannotUnlock = (achievement) => achievement.CanUnlock === false && !achievement.Unlocked;

	// Grouped under DLC headings only for games that have Steam achievement sets
	const groupingBySet = () => $("group-by-set").getAttribute("aria-pressed") === "true" && state.game && state.game.sets.length > 0;

	function setGroupBySet(on) {
		$("group-by-set").setAttribute("aria-pressed", String(on));
	}

	function setHeading(set, members) {
		const unlocked = members.filter((achievement) => desiredUnlocked(achievement)).length;
		const note = set.Archived ? "archived" : set.Owned === false ? "DLC not owned" : null;
		return el("li", { class: "sam-group sam-set", "data-key": `set:${set.ID}` },
			el("span", {}, set.Name, note ? el("span", { class: "badge" }, note) : null),
			el("span", { class: "sam-set__count" }, `${unlocked}/${members.length}`));
	}

	// Base game first, then each set in Steam's order; inside a set, the schema's order (as the list is otherwise)
	function groupedRows(list) {
		const position = new Map(state.game.sets.map((set, index) => [set.ID, index]));
		const setIndex = (achievement) => position.get(achievement.SetID) ?? 0;
		const rows = [];
		state.game.sets.forEach((set, index) => {
			const shown = list.filter((achievement) => setIndex(achievement) === index);
			if (!shown.length) return;
			rows.push(setHeading(set, state.game.achievements.filter((achievement) => setIndex(achievement) === index)), ...shown.map(achievementRow));
		});
		return rows;
	}

	function shownAchievements() {
		const query = $("ach-search").value.trim().toLowerCase();
		return state.game.achievements.filter((achievement) => {
			const unlocked = desiredUnlocked(achievement);
			if (state.achFilter === "locked" && unlocked) return false;
			if (state.achFilter === "unlocked" && !unlocked) return false;
			if (!query) return true;
			return achievement.Name.toLowerCase().includes(query)
				|| achievement.ApiName.toLowerCase().includes(query)
				|| (achievement.Description || "").toLowerCase().includes(query);
		});
	}

	// The bar under the game's summary: share of achievements unlocked, or empty while loading and for games without any
	function gameProgress(share) {
		const bar = $("game-bar");
		bar.parentElement.hidden = share === null;
		bar.style.width = share === null ? "0%" : `${Math.round(share * 1000) / 10}%`;
		bar.classList.toggle("complete", share === 1);
	}

	function renderGame() {
		const game = state.game;
		const unlocked = game.achievements.filter((achievement) => achievement.Unlocked).length;
		$("game-summary").textContent = `AppID ${game.appID} · ${unlocked}/${game.achievements.length} achievements unlocked · ${game.stats.length} stats`;
		gameProgress(game.achievements.length ? unlocked / game.achievements.length : null);
		renderAchievements();
		renderStats();
		renderPending();
	}

	// Counts on the filter segments, and how many shown rows each bulk action would change (0 disables it)
	function renderToolbar(list) {
		const all = state.game ? state.game.achievements : [];
		const unlocked = all.filter((achievement) => desiredUnlocked(achievement)).length;
		$("count-all").textContent = all.length;
		$("count-locked").textContent = all.length - unlocked;
		$("count-unlocked").textContent = unlocked;

		const editable = list.filter((achievement) => !achievement.Protected);
		const toLock = editable.filter((achievement) => desiredUnlocked(achievement)).length;
		const toUnlock = editable.filter((achievement) => !desiredUnlocked(achievement) && !cannotUnlock(achievement)).length;
		const toInvert = toLock + toUnlock;
		$("group-by-set").hidden = !(state.game && state.game.sets.length > 0);
		for (const [id, count] of [["lock", toLock], ["invert", toInvert], ["unlock", toUnlock]]) {
			$(`n-${id}`).textContent = count;
			$(id === "invert" ? "invert" : `${id}-all`).disabled = count === 0;
		}
	}

	// Rows are kept per game and updated in place, so a tick, Invert or a filter change animates: boxes tick and untick,
	// rows that leave the filter fade out and the rest slide into place, like the games grid
	const achRows = { game: null, rows: new Map() };

	function achievementRow(achievement) {
		if (achRows.game !== state.game) {
			achRows.game = state.game;
			achRows.rows.clear();
		}
		let row = achRows.rows.get(achievement.ApiName);
		if (!row) {
			const id = `ach-${achievement.ApiName}`;
			const time = achievement.UnlockTime ? new Date(achievement.UnlockTime * 1000).toLocaleString() : null;
			row = el("li", { class: "row", "data-key": achievement.ApiName },
				el("input", {
					type: "checkbox",
					id,
					onchange: (event) => setAchievement(achievement, event.target.checked)
				}),
				artTile(achievement.Name || achievement.ApiName, "icon", true),
				el("label", { class: "text", for: id },
					el("div", { class: "name" }, achievement.Name,
						achievement.Hidden ? el("span", { class: "badge" }, "hidden") : null,
						achievement.Protected ? el("span", { class: "badge" }, "protected") : null),
					achievement.Description ? el("div", { class: "desc" }, achievement.Description) : null,
					el("div", { class: "meta" }, el("code", {}, achievement.ApiName), time ? ` · unlocked ${time}` : "")));
			achRows.rows.set(achievement.ApiName, row);
		}

		const wanted = desiredUnlocked(achievement);
		const box = row.querySelector("input");
		box.checked = wanted;
		// Refreshed each time: locking a DLC achievement the bot doesn't own makes it one Steam won't unlock again
		const blocked = cannotUnlock(achievement);
		box.disabled = achievement.Protected || blocked;
		row.classList.toggle("protected", achievement.Protected || blocked);
		const badge = row.querySelector(".sam-blocked");
		if (blocked && !badge) row.querySelector(".name").append(el("span", { class: "badge sam-blocked" }, "can't unlock"));
		else if (!blocked && badge) badge.remove();
		box.title = achievement.Protected ? "Protected: can't be changed"
			: blocked ? "Steam won't unlock this: its DLC isn't owned, or it's archived"
			: (wanted ? "Unlocked" : "Locked");
		row.classList.toggle("changed", state.achChanges.has(achievement.ApiName));
		showIcon(row.querySelector(".sam-art"), achievement, wanted);
		return row;
	}

	// animate: rows slide and fade into the new list (a filter, Invert, a tick); search changes it at once, as on the games page
	function renderAchievements(animate = false) {
		const listElement = $("achievements");
		const before = animate && !reducedMotion() && achRows.game === state.game ? captureLayout(listElement) : null;
		settleAnimations();
		const list = shownAchievements();
		renderToolbar(list);

		syncChildren(listElement, list.length
			? (groupingBySet() ? groupedRows(list) : list.map(achievementRow))
			: [el("li", { class: "muted" }, state.game.achievements.length ? "Nothing matches the filter." : "This game has no achievements.")]);
		if (before) playLayoutChange(listElement, before);
	}

	function setAchievement(achievement, unlocked) {
		if (achievement.Protected || (unlocked && cannotUnlock(achievement))) return;
		if (unlocked === achievement.Unlocked) state.achChanges.delete(achievement.ApiName);
		else state.achChanges.set(achievement.ApiName, unlocked);
	}

	function bulk(mode) {
		let skipped = 0;
		for (const achievement of shownAchievements()) {
			if (achievement.Protected) continue;
			const target = mode === "invert" ? !desiredUnlocked(achievement) : mode === "unlock";
			if (target && cannotUnlock(achievement)) {
				skipped++;
				continue;
			}
			setAchievement(achievement, target);
		}
		renderAchievements(true);
		renderPending();
		if (skipped) toast(`Left ${skipped} locked: Steam won't unlock ${skipped === 1 ? "it" : "them"} (DLC not owned, or archived).`);
	}

	function renderStats() {
		const stats = state.game.stats;
		const enabled = $("stats-ack").checked;

		$("stats").classList.toggle("sam-locked", !enabled);

		if (stats.length === 0) {
			fill($("stats"), el("li", { class: "muted" }, "This game has no editable stats."));
			return;
		}

		fill($("stats"), ...stats.map((stat) => {
			const changed = state.statChanges.has(stat.Name);
			const value = changed ? state.statChanges.get(stat.Name) : stat.Value;
			const id = `stat-${stat.Name}`;
			const range = [stat.Min, stat.Max].every((bound) => bound !== null && Math.abs(bound) < 1e9)
				? ` · ${stat.Min} to ${stat.Max}` : "";

			return el("li", { class: `row${changed ? " changed" : ""}${stat.Protected ? " protected" : ""}` },
				el("label", { class: "text", for: id },
					el("div", { class: "name" }, stat.DisplayName || stat.Name,
						stat.Protected ? el("span", { class: "badge" }, "protected") : null,
						stat.IncrementOnly ? el("span", { class: "badge" }, "increment-only") : null),
					el("div", { class: "meta" }, el("code", {}, stat.Name), ` · ${stat.Type}${range}`)),
				el("input", {
					type: "number",
					id,
					value: value ?? "",
					step: stat.Type === "int" ? "1" : "any",
					min: stat.IncrementOnly ? stat.Value : (stat.Min !== null && Math.abs(stat.Min) < 1e9 ? stat.Min : undefined),
					max: stat.Max !== null && Math.abs(stat.Max) < 1e9 ? stat.Max : undefined,
					disabled: !enabled || stat.Protected,
					onchange: (event) => setStat(stat, event.target)
				}));
		}));
	}

	// Ticking the warning unlocks the rows in place rather than rebuilding them, so they fade between states
	function applyStatsLock() {
		const enabled = $("stats-ack").checked;
		$("stats").classList.toggle("sam-locked", !enabled);
		for (const input of $("stats").querySelectorAll("input")) {
			input.disabled = !enabled || input.closest(".row").classList.contains("protected");
		}
	}

	function setStat(stat, input) {
		const value = Number(input.value);

		if (input.value === "" || !Number.isFinite(value) || (stat.Type === "int" && !Number.isInteger(value))) {
			toast(`${stat.Name}: enter a ${stat.Type === "int" ? "whole " : ""}number.`, true);
			input.value = state.statChanges.has(stat.Name) ? state.statChanges.get(stat.Name) : stat.Value;
			return;
		}

		if (value === stat.Value) state.statChanges.delete(stat.Name);
		else state.statChanges.set(stat.Name, value);

		input.closest(".row").classList.toggle("changed", state.statChanges.has(stat.Name));
		renderPending();
	}

	const pendingCount = () => state.achChanges.size + state.statChanges.size;
	const changesText = (count) => `${count} change${count === 1 ? "" : "s"}`;

	function renderPending() {
		const count = pendingCount();
		$("pending").textContent = count ? `${count} pending change${count === 1 ? "" : "s"}` : "No changes";
		$("commit").disabled = count === 0;
		$("discard").disabled = count === 0;
	}

	// Every pending change, shown or hidden by a filter: achievements in the game's order, then stats with old and new value
	function changeRows() {
		const row = (name, ...to) => el("div", { class: "row" }, el("span", { class: "sam-change__name" }, name), el("span", { class: "sam-change__to" }, ...to));
		const achievements = state.game.achievements.filter((achievement) => state.achChanges.has(achievement.ApiName))
			.map((achievement) => row(achievement.Name || achievement.ApiName, state.achChanges.get(achievement.ApiName) ? "Unlock" : "Lock"));
		const stats = state.game.stats.filter((stat) => state.statChanges.has(stat.Name))
			.map((stat) => row(stat.DisplayName || stat.Name, `${stat.Value ?? "not set"} → `, el("b", {}, String(state.statChanges.get(stat.Name)))));
		return [
			...(achievements.length ? [el("h4", {}, "Achievements"), ...achievements] : []),
			...(stats.length ? [el("h4", {}, "Stats"), ...stats] : [])
		];
	}

	// Commit changes: list them first, and send them only when confirmed
	function confirmCommit() {
		const count = pendingCount();
		const dialog = $("commit-dialog");
		if (!state.game || !count || $("commit").disabled || dialog.open) return;
		const game = state.game;
		$("commit-title").textContent = `Commit ${changesText(count)} to ${game.name}?`;
		$("commit-list").replaceChildren(...changeRows());
		$("commit-note").textContent = `${count === 1 ? "It shows" : "They show"} on ${state.bot}'s Steam profile straight away.`;
		$("commit-ok").textContent = `Commit ${changesText(count)}`;
		dialog.returnValue = "";
		dialog.addEventListener("close", () => {
			// The browser's Back can leave the game while this is open
			if (dialog.returnValue === "ok" && state.game === game) commit();
		}, { once: true });
		dialog.showModal();
		$("commit-list").scrollTop = 0;
	}

	async function commit() {
		const body = {};
		if (state.achChanges.size) body.Achievements = Object.fromEntries(state.achChanges);
		if (state.statChanges.size) body.Stats = Object.fromEntries(state.statChanges);
		if (!body.Achievements && !body.Stats) return;

		$("commit").disabled = true;
		busy(true);
		try {
			const json = await api(`/${encodeURIComponent(state.bot)}/Games/${state.game.appID}`, { method: "POST", body });
			toast(json.Message || "Saved.");
			state.committed = true;
			await sleep(SETTLE_MS);
		} catch (error) {
			toast(error.message, true);
		} finally {
			busy(false);
			await reloadGame();
			state.committed = false;
		}
	}

	async function reset() {
		const dialog = $("reset-dialog");
		$("reset-game").textContent = state.game.name;
		$("reset-achievements").checked = false;
		dialog.returnValue = "";
		dialog.addEventListener("close", async () => {
			if (dialog.returnValue !== "ok") return;
			busy(true);
			try {
				const json = await api(`/${encodeURIComponent(state.bot)}/Games/${state.game.appID}/Reset`, {
					method: "POST",
					body: { IncludeAchievements: $("reset-achievements").checked }
				});
				toast(json.Message || "Reset done.");
				await sleep(SETTLE_MS);
			} catch (error) {
				toast(error.message, true);
			} finally {
				busy(false);
				await reloadGame();
			}
		}, { once: true });
		dialog.showModal();
	}

	// ---------- navigation ----------
	// The view or tab coming in fades and slides a little; the one going out goes at once, so two never overlap.
	// Going deeper (a game, the schedules overview, a later tab) comes from the right, going back from the left.
	const VIEW_MOTION = { duration: 200, easing: "cubic-bezier(.2, 0, 0, 1)" };
	const VIEW_DEPTH = { games: 0, schedules: 1, game: 1 };
	const TAB_ORDER = ["achievements", "stats", "schedule"];

	// The page scrolls as a whole (the document, not .main-container), and every view shares it:
	// remember where the games list was, and start other views at the top
	const scrollBox = document.scrollingElement || document.documentElement;
	const viewScroll = {}; // view -> scrollTop when it was left

	function enter(element, direction) {
		// A quick second switch restarts it cleanly (no fill, so nothing is ever left faded or moved)
		for (const animation of element.getAnimations()) animation.cancel();
		if (reducedMotion()) return;
		element.animate([{ opacity: 0, transform: `translateX(${direction * 16}px)` }, { opacity: 1, transform: "none" }], VIEW_MOTION);
	}

	function showView(view) {
		const inGame = view === "game";
		const previous = state.view;
		// Read before hiding anything: once the old view is hidden the page is shorter and the position is clamped
		if (view !== previous) viewScroll[previous] = scrollBox.scrollTop;
		state.view = view;
		$("games-view").hidden = view !== "games";
		$("game-view").hidden = !inGame;
		$("schedules-view").hidden = view !== "schedules";
		$("actions").hidden = !inGame || state.tab === "schedule";
		$("back").hidden = view === "games";
		renderOverall();
		$("title").textContent = inGame && state.game ? state.game.name : view === "schedules" ? "Schedules" : "SAM";
		if (!inGame) {
			state.game = null;
			schedule.stop();
		}
		if (view !== previous) {
			// A game or the schedules overview opens at the top; back on the list, it's where it was
			scrollBox.scrollTop = view === "games" ? viewScroll.games || 0 : 0;
			enter($(`${view}-view`), VIEW_DEPTH[view] >= VIEW_DEPTH[previous] ? 1 : -1);
		}
	}

	// True when there's nothing to lose, or the user agreed to drop the game's pending changes (then they're gone,
	// so a second check on the way out doesn't ask again)
	function confirmDiscard() {
		const count = state.achChanges.size + state.statChanges.size;
		if (count && !confirm(`Discard ${count} pending change${count === 1 ? "" : "s"}?`)) return false;
		state.achChanges.clear();
		state.statChanges.clear();
		return true;
	}

	function leaveGame() {
		if (!confirmDiscard()) return false;
		goHome();
		return true;
	}

	// ---------- history ----------
	// Opening a game or the schedules overview adds a browser history entry, so Back (the mouse's back button,
	// Alt+Left, a swipe, or the page's own back button) steps back through SAM's views before it leaves SAM.
	// Inside ASF-ui these are this frame's entries: ASF-ui's #sam entry stays underneath, and its router never sees them.
	// An entry: { view, depth, page, parent, bot, appID, name, tab }. depth counts SAM's entries above the games list.
	// page is the page load that made the chain: only this load's entries are known to sit on its own games list,
	// so only they are stepped back through; older ones (after a reload) are just shown as they say.
	const PAGE_LOAD = `${Date.now()}-${Math.random()}`;
	let nav = { view: "games", depth: 0, page: PAGE_LOAD }; // the entry for what's on screen

	const historyEntry = () => (history.state && history.state.sam) || null;
	const canGoBack = () => nav.page === PAGE_LOAD && nav.depth > 0;

	function writeNav(entry, push) {
		nav = entry;
		try {
			const data = { ...(history.state || {}), sam: entry };
			if (push) history.pushState(data, ""); else history.replaceState(data, "");
		} catch { /* no history: the views still work, Back just leaves SAM */ }
	}

	const pushNav = (entry) => writeNav({ ...entry, depth: nav.depth + 1, page: nav.page }, true);
	const replaceNav = (entry) => writeNav({ ...entry, depth: nav.depth, page: nav.page }, false);

	// Back to the games list, rewinding SAM's entries (the caller has already dealt with pending changes)
	function goHome() {
		const steps = nav.page === PAGE_LOAD ? nav.depth : 0;
		showView("games");
		if (steps > 0) {
			nav = { view: "games", depth: 0, page: PAGE_LOAD };
			history.go(-steps);
		} else if (nav.view !== "games") {
			replaceNav({ view: "games" });
		}
	}

	// SAM opened again from ASF-ui's menu or a bot card after leaving it for another ASF-ui page: ASF-ui added a new entry
	// on top of that page, so SAM's earlier entries are no longer right below and Back would leave SAM. Start a new chain
	// here: this entry becomes the games list, with the view that's open put back on top of it.
	function restartHistory() {
		const open = nav;
		nav = { view: "games", depth: 0, page: PAGE_LOAD };
		writeNav(nav, false);
		if (open.view !== "games") pushNav({ ...open, parent: "games" });
	}

	// Switch to another bot's library; false if it isn't connected
	function switchBot(name) {
		const bot = state.bots.find((candidate) => candidate.Name === name);
		if (!bot || !bot.Connected) return false;
		if (name === state.bot) return true;
		state.bot = name;
		$("bot").value = name;
		save(STORE_BOT, name);
		$("game-search").value = "";
		loadGames();
		return true;
	}

	// Back or Forward: show the view the entry describes
	async function applyNav(entry) {
		const sameGame = entry.view === "game" && state.view === "game" && state.game
			&& state.game.appID === entry.appID && state.bot === entry.bot;
		if (state.view === "game" && !sameGame && !confirmDiscard()) {
			// Stay on the game with its changes: put its entry back on top
			writeNav({ ...nav, depth: entry.depth + 1, page: entry.page }, true);
			return;
		}
		nav = entry;
		if (entry.view === "game") {
			if (!sameGame) {
				if (!switchBot(entry.bot)) {
					toast(`${entry.bot} isn't connected, so its game can't be opened right now.`, true);
					if (state.view !== "games") showView("games");
					return;
				}
				await openGame(entry.appID, entry.name, true);
			}
			if (entry.tab && entry.tab !== state.tab && state.view === "game") selectTab(entry.tab, true);
		} else if (entry.view === "schedules") {
			if (state.view !== "schedules") {
				showView("schedules");
				await schedule.loadOverview();
			}
		} else if (state.view !== "games") {
			showView("games");
		}
	}

	// A reload starts on the games list, whatever entry it lands on: that entry becomes this load's games list
	writeNav(nav, false);
	window.addEventListener("popstate", () => {
		const entry = historyEntry();
		applyNav(entry && typeof entry.view === "string" ? entry : { view: "games", depth: 0, page: null });
	});

	// animate: a tab the user clicked (opening a game picks its first tab without a second, nested animation)
	function selectTab(tab, animate = false) {
		const previous = state.tab;
		state.tab = tab;
		for (const button of document.querySelectorAll(".tab")) {
			const active = button.dataset.tab === tab;
			button.classList.toggle("active", active);
			button.setAttribute("aria-selected", String(active));
			button.tabIndex = active ? 0 : -1;
		}
		$("tab-achievements").hidden = tab !== "achievements";
		$("tab-stats").hidden = tab !== "stats";
		$("tab-schedule").hidden = tab !== "schedule";
		$("actions").hidden = state.view !== "game" || tab === "schedule";
		if (tab === "schedule") schedule.load(); else schedule.stop();
		if (state.view === "game" && nav.view === "game" && nav.tab !== tab) replaceNav({ ...nav, tab });
		if (animate && tab !== previous && state.view === "game") enter($(`tab-${tab}`), TAB_ORDER.indexOf(tab) > TAB_ORDER.indexOf(previous) ? 1 : -1);
	}

	// ---------- wiring ----------
	$("bot").addEventListener("change", async (event) => {
		if (state.game && !leaveGame()) {
			event.target.value = state.bot;
			return;
		}
		state.bot = event.target.value;
		save(STORE_BOT, state.bot);
		$("game-search").value = "";
		await loadGames();
	});

	$("refresh").addEventListener("click", async () => {
		if (state.view === "schedules") {
			await schedule.loadOverview();
		} else if (state.game && state.tab === "schedule") {
			await schedule.load();
		} else if (state.game) {
			const count = state.achChanges.size + state.statChanges.size;
			if (count && !confirm(`Reload and discard ${count} pending change${count === 1 ? "" : "s"}?`)) return;
			await reloadGame();
		} else {
			await start();
		}
	});

	// The same as the browser's Back: popstate shows the view below (and asks about pending changes)
	$("back").addEventListener("click", () => {
		if (canGoBack()) history.back();
		else if (state.view === "schedules") goHome();
		else leaveGame();
	});

	$("open-schedules").addEventListener("click", async () => {
		if (state.view === "game") {
			if (!confirmDiscard()) return;
			// Came here from the overview: going back to it is a step back, not a new entry
			if (nav.parent === "schedules" && canGoBack()) {
				history.back();
				return;
			}
			showView("schedules");
			replaceNav({ view: "schedules", parent: nav.parent });
		} else if (state.view !== "schedules") {
			showView("schedules");
			pushNav({ view: "schedules", parent: "games" });
		}
		await schedule.loadOverview();
	});
	$("game-search").addEventListener("input", () => renderGames());
	{
		const savedSort = load(STORE_GAME_SORT);
		$("game-sort").value = GAME_SORTS.includes(savedSort) ? savedSort : "name-asc";
		setHideComplete(load(STORE_HIDE_COMPLETE) === "1");
		setHideNoAchievements(load(STORE_HIDE_NO_ACHIEVEMENTS) !== "0");
		setGroupBySet(load(STORE_GROUP_BY_SET) === "1");
	}
	$("group-by-set").addEventListener("click", () => {
		const on = $("group-by-set").getAttribute("aria-pressed") !== "true";
		setGroupBySet(on);
		save(STORE_GROUP_BY_SET, on ? "1" : null);
		renderAchievements(true);
	});
	$("hide-complete").addEventListener("click", () => {
		const on = !hidingComplete();
		setHideComplete(on);
		save(STORE_HIDE_COMPLETE, on ? "1" : null);
		renderGames(true);
	});
	$("hide-no-achievements").addEventListener("click", () => {
		const on = !hidingNoAchievements();
		setHideNoAchievements(on);
		save(STORE_HIDE_NO_ACHIEVEMENTS, on ? null : "0");
		renderGames(true);
	});
	$("game-sort").addEventListener("change", () => {
		save(STORE_GAME_SORT, $("game-sort").value);
		// Cards slide to their new places, like the hide completed toggle (instant under reduced motion)
		renderGames(true);
	});
	$("game-search").addEventListener("keydown", (event) => {
		if (event.key === "Enter" && /^\d+$/.test(event.target.value.trim())) openAppID();
	});

	function openAppID() {
		const appID = Number($("game-search").value.trim());
		const known = state.games.find((game) => game.AppID === appID);
		openGame(appID, known ? known.Name : null);
	}

	$("open-appid").addEventListener("click", openAppID);
	$("ach-search").addEventListener("input", () => renderAchievements());

	for (const chip of document.querySelectorAll(".chip[data-filter]")) {
		chip.addEventListener("click", () => {
			state.achFilter = chip.dataset.filter;
			for (const other of document.querySelectorAll(".chip[data-filter]")) {
				other.classList.toggle("active", other === chip);
				other.setAttribute("aria-pressed", String(other === chip));
			}
			renderAchievements(true);
		});
	}

	for (const tab of document.querySelectorAll(".tab")) tab.addEventListener("click", () => selectTab(tab.dataset.tab, true));
	// Arrow keys, Home and End move between the tabs (only the open tab is in the Tab order)
	document.querySelector(".sam-tabs").addEventListener("keydown", (event) => {
		const tabs = [...document.querySelectorAll(".tab")];
		const at = tabs.indexOf(document.activeElement);
		if (at < 0) return;
		const to = { ArrowRight: at + 1, ArrowLeft: at - 1, Home: 0, End: tabs.length - 1 }[event.key];
		if (to === undefined) return;
		event.preventDefault();
		const next = tabs[(to + tabs.length) % tabs.length];
		next.focus();
		selectTab(next.dataset.tab, true);
	});

	$("achievements").addEventListener("change", () => {
		renderAchievements(true);
		renderPending();
	});

	$("lock-all").addEventListener("click", () => bulk("lock"));
	$("unlock-all").addEventListener("click", () => bulk("unlock"));
	$("invert").addEventListener("click", () => bulk("invert"));
	$("stats-ack").addEventListener("change", applyStatsLock);
	$("commit").addEventListener("click", confirmCommit);
	$("reset").addEventListener("click", reset);
	$("discard").addEventListener("click", () => {
		state.achChanges.clear();
		state.statChanges.clear();
		renderGame();
	});

	// Closing or reloading the browser tab: the browser asks first, in its own words, while changes are pending.
	// Moving around ASF-ui only hides this page, which keeps them.
	window.addEventListener("beforeunload", (event) => {
		if (pendingCount() && !state.committed) event.preventDefault();
	});

	// ---------- keyboard shortcuts ----------
	const openKeys = () => $("keys-dialog").showModal();
	$("open-keys").addEventListener("click", openKeys);

	// The open view's search or filter box, if it has one
	const searchBox = () => state.view === "games" ? $("game-search")
		: state.view === "game" && state.tab === "achievements" ? $("ach-search") : null;

	document.addEventListener("keydown", (event) => {
		if (event.defaultPrevented || event.isComposing || event.altKey || document.querySelector("dialog[open]")) return;
		const box = searchBox();

		if (event.key === "Escape") {
			const focused = document.activeElement;
			// Another field's Esc is its own
			if (!box || !box.value || (focused !== box && focused.matches("input:not([type=checkbox]), select"))) return;
			event.preventDefault();
			box.value = "";
			box.dispatchEvent(new Event("input"));
			return;
		}

		if (!event.ctrlKey && !event.metaKey) return;
		const key = event.key.toLowerCase();
		if (key === "/") {
			event.preventDefault();
			openKeys();
		} else if (event.shiftKey) {
			// Ctrl+Shift+F and Ctrl+Shift+S are the browser's
		} else if (key === "f" && box && document.activeElement !== box) {
			event.preventDefault();
			box.focus();
			box.select();
		} else if (key === "s" && state.view === "game") {
			event.preventDefault();
			if (state.tab === "schedule") return;
			// A stat still being typed counts once its field loses focus
			if (document.activeElement.closest("#stats")) document.activeElement.blur();
			confirmCommit();
		}
	});

	// ---------- scheduling ----------
	function fmtDuration(totalSeconds) {
		let seconds = Math.max(0, Math.round(totalSeconds));
		const days = Math.floor(seconds / 86400); seconds -= days * 86400;
		const hours = Math.floor(seconds / 3600); seconds -= hours * 3600;
		const minutes = Math.floor(seconds / 60); seconds -= minutes * 60;
		const pad = (n) => String(n).padStart(2, "0");
		if (days) return `${days}d ${hours}h ${pad(minutes)}m`;
		if (hours) return `${hours}h ${pad(minutes)}m`;
		if (minutes) return `${minutes}m ${pad(seconds)}s`;
		return `${seconds}s`;
	}

	const fmtTime = (unix) => unix ? new Date(unix * 1000).toLocaleString() : "—";

	function stateOf(view) {
		if (view.Position >= view.Count) return { text: "Complete", cls: "" };
		if (view.LastError) return { text: "Paused by an error", cls: "error" };
		if (view.QueuePosition > 0) return { text: `Queued, number ${view.QueuePosition}`, cls: "queued" };
		if (!view.Active) return { text: "Paused", cls: "" };
		if (!view.BotOnline) return { text: "Waiting for the bot to come online", cls: "" };
		return { text: view.Alongside ? "Running alongside" : "Running", cls: "running" };
	}

	// How both schedule lists are sorted. Only the view changes: every row keeps its number in the unlock order.
	const itemSort = { by: "order", descending: false };
	const SORT_LABELS = { order: "Order", name: "Name", wait: "Wait" };

	function sortedItems(items) {
		const rows = items.map((item, index) => ({ item, index }));
		const compare = {
			order: (a, b) => a.index - b.index,
			name: (a, b) => a.item.Name.localeCompare(b.item.Name, undefined, { sensitivity: "base", numeric: true }),
			wait: (a, b) => a.item.WaitSeconds - b.item.WaitSeconds
		}[itemSort.by];
		return rows.sort((a, b) => (itemSort.descending ? -1 : 1) * compare(a, b) || a.index - b.index);
	}

	function renderSort() {
		for (const chip of document.querySelectorAll(".chip[data-sort]")) {
			const active = chip.dataset.sort === itemSort.by;
			const arrow = active && (itemSort.by !== "order" || itemSort.descending) ? (itemSort.descending ? " ▼" : " ▲") : "";
			chip.textContent = SORT_LABELS[chip.dataset.sort] + arrow;
			chip.classList.toggle("active", active);
			chip.setAttribute("aria-pressed", String(active));
		}
	}

	// "20m", "2h 30m": without the zero parts fmtDuration pads with
	const fmtWait = (seconds) => fmtDuration(seconds).replace(/ 00[ms]$/, "");

	// onEdit: the schedule's waits can be edited, so each one still to come opens the editor
	function itemRows(items, onEdit = null) {
		return sortedItems(items).map(({ item, index }) => el("li", { class: `row ${item.State}`, "data-item": item.Id },
			el("div", { class: "text" },
				el("div", { class: "name" }, `${index + 1}. ${item.Name}`,
					item.State === "done" ? el("span", { class: "badge" }, "unlocked") : null,
					item.State === "next" ? el("span", { class: "badge" }, "next") : null),
				el("div", { class: "meta" }, el("code", {}, item.Id), ` · source unlocked ${fmtTime(item.SourceTime)}`)),
			el("div", { class: item.Edited ? "wait edited" : "wait" },
				onEdit && item.State !== "done"
					? el("button", { type: "button", class: "sam-wait", title: "Edit this wait", "aria-label": `Edit the wait before ${item.Name}: ${fmtWait(item.WaitSeconds)}`, onclick: () => onEdit(item) },
						index === 0 && !item.WaitSeconds ? "first" : `+${fmtWait(item.WaitSeconds)}`, icon("pen-to-square"))
					: index === 0 && !item.WaitSeconds ? "first" : `+${fmtDuration(item.WaitSeconds)}`,
				item.WaitSeconds !== item.SourceWaitSeconds ? el("div", { class: "muted" }, `was ${item.SourceWaitSeconds ? fmtWait(item.SourceWaitSeconds) : "at once"}`) : null)));
	}

	const SCHEDULE_ACTIONS = { pause: "Pause", resume: "Resume", runnow: "RunNow", runalongside: "RunAlongside", moveup: "MoveUp", movedown: "MoveDown" };

	// How a bot runs its schedules (stored in ASF, per bot): one at a time (the rest queue), several at once, or ask
	const SCHEDULE_MODES = [["queue", "One at a time"], ["parallel", "Several at once"], ["ask", "Ask each time"]];
	const botMode = (name) => (state.bots.find((bot) => bot.Name === name) || {}).ScheduleMode || "queue";

	// Starting a schedule while its bot runs another: the bot's mode decides, or, set to ask, the user does.
	// Returns undefined (follow the bot's mode), true (run alongside), false (queue) or null (cancelled).
	async function chooseStart(appID) {
		if (botMode(state.bot) !== "ask") return undefined;
		let running = [];
		try {
			const json = await api(`/Schedules?bot=${encodeURIComponent(state.bot)}`);
			// Only the queue's lane matters: schedules running alongside don't hold the queue up
			running = (json.Result || []).filter((view) => view.BotName === state.bot && view.AppID !== appID && view.Active && !view.Alongside && view.Position < view.Count);
		} catch {
			return undefined; // couldn't check: the server queues if the bot is busy
		}
		if (running.length === 0) return undefined;
		const names = running.map((view) => `"${view.GameName || `App ${view.AppID}`}"`).join(", ");
		const dialog = $("start-dialog");
		$("start-dialog-text").textContent = `${state.bot}'s queue is running ${running.length === 1 ? "the schedule for" : "schedules for"} ${names}. `
			+ "Queue this one to start when its turn comes, or run it alongside the queue now?";
		dialog.returnValue = "";
		const answer = await new Promise((resolve) => {
			dialog.addEventListener("close", () => resolve(dialog.returnValue), { once: true });
			dialog.showModal();
		});
		return answer === "alongside" ? true : answer === "queue" ? false : null;
	}

	const reasonText = { "already-unlocked": "already unlocked", "protected": "protected", "unavailable": "DLC not owned or archived", "missing-time": "no unlock time" };

	// Only the latest request may fill the schedules list (a quick second Show change)
	let overviewRequest = 0;

	const schedule = {
		view: null,
		preview: null,
		previewUrl: "", // the player the preview is for: its edited waits aren't sent for another one
		timer: 0,
		poll: 0,
		dueRefresh: 0,

		path() {
			return `/${encodeURIComponent(state.bot)}/Games/${state.game.appID}/Schedule`;
		},

		stop() {
			waitEditor.close();
			clearInterval(this.timer);
			clearInterval(this.poll);
			clearTimeout(this.dueRefresh);
			this.timer = this.poll = this.dueRefresh = 0;
		},

		async load() {
			if (!state.game) return;
			this.stop();
			try {
				const json = await api(this.path());
				this.view = json.Result || null;
			} catch (error) {
				toast(error.message, true);
				this.view = null;
			}
			this.render();
			// Live countdown, re-synced with the server every 15 s
			this.timer = setInterval(() => this.tick(), 1000);
			this.poll = setInterval(() => this.refresh(), 15000);
		},

		async refresh() {
			if (!state.game || state.tab !== "schedule") return;
			try {
				const json = await api(this.path());
				const before = this.view ? this.view.Position : -1;
				this.view = json.Result || null;
				// Don't touch the page while the new-schedule form (and its preview) is in use
				if (!$("sched-form").hidden) return;
				this.renderCurrent();
				if (this.view && this.view.Position !== before && before >= 0) reloadGame();
			} catch { /* keep the last state */ }
		},

		tick() {
			const view = this.view;
			if (!view || !view.Active || !view.BotOnline || view.Position >= view.Count) return;
			if (view.RemainingSeconds > 0) view.RemainingSeconds--;
			if (view.TotalRemainingSeconds > 0) view.TotalRemainingSeconds--;
			this.renderNext();
			// Due: ask once for the unlock's result (the countdown stays at 0 until it comes, so don't queue one per second)
			if (view.RemainingSeconds === 0 && !this.dueRefresh) {
				this.dueRefresh = setTimeout(() => {
					this.dueRefresh = 0;
					this.refresh();
				}, 2500);
			}
		},

		render() {
			const hasSchedule = !!this.view;
			$("sched-current").hidden = !hasSchedule;
			$("sched-form").hidden = hasSchedule;
			$("sched-cancel").hidden = !hasSchedule;
			if (hasSchedule) {
				this.preview = null;
				$("sched-preview-box").hidden = true;
				this.renderCurrent();
			} else {
				// Keep a loaded draft (URL, settings, preview) when the tab is redrawn
				$("sched-preview-box").hidden = !this.preview;
			}
		},

		renderCurrent() {
			const view = this.view;
			if (!view) return this.render();
			const status = stateOf(view);
			$("sched-state").replaceChildren(`${view.Position}/${view.Count} unlocked · `, el("span", { class: `state-pill ${status.cls}` }, status.text));
			$("sched-source").replaceChildren("Copying ",
				el("a", { href: `https://steamcommunity.com/profiles/${view.SourceID}`, target: "_blank", rel: "noopener" }, view.SourceName || String(view.SourceID)),
				` · speed ×${view.Speed}` + (view.BreakThresholdHours > 0 ? ` · gaps over ${view.BreakThresholdHours}h become ${view.BreakMinutes}m` : ""));
			$("sched-bar").style.width = `${view.Count ? (100 * view.Position / view.Count) : 0}%`;
			$("sched-error").hidden = !view.LastError;
			$("sched-error").textContent = view.LastError ? `Last error: ${view.LastError}` : "";
			const complete = view.Position >= view.Count;
			const queued = view.QueuePosition > 0;
			$("sched-resume").hidden = view.Active || complete || queued;
			$("sched-pause").hidden = !view.Active;
			$("sched-run-now").hidden = !queued;
			$("sched-run-alongside").hidden = !queued;
			$("sched-unqueue").hidden = !queued;
			this.renderNext();
			this.renderItems();
			const excluded = view.Excluded || [];
			$("sched-excluded-box").hidden = excluded.length === 0;
			$("sched-excluded-title").textContent = `${excluded.length} skipped`;
			$("sched-excluded").replaceChildren(...excluded.map((item) => el("li", {}, `${item.Name} (${reasonText[item.Reason] || item.Reason})`)));
		},

		// The waits of two lists can be edited: the saved schedule's while it isn't running, and the preview's before it's saved
		// (preview: true). A preview's edits stay on the page until Save sends them.
		editable(preview = false) {
			if (preview) return !!this.preview && !$("sched-form").hidden && !$("sched-preview-box").hidden;
			return !!this.view && !this.view.Active && this.view.Position < this.view.Count;
		},

		list(preview) {
			return $(preview ? "sched-preview-items" : "sched-items");
		},

		editedCount(preview) {
			const view = preview ? this.preview : this.view;
			return ((view && view.Items) || []).filter((item) => item.Edited && item.State !== "done").length;
		},

		renderItems(preview = false) {
			const view = preview ? this.preview : this.view;
			const editable = this.editable(preview);
			const list = this.list(preview);
			// A redraw mustn't drop keyboard focus from the wait it was on
			const focused = document.activeElement.closest(".row");
			const focusedID = focused && list.contains(focused) ? focused.dataset.item : null;
			list.replaceChildren(...itemRows((view && view.Items) || [], editable ? (item) => waitEditor.open(item, preview) : null));
			if (focusedID) this.focusWait(focusedID, preview);
			const edited = this.editedCount(preview);
			const reset = $(preview ? "sched-preview-reset-waits" : "sched-reset-waits");
			reset.hidden = !editable || edited === 0;
			reset.textContent = `Reset ${edited} edited wait${edited === 1 ? "" : "s"}`;
			waitEditor.sync();
		},

		itemRow(id, preview = false) {
			return [...this.list(preview).children].find((row) => row.dataset.item === id) || null;
		},

		focusWait(id, preview = false) {
			const row = this.itemRow(id, preview);
			const button = row && row.querySelector(".sam-wait");
			if (button) button.focus({ preventScroll: true });
		},

		renderPreview() {
			const view = this.preview;
			const counts = {};
			for (const item of view.Excluded || []) counts[item.Reason] = (counts[item.Reason] || 0) + 1;
			const skipped = Object.entries(counts).map(([reason, count]) => `${count} ${reasonText[reason] || reason}`).join(", ");
			$("sched-preview-title").textContent = `${view.SourceName || "Player"} (${view.SourceID})`;
			// How long the source player really took, when the settings or edited waits change it
			const items = view.Items || [];
			const shortened = items.filter((item) => !item.Edited && item.WaitSeconds < item.SourceWaitSeconds).length;
			const edited = this.editedCount(true);
			const changes = [shortened ? `${shortened} wait${shortened === 1 ? "" : "s"} shortened` : "", edited ? `${edited} edited` : ""].filter(Boolean).join(", ");
			const original = changes ? ` (the player took ${fmtDuration(items.reduce((sum, item) => sum + item.SourceWaitSeconds, 0))}; ${changes})` : "";
			$("sched-preview-summary").textContent = view.Count
				? `${view.Count} achievement${view.Count === 1 ? "" : "s"} to unlock over about ${fmtDuration(view.TotalRemainingSeconds)}${original}${skipped ? `; skipped: ${skipped}` : ""}.`
				: `Nothing to schedule${skipped ? ` (skipped: ${skipped})` : ""}. The player has no unlocks you're missing.`;
			$("sched-start").disabled = $("sched-save").disabled = view.Count === 0;
			this.renderItems(true);
		},

		// As setWait, for the preview: nothing to save yet, so only the page changes
		setPreviewWait(id, seconds) {
			const view = this.preview;
			for (const item of view.Items) {
				if (id !== null && item.Id !== id) continue;
				item.Edited = seconds !== null;
				item.WaitSeconds = seconds === null ? item.AutomaticWaitSeconds : seconds;
			}
			view.RemainingSeconds = view.Items[0].WaitSeconds;
			view.TotalRemainingSeconds = view.Items.reduce((sum, item) => sum + item.WaitSeconds, 0);
			this.renderPreview();
			return true;
		},

		// id: the achievement, or null for all of them; seconds: the new wait, or null for automatic. True when it was saved.
		async setWait(id, seconds, preview = false) {
			if (preview) return this.setPreviewWait(id, seconds);
			try {
				const json = await api(`${this.path()}/Wait`, { method: "POST", body: { Id: id, Seconds: seconds } });
				this.view = json.Result;
				this.renderCurrent();
				return true;
			} catch (error) {
				toast(error.message, true);
				return false;
			}
		},

		renderNext() {
			const view = this.view;
			if (!view) return;
			if (view.Position >= view.Count) {
				$("sched-next").textContent = view.CompletedUtc ? `Finished ${new Date(view.CompletedUtc).toLocaleString()}.` : "Finished.";
				return;
			}
			const wait = fmtDuration(view.RemainingSeconds);
			const total = fmtDuration(view.TotalRemainingSeconds);
			if (view.QueuePosition > 0) {
				const ahead = view.QueuePosition === 1 ? "the queue's running schedule finishes" : `the queue's running schedule and the ${view.QueuePosition - 1} queued ahead of it finish`;
				$("sched-next").textContent = `Queued for ${view.BotName}: starts when ${ahead}. Next: ${view.NextName} · about ${total} of running time once it starts.`;
				return;
			}
			$("sched-next").textContent = view.Active
				? (view.Alongside ? "Running alongside the queue. " : "") + `Next: ${view.NextName} in ${wait}${view.BotOnline ? "" : " (clock stopped while the bot is offline)"} · all done in about ${total} of running time.`
				: `Next: ${view.NextName}, ${wait} of waiting left when resumed · about ${total} in total.`;
		},

		request(start, alongside) {
			const url = $("sched-url").value.trim();
			const edited = this.preview && url === this.previewUrl ? this.preview.Items.filter((item) => item.Edited) : [];
			return {
				Alongside: alongside === undefined ? null : alongside,
				ProfileUrl: url,
				GameName: state.game.name,
				BreakEnabled: $("sched-break").checked,
				BreakThresholdHours: Number($("sched-threshold").value),
				BreakMinutes: Number($("sched-break-minutes").value),
				Speed: Number($("sched-speed").value),
				Start: start,
				Waits: edited.map((item) => ({ Id: item.Id, Seconds: item.WaitSeconds }))
			};
		},

		async loadPreview() {
			if (!$("sched-url").value.trim()) {
				toast("Paste the other player's profile URL first.", true);
				return;
			}
			$("sched-preview").disabled = true;
			$("sched-preview").textContent = "Loading…";
			try {
				// Loading the same player again, such as with another speed, keeps the edited waits
				const request = this.request(false);
				const json = await api(`${this.path()}/Preview`, { method: "POST", body: request });
				this.preview = json.Result;
				this.previewUrl = request.ProfileUrl;
				$("sched-preview-box").hidden = false;
				this.renderPreview();
			} catch (error) {
				toast(error.message, true);
			} finally {
				$("sched-preview").disabled = false;
				$("sched-preview").textContent = "Load player";
			}
		},

		async save(start) {
			// The first wait is 0 unless it was edited
			const firstWait = this.preview && this.preview.Items.length ? this.preview.Items[0].WaitSeconds : 0;
			const first = firstWait
				? `The first one unlocks ${fmtWait(firstWait)} after it starts, which, if this bot is already running a schedule, is when its turn in the bot's queue comes.`
				: "The first one unlocks right away, or, if this bot is already running a schedule, as soon as its turn in the bot's queue comes.";
			if (start && !confirm(`Start this schedule? Achievements will be unlocked on this bot's account. ${first} It keeps running inside ASF, also after restarts, until you pause or delete it. Automated unlocks may break leaderboard rules.`)) return;
			if (this.view && !confirm("This replaces the current schedule for this game. Continue?")) return;
			let alongside;
			if (start) {
				alongside = await chooseStart(state.game.appID);
				if (alongside === null) return;
			}
			try {
				const json = await api(this.path(), { method: "POST", body: this.request(start, alongside) });
				this.view = json.Result;
				toast(!start ? "Schedule saved (paused)."
					: this.view && this.view.QueuePosition > 0 ? `Schedule queued: ${state.bot} is running another schedule, this one is number ${this.view.QueuePosition} in its queue.`
					: "Schedule started.");
				this.render();
				if (start) setTimeout(() => this.refresh(), 3000);
			} catch (error) {
				toast(error.message, true);
			}
		},

		// kind: pause, resume, runnow, moveup, movedown or delete. path: the schedule's API path (this game's by default).
		// alongside: for resume, true or false to run alongside or queue (undefined follows the bot's mode).
		async send(kind, path = this.path(), alongside = undefined) {
			if (kind === "delete" && !confirm("Delete this schedule? Achievements it already unlocked stay unlocked. If it's running, the next in the bot's queue starts.")) return;
			const query = kind === "resume" && alongside !== undefined ? `?alongside=${alongside}` : "";
			try {
				const json = await api(kind === "delete" ? path : `${path}/${SCHEDULE_ACTIONS[kind]}${query}`, { method: kind === "delete" ? "DELETE" : "POST" });
				toast(json.Message);
			} catch (error) {
				toast(error.message, true);
			}
		},

		async action(kind) {
			let alongside;
			if (kind === "resume") {
				alongside = await chooseStart(state.game.appID);
				if (alongside === null) return;
			}
			await this.send(kind, this.path(), alongside);
			await this.load();
		},

		// Which bots the page shows: "" for all of them, or one bot's name (saved in this browser)
		showing() {
			const saved = load(STORE_SCHEDULES_SHOW) || "";
			return state.bots.some((bot) => bot.Name === saved) ? saved : "";
		},

		renderShow() {
			const select = $("schedules-show");
			select.replaceChildren(el("option", { value: "" }, "All bots"), ...state.bots.map((bot) => el("option", { value: bot.Name }, bot.Name)));
			select.value = this.showing();
		},

		// animate: a Show change keeps the rows on screen until the new ones arrive, then slides them into place like the
		// games grid (rows that stay move, the others fade); otherwise placeholders show while it loads
		async loadOverview(animate = false) {
			const list = $("schedules");
			const request = ++overviewRequest;
			this.renderShow();
			const only = this.showing();
			// Placeholders only when there are no real rows to keep (the first load, or after an error)
			const smooth = animate && list.querySelector(":scope > li:not(.sam-skeleton)") !== null;
			if (smooth) list.setAttribute("aria-busy", "true");
			else showSkeleton(list, "wideRow", 3);
			const show = (...rows) => {
				const before = smooth && !reducedMotion() ? captureLayout(list) : null;
				settleAnimations();
				fill(list, ...rows);
				if (before) playLayoutChange(list, before);
			};
			try {
				const json = await api(only ? `/Schedules?bot=${encodeURIComponent(only)}` : "/Schedules");
				// A quicker second Show change wins
				if (request !== overviewRequest) return;
				const views = (json.Result || []).filter((view) => !only || view.BotName === only);
				if (views.length === 0) {
					// One bot: keep its heading, so its setting can still be changed
					show(...(only ? [this.groupHeading(only)] : []), el("li", { class: "muted", "data-key": "empty" }, `No schedules${only ? ` for ${only}` : ""} yet. Open a game and use its Schedule tab.`));
					return;
				}
				// The server lists them by bot: the running schedule first, then the bot's queue in order
				const queueLength = {};
				for (const view of views) if (view.QueuePosition > 0) queueLength[view.BotName] = (queueLength[view.BotName] || 0) + 1;
				const rows = [];
				let group = null;
				for (const view of views) {
					if (view.BotName !== group) {
						group = view.BotName;
						rows.push(this.groupHeading(group));
					}
					rows.push(this.overviewRow(view, queueLength[view.BotName] || 0));
				}
				show(...rows);
			} catch (error) {
				if (request !== overviewRequest) return;
				fill(list, el("li", { class: "error-text" }, error.message));
			}
		},

		// A bot's heading, with how it runs its schedules
		groupHeading(botName) {
			const select = el("select", { class: "form-item__input sam-select sam-mode", "aria-label": `How ${botName} runs its schedules`, title: "One at a time: schedules started while one runs wait in the bot's queue. Several at once: they all run. Ask each time: you choose when you start one." },
				...SCHEDULE_MODES.map(([value, label]) => el("option", { value }, label)));
			select.value = botMode(botName);
			select.addEventListener("change", async () => {
				try {
					const json = await api(`/${encodeURIComponent(botName)}/ScheduleMode`, { method: "POST", body: { Mode: select.value } });
					const bot = state.bots.find((candidate) => candidate.Name === botName);
					if (bot) bot.ScheduleMode = select.value;
					toast(json.Message);
				} catch (error) {
					toast(error.message, true);
					select.value = botMode(botName);
				}
				await this.loadOverview();
			});
			return el("li", { class: "sam-group", "data-key": `bot:${botName}` }, el("span", {}, botName), select);
		},

		overviewRow(view, queueLength) {
			const status = stateOf(view);
			const queued = view.QueuePosition > 0;
			const next = view.Position >= view.Count ? ""
				: queued ? ` · next ${view.NextName} when its turn comes`
				: ` · next ${view.NextName} in ${fmtDuration(view.RemainingSeconds)}`;
			// The queue's running schedule: Move down swaps it with the first queued one
			const inLane = view.Active && !view.Alongside && view.Position < view.Count;
			const path = `/${encodeURIComponent(view.BotName)}/Games/${view.AppID}/Schedule`;
			// Buttons in the row act on the queue; the rest of the row opens the game.
			// confirmText: the press starts a schedule, so ask first, as starting one does
			const queueButton = (kind, label, iconName, disabled, cls = "", confirmText = null) => {
				const button = el("button", {
					type: "button", class: `sam-ghost sam-queue-button ${cls}`.trim(), title: label, "aria-label": `${label}: ${view.GameName || `App ${view.AppID}`}`, disabled,
					onclick: async (event) => {
						event.stopPropagation();
						if (confirmText && !confirm(confirmText)) return;
						await this.send(kind, path);
						await this.loadOverview();
					}
				}, icon(iconName));
				button.addEventListener("keydown", (event) => event.stopPropagation());
				return button;
			};
			return el("li", { class: "row", "data-key": `game:${view.BotName}:${view.AppID}`, tabindex: "0", onclick: () => this.openFromOverview(view), onkeydown: (event) => { if (event.key === "Enter" && event.target === event.currentTarget) this.openFromOverview(view); } },
				gameArt(view.AppID, view.GameName, "row"),
				el("div", { class: "text" },
					el("div", { class: "name" }, view.GameName || `App ${view.AppID}`),
					el("div", { class: "meta" }, `${view.Position}/${view.Count}${next}`),
					view.LastError ? el("div", { class: "meta error-text" }, view.LastError) : null),
				queued ? el("span", { class: "sam-queue-buttons" },
					view.QueuePosition === 1
						? queueButton("moveup", "Move to the top and start running", "angle-down", false, "sam-flip",
							`Move ${view.GameName || `App ${view.AppID}`} to the top and start running it? Achievements will be unlocked on this bot's account. The schedule running now goes back to number 1 in the queue, where it left off.`)
						: queueButton("moveup", "Move up in the queue", "angle-down", false, "sam-flip"),
					queueButton("movedown", "Move down in the queue", "angle-down", view.QueuePosition === queueLength),
					queueButton("runalongside", "Run alongside the queue now", "plus", false),
					queueButton("runnow", "Run now in the queue's place", "play", false, "sam-ghost--confirm"))
					: inLane && queueLength > 0 ? el("span", { class: "sam-queue-buttons" },
						queueButton("movedown", "Move down and run the next in the queue", "angle-down", false, "",
							`Move ${view.GameName || `App ${view.AppID}`} back to number 1 in the queue and start running the next schedule? Achievements will be unlocked on this bot's account.`))
					: null,
				el("span", { class: `state-pill ${status.cls}` }, status.text));
		},

		async openFromOverview(view) {
			if (!switchBot(view.BotName)) {
				toast(`${view.BotName} isn't connected, so its game can't be opened right now.`, true);
				return;
			}
			await openGame(view.AppID, view.GameName || null);
			selectTab("schedule");
		}
	};

	// ---------- editing one wait ----------
	// A small panel under the row (a sheet along the bottom on phones). The list behind it can be redrawn while it's open:
	// it follows its row by the achievement's ID, and closes if the wait can't be edited any more.
	const waitEditor = {
		item: null,
		preview: false, // the item is in the preview's list, not the saved schedule's
		fields: [["wait-hours", 3600], ["wait-minutes", 60], ["wait-seconds", 1]],

		open(item, preview) {
			this.item = item;
			this.preview = preview;
			$("wait-title").textContent = `Wait before ${item.Name}`;
			$("wait-automatic").hidden = !item.Edited;
			$("wait-automatic").textContent = `Use automatic (${fmtWait(item.AutomaticWaitSeconds)})`;
			$("wait-save").disabled = false;
			this.fill(item.WaitSeconds);
			$("wait-dialog").showModal();
			this.sync();
			const row = schedule.itemRow(item.Id, preview);
			if (row && this.isSheet()) {
				// The sheet mustn't cover its row: make room below the list for as long as it's open, and scroll the row clear
				document.body.style.paddingBottom = `${$("wait-dialog").offsetHeight + 16}px`;
				const covered = row.getBoundingClientRect().bottom + 12 - $("wait-dialog").getBoundingClientRect().top;
				if (covered > 0) scrollBox.scrollTop += covered;
			}
			const field = $(item.WaitSeconds >= 3600 ? "wait-hours" : "wait-minutes");
			field.focus();
			field.select();
		},

		close() {
			if ($("wait-dialog").open) $("wait-dialog").close();
		},

		isSheet: () => window.matchMedia("(max-width: 530px)").matches,

		fill(seconds) {
			let left = seconds;
			for (const [id, unit] of this.fields) {
				$(id).value = Math.floor(left / unit);
				left %= unit;
			}
			this.changed();
		},

		// The wait typed in, or null when a field isn't a whole number. Any amount fits a field: 90 minutes is fine.
		seconds() {
			let total = 0;
			for (const [id, unit] of this.fields) {
				const field = $(id);
				const value = field.value === "" && !field.validity.badInput ? 0 : Number(field.value || NaN);
				if (!Number.isInteger(value) || value < 0) return null;
				total += value * unit;
			}
			return total;
		},

		changed() {
			for (const [id] of this.fields) $(id).style.width = `${Math.max(1, $(id).value.length)}ch`;
			const view = this.preview ? schedule.preview : schedule.view;
			const seconds = this.seconds();
			const first = view.Items[0].Id === this.item.Id;
			const problem = seconds === null ? "Whole numbers only."
				: !first && seconds < 5 ? "The wait must be at least 5 seconds."
				: seconds > 3650 * 86400 ? "The wait must be at most 3650 days." : "";
			// The next achievement may have waited part of its time already, and that still counts
			const isNext = this.item.State === "next";
			const waited = isNext ? Math.max(0, this.item.WaitSeconds - view.RemainingSeconds) : 0;
			const total = view.TotalRemainingSeconds - (isNext ? view.RemainingSeconds : this.item.WaitSeconds) + Math.max(0, (seconds || 0) - waited);
			$("wait-note").textContent = problem || `All done in about ${fmtWait(total)} of running time${waited ? `, ${fmtWait(waited)} already waited` : ""}`;
			$("wait-note").classList.toggle("error", !!problem);
			$("wait-save").disabled = !!problem;
		},

		// After the list is redrawn: find the row again, mark it and move the panel to it
		sync() {
			for (const row of document.querySelectorAll("#tab-schedule .row.editing")) row.classList.remove("editing");
			if (!$("wait-dialog").open) return;
			const row = schedule.editable(this.preview) ? schedule.itemRow(this.item.Id, this.preview) : null;
			if (!row || !row.querySelector(".sam-wait")) {
				this.close();
				return;
			}
			row.classList.add("editing");
			this.place(row);
		},

		// Under the row, or above it when there's no room, and always on screen
		place(row) {
			const dialog = $("wait-dialog");
			const at = row.getBoundingClientRect();
			const height = dialog.offsetHeight;
			const below = at.bottom + 4;
			const top = below + height <= window.innerHeight - 8 ? below : at.top - height - 4;
			dialog.style.top = `${Math.max(8, Math.min(top, window.innerHeight - height - 8))}px`;
			dialog.style.left = `${Math.max(8, at.right - dialog.offsetWidth)}px`;
		},

		async save(seconds) {
			const item = this.item;
			if (seconds !== null && item.Edited && seconds === item.WaitSeconds) {
				this.close();
				return;
			}
			$("wait-save").disabled = $("wait-automatic").disabled = true;
			const saved = await schedule.setWait(item.Id, seconds, this.preview);
			$("wait-save").disabled = $("wait-automatic").disabled = false;
			if (saved) this.close();
		}
	};

	renderSort();
	for (const chip of document.querySelectorAll(".chip[data-sort]")) {
		chip.addEventListener("click", () => {
			const by = chip.dataset.sort;
			// The longest waits first, names from A; the active one again turns it round
			itemSort.descending = by === itemSort.by ? !itemSort.descending : by === "wait";
			itemSort.by = by;
			renderSort();
			schedule.renderItems();
			schedule.renderItems(true);
		});
	}
	for (const [id, preview] of [["sched-reset-waits", false], ["sched-preview-reset-waits", true]]) {
		$(id).addEventListener("click", () => {
			const edited = schedule.editedCount(preview);
			if (edited > 1 && !confirm(`Put all ${edited} edited waits back to automatic?`)) return;
			schedule.setWait(null, null, preview);
		});
	}
	for (const [id] of waitEditor.fields) {
		$(id).addEventListener("input", () => waitEditor.changed());
		$(id).addEventListener("focus", () => $(id).select());
	}
	for (const button of document.querySelectorAll(".sam-quick button")) {
		button.addEventListener("click", () => waitEditor.fill(Number(button.dataset.seconds)));
	}
	$("wait-automatic").addEventListener("click", () => waitEditor.save(null));
	$("wait-form").addEventListener("submit", (event) => {
		event.preventDefault();
		if (!$("wait-save").disabled) waitEditor.save(waitEditor.seconds());
	});
	// A press outside the panel closes it without saving, as Esc does
	$("wait-dialog").addEventListener("pointerdown", (event) => {
		if (event.target === $("wait-dialog")) waitEditor.close();
	});
	$("wait-dialog").addEventListener("close", () => {
		document.body.style.paddingBottom = "";
		waitEditor.sync();
		if (waitEditor.item) schedule.focusWait(waitEditor.item.Id, waitEditor.preview);
	});
	window.addEventListener("resize", () => waitEditor.sync());
	window.addEventListener("scroll", () => { if ($("wait-dialog").open) waitEditor.sync(); }, { capture: true, passive: true });

	$("sched-preview").addEventListener("click", () => schedule.loadPreview());
	$("sched-url").addEventListener("keydown", (event) => { if (event.key === "Enter") schedule.loadPreview(); });
	$("sched-start").addEventListener("click", () => schedule.save(true));
	$("sched-save").addEventListener("click", () => schedule.save(false));
	$("sched-resume").addEventListener("click", () => schedule.action("resume"));
	$("sched-pause").addEventListener("click", () => schedule.action("pause"));
	$("schedules-show").addEventListener("change", () => {
		save(STORE_SCHEDULES_SHOW, $("schedules-show").value);
		schedule.loadOverview(true);
	});
	$("sched-run-now").addEventListener("click", () => schedule.action("runnow"));
	$("sched-run-alongside").addEventListener("click", () => schedule.action("runalongside"));
	$("sched-unqueue").addEventListener("click", () => schedule.action("pause"));
	$("sched-delete").addEventListener("click", () => schedule.action("delete"));
	$("sched-new").addEventListener("click", () => {
		$("sched-current").hidden = true;
		$("sched-form").hidden = false;
		$("sched-cancel").hidden = false;
		$("sched-preview-box").hidden = true;
	});
	$("sched-cancel").addEventListener("click", () => schedule.render());
	$("sched-break").addEventListener("change", () => {
		$("sched-threshold").disabled = $("sched-break-minutes").disabled = !$("sched-break").checked;
	});

	async function loadInfo() {
		try {
			const json = await api("/Info");
			const info = json.Result;
			const versionLine = $("version");
			if (info.Version !== PAGE_VERSION) {
				versionLine.textContent = `Page ${PAGE_VERSION} doesn't match plugin DLL ${info.Version}: copy the DLL and the www folder from the same build, then restart ASF.`;
				versionLine.classList.add("warning");
			} else {
				versionLine.textContent = `SAM for ASF ${info.Version}` + (info.SchedulesPath ? ` · schedules in ${info.SchedulesPath}` : "");
			}
			// Opened on its own: show it inside ASF-ui instead, so it always looks native (add ?standalone=1 to opt out)
			if (!EMBEDDED && info.AsfUiIntegrated && params.get("standalone") !== "1" && window.top === window) {
				location.replace(`/#sam${REQUESTED_BOT ? `=${encodeURIComponent(REQUESTED_BOT)}` : ""}`);
				return;
			}
			$("sched-disabled").hidden = info.SchedulingEnabled;
			$("sched-disabled").textContent = info.SchedulingEnabled ? "" : `Scheduling is disabled: ${info.SchedulingError}`;
		} catch (error) {
			// Plugins older than 0.3 have no /Info endpoint
			$("version").textContent = `Page ${PAGE_VERSION}; couldn't read the plugin version (${error.message}). Make sure the DLL is from the same build.`;
			$("version").classList.add("warning");
		}
	}

	async function start() {
		loadInfo();
		try {
			await loadBots();
			await loadGames();
		} catch (error) {
			$("games-status").textContent = error.message;
			toast(error.message, true);
		}
	}

	start();

	// A hidden browser tab: stop the schedule countdown and polling, as when ASF-ui hides this page, and catch up on return
	let embedHidden = false;
	document.addEventListener("visibilitychange", () => {
		if (document.hidden) schedule.stop();
		else if (!embedHidden && state.view === "game" && state.tab === "schedule") schedule.load();
	});

	// ---------- inside ASF-ui ----------
	// asf-ui-menu.js keeps this page loaded while you're elsewhere in ASF-ui (leaving SAM only hides it) and calls these
	if (EMBEDDED) {
		window.samEmbed = {
			// Hidden: stop the schedule countdown and polling, nothing should run unseen
			hidden() {
				embedHidden = true;
				schedule.stop();
			},
			// Shown again: pick up where it was left. reopened: from the menu or a bot card, on a new history entry
			shown(reopened = false) {
				embedHidden = false;
				if (reopened) restartHistory();
				window.focus(); // so the keyboard shortcuts work without a click first
				if (state.view === "game" && state.tab === "schedule") schedule.load();
			},
			// A bot card's SAM button: switch to that bot here instead of reloading the page.
			// False when this page can't (the bot isn't in its list or isn't connected): asf-ui-menu.js reloads it then.
			openBot(name) {
				if (!state.bots.some((bot) => bot.Name === name && bot.Connected)) return false;
				if (name === state.bot) return true;
				if (state.game && !leaveGame()) return true; // kept the pending changes, stays on the game
				if (state.view !== "games") goHome();
				return switchBot(name);
			}
		};
	}

	// asf-ui-menu.js keeps the frame hidden until the page is drawn with its theme, so opening SAM doesn't flash
	if (EMBEDDED) {
		requestAnimationFrame(() => {
			try { window.frameElement.dispatchEvent(new Event("sam-ready")); } catch { /* not ASF-ui's frame */ }
			window.focus();
		});
	}
})();

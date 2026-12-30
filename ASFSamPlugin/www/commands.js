"use strict";

// ASF-ui's Commands page, for SAM's own commands: a list of matches under the input. Loaded by asf-ui-menu.js, which hands
// over the page's component. Other commands are completed by ASF-ui alone.
(() => {
	// ASF-ui builds its command list from the wiki's Commands table; "command" holds the name and parameters as in the wiki.
	// A parameter ending in "s" takes a list separated by commas.
	const COMMANDS = [
		{ command: "samhelp", access: "FamilySharing", description: "Lists ASF-SAM's commands." },
		{ command: "samlist [Bots] <AppID>", access: "Master", description: "Lists the achievements of the game with <AppID> for the given bot instances; [x] marks unlocked ones." },
		{ command: "samunlock [Bots] <AppID> <ApiNames>", access: "Master", description: "Unlocks the given achievements (API names, separated by commas, or all) of the game with <AppID> for the given bot instances. Protected achievements are never changed." },
		{ command: "samlock [Bots] <AppID> <ApiNames>", access: "Master", description: "Locks the given achievements (API names, separated by commas, or all) of the game with <AppID> for the given bot instances. Protected achievements are never changed." },
		{ command: "samschedule [Bots]", access: "Master", description: "Shows the status of achievement schedules for the given bot instances (manage them on the SAM page)." },
	];
	const NAMES = COMMANDS.map((entry) => entry.command.split(" ")[0]);
	const paramsOf = (name) => {
		const entry = COMMANDS.find((candidate) => candidate.command.split(" ")[0] === name);
		return entry ? entry.command.split(" ").slice(1) : [];
	};

	const span = (className, text) => {
		const element = document.createElement("span");
		element.className = className;
		element.textContent = text;
		return element;
	};

	// ---------- matches ----------
	// What is being typed, as { what, start, piece, taken, bots, appID }: what to look for, where it starts in the text, and what
	// the command says already. Null when there is nothing to offer.
	function reading(text, botNames) {
		const words = text.trimStart().split(" ");
		const name = words[0].toLowerCase();
		if (words.length === 1) return name.length > 2 && !NAMES.includes(name) ? { what: ["command"], start: text.length - words[0].length, piece: name, taken: [], bots: null } : null;
		if (!NAMES.includes(name)) return null;

		const known = [...botNames.map((bot) => bot.toLowerCase()), "asf"];
		const isBots = (word) => word.split(",").every((part) => part.startsWith("@") || known.includes(part.toLowerCase()));
		const named = words.length > 2 && isBots(words[1]);
		const [first, ...params] = paramsOf(name);
		const last = words[words.length - 1];
		const place = words.length - (named ? 3 : 2);
		const what = [];
		if (words.length === 2 && first) what.push("bot");
		const param = params[place];
		if (param) what.push(param === "<AppID>" ? "game" : "achievement");
		if (!what.length) return null;

		// A comma starts the next one where a list fits
		const list = (param && /s>$/.test(param)) || words.length === 2;
		const cut = list ? last.lastIndexOf(",") + 1 : 0;
		return {
			what, start: text.length - last.length + cut, piece: last.slice(cut).toLowerCase(), taken: last.slice(0, cut).toLowerCase().split(",").filter(Boolean),
			bots: named ? words[1] : null, appID: what[0] === "achievement" ? words[named ? 2 : 1] : null, unlock: name === "samunlock"
		};
	}

	// Exact starts first, then matches inside; a value already typed out in full isn't offered again
	function matching(items, { piece, taken }) {
		const rest = items.filter((item) => !taken.includes(item.value.toLowerCase()));
		if (!piece) return rest;
		const starts = (item) => item.value.toLowerCase().startsWith(piece) || item.label.toLowerCase().startsWith(piece);
		const has = (item) => item.value.toLowerCase().includes(piece) || item.label.toLowerCase().includes(piece);
		if (rest.some((item) => item.value.toLowerCase() === piece)) return [];
		return [...rest.filter(starts), ...rest.filter((item) => !starts(item) && has(item))];
	}

	const stored = (key) => { try { return localStorage.getItem(key); } catch { return null; } };
	function password() {
		const own = stored("sam-ipc-password");
		if (own) return own;
		const saved = stored("asf-ui:ipc-password");
		try { return JSON.parse(saved); } catch { return saved; }
	}

	async function get(base, path) {
		const headers = { Accept: "application/json" };
		const key = password();
		if (typeof key === "string" && key) headers.Authentication = key;
		const response = await fetch(`${base}Api/${path}`, { cache: "no-store", headers });
		let json = null;
		try { json = await response.json(); } catch { /* not JSON */ }
		if (!response.ok || !json || json.Success === false) throw new Error((json && json.Message) || `HTTP ${response.status}`);
		return json.Result;
	}

	// The games list the SAM page saved for this bot, if it was opened before: no request is needed then
	function savedGames(bot) {
		try {
			const saved = JSON.parse(stored(`sam-games:${bot}`));
			return saved.v === 1 ? saved.games.map(([AppID, Name]) => ({ AppID, Name })) : null;
		} catch { return null; }
	}

	const SHOWN = 6;
	const TITLES = { command: "Commands", bot: "Bots", game: "Games", achievement: "Achievements" };

	function attach(vm, base) {
		const terminal = vm.$el.querySelector(".terminal");
		const input = vm.$el.querySelector(".terminal__input:not(.terminal__input--autocomplete)");
		if (!terminal || !input) return;
		addStyle();

		const list = document.createElement("div");
		list.className = "sam-matches";
		list.id = "sam-matches";
		list.hidden = true;
		terminal.append(list);

		// Each asked for once while this page is open; a failure may be tried again a little later
		const answers = new Map();
		function once(key, ask) {
			const known = answers.get(key);
			if (known && !(known.error && Date.now() - known.at > 10000)) return known;
			const answer = { at: Date.now() };
			answers.set(key, answer);
			Promise.resolve().then(ask).then((value) => { answer.value = value; }, (error) => { answer.error = error; answer.at = Date.now(); }).then(safely(show));
			return answer;
		}

		const bots = () => { try { return vm.$store.getters["bots/bots"] || []; } catch { return []; } };

		// The bot a command goes to: the first one named, else the one ASF gives the page's commands to
		function botFor(named) {
			const names = bots().map((bot) => bot.name);
			const first = named && names.find((name) => name.toLowerCase() === named.split(",")[0].toLowerCase());
			if (first) return { value: first };
			const settings = once("asf", () => get(base, "ASF"));
			if (!settings.value && !settings.error) return settings;
			const usual = settings.value && settings.value.GlobalConfig && settings.value.GlobalConfig.DefaultBot;
			return { value: names.find((name) => name === usual) || [...names].sort()[0] };
		}

		function find(what, state) {
			if (what === "command") return { value: COMMANDS.filter((entry) => entry.command.startsWith(state.piece)).map((entry) => ({ value: entry.command.split(" ")[0], label: entry.command.split(" ").slice(1).join(" ") })) };
			if (what === "bot") return { value: [...bots().map((bot) => ({ value: bot.name, label: bot.status === "offline" || bot.status === "disabled" ? "bot, offline" : "bot" })), { value: "ASF", label: "every bot" }] };

			const bot = botFor(state.bots);
			if (!bot.value) return bot;
			const path = `SAM/${encodeURIComponent(bot.value)}/Games`;
			if (what === "game") {
				const games = once(`games:${bot.value}`, async () => savedGames(bot.value) || get(base, path));
				return games.value ? { value: games.value.map((game) => ({ value: String(game.AppID), label: game.Name })) } : games;
			}
			if (!/^[1-9]\d*$/.test(state.appID)) return { value: [] };
			const game = once(`achievements:${bot.value}:${state.appID}`, () => get(base, `${path}/${state.appID}`));
			if (!game.value) return game;
			const open = game.value.Achievements.filter((item) => !item.Protected && item.Unlocked !== state.unlock && (!state.unlock || item.CanUnlock));
			return { value: [...open.map((item) => ({ value: item.ApiName, label: item.Name })), ...(open.length ? [{ value: "all", label: `all ${open.length}` }] : [])] };
		}

		let shown = [];
		let start = 0;
		let closedFor = null;

		function hide() {
			shown = [];
			list.hidden = true;
			list.replaceChildren();
			input.removeAttribute("aria-activedescendant");
			input.removeAttribute("aria-controls");
		}

		function pick(value) {
			vm.command = vm.command.slice(0, start) + value;
			input.focus();
			vm.$nextTick(() => input.setSelectionRange(input.value.length, input.value.length));
		}

		function show() {
			if (!terminal.isConnected) return;
			const text = vm.command;
			const state = text === closedFor ? null : reading(text, bots().map((bot) => bot.name));
			if (!state) return hide();
			const found = state.what.map((what) => find(what, state));
			const items = matching(found.flatMap((answer) => answer.value || []), state);
			const waiting = found.some((answer) => !answer.value && !answer.error);
			const failed = found.find((answer) => answer.error);
			if (!items.length && !waiting && !failed) return hide();

			shown = items.slice(0, SHOWN);
			start = state.start;
			const title = document.createElement("div");
			title.className = "sam-matches__title";
			title.setAttribute("role", "status");
			title.textContent = [
				state.what.map((what) => TITLES[what]).join(" and "),
				items.length > shown.length ? `, ${shown.length} of ${items.length}` : "",
				waiting ? ", loading…" : failed ? `: ${failed.error.message}` : ""
			].join("");
			const options = document.createElement("div");
			options.setAttribute("role", "listbox");
			options.setAttribute("aria-label", "Matches");
			options.append(...shown.map((item, index) => {
				const option = document.createElement("div");
				option.className = "sam-matches__item";
				option.id = `sam-match-${index}`;
				option.setAttribute("role", "option");
				option.setAttribute("aria-selected", String(index === 0));
				option.append(span("sam-matches__value", item.value), span("sam-matches__label", item.label), span("sam-matches__key", index ? "" : "Tab"));
				// Not on mousedown: that would take the focus from the input
				option.addEventListener("mousedown", (event) => event.preventDefault());
				option.addEventListener("click", (event) => { event.stopPropagation(); pick(item.value); });
				return option;
			}));
			list.replaceChildren(title, options);
			list.hidden = false;
			input.setAttribute("aria-controls", list.id);
			if (shown.length) input.setAttribute("aria-activedescendant", "sam-match-0"); else input.removeAttribute("aria-activedescendant");
			list.scrollIntoView({ block: "nearest" });
		}

		const safely = (work) => (...args) => { try { work(...args); } catch { hide(); } };
		vm.$watch("command", safely(() => { closedFor = null; show(); }));

		// Before ASF-ui's own Tab, which only completes what starts with the typed text
		terminal.addEventListener("keydown", safely((event) => {
			if (event.target !== input || event.isComposing) return;
			if (event.key === "Tab" && !event.shiftKey && !event.ctrlKey && !event.altKey && shown.length) {
				event.preventDefault();
				event.stopPropagation();
				pick(shown[0].value);
			} else if (event.key === "Escape" && !list.hidden) {
				closedFor = vm.command;
				hide();
			} else if (event.key === "Enter" && /^\s*sam(un)?lock\s/i.test(vm.command)) {
				// What it is about to change has to be read again
				for (const key of answers.keys()) if (key.startsWith("achievements:")) answers.delete(key);
			}
		}), true);
	}

	function addStyle() {
		if (document.getElementById("sam-commands-style")) return;
		const style = document.createElement("style");
		style.id = "sam-commands-style";
		// ASF-ui's terminal is black in both themes, so these colours are too
		style.textContent = `
			.sam-matches { border: 1px solid #4a555c; background: #14191c; color: #fff; line-height: 1.3; margin: .5em 0 .5em 1.2em; max-width: 48em; }
			.sam-matches__title { color: #a3a9ad; padding: .4em .8em; }
			.sam-matches__item { align-items: center; cursor: pointer; display: grid; gap: 1em; grid-template-columns: minmax(0, 24ch) minmax(0, 1fr) 3ch; overflow-wrap: anywhere; padding: .4em .8em; }
			.sam-matches__item[aria-selected="true"], .sam-matches__item:hover { background: #1f4d66; }
			.sam-matches__label, .sam-matches__key { color: #c3c9cd; }
			@media (max-width: 700px) {
				.sam-matches { margin-left: 0; }
				.sam-matches__item { grid-template-columns: minmax(0, 1fr) minmax(0, 1fr); min-height: 44px; box-sizing: border-box; }
				.sam-matches__key { display: none; }
			}
		`;
		document.head.append(style);
	}

	const api = { COMMANDS, attach, matching, reading };
	if (typeof module === "object" && module.exports) module.exports = api; else window.SamCommands = api;
})();

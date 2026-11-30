"use strict";

// SAM for ASF: talks to the plugin's /Api/SAM endpoints on the same ASF IPC server.
(() => {
	const $ = (id) => document.getElementById(id);
	const API = "../Api/SAM";
	const STORE_PASSWORD = "sam-ipc-password";
	const STORE_BOT = "sam-bot";

	const state = {
		bots: [],
		bot: null,
		games: [],
		game: null, // { appID, name, achievements, stats }
		achFilter: "all",
		achChanges: new Map(), // apiName -> desired unlocked
		statChanges: new Map(), // name -> desired value
		tab: "achievements"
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
		const password = load(STORE_PASSWORD);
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

	const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

	// Steam can take a moment before a read reflects a write we just made
	const SETTLE_MS = 1500;

	function busy(on) {
		document.body.style.cursor = on ? "progress" : "";
	}

	// ---------- bots ----------
	async function loadBots() {
		const json = await api("/Bots");
		state.bots = json.Result || [];
		const select = $("bot");
		select.replaceChildren(...state.bots.map((bot) =>
			el("option", { value: bot.Name, disabled: !bot.Connected }, bot.Connected ? bot.Name : `${bot.Name} (offline)`)));

		const remembered = load(STORE_BOT);
		const pick = state.bots.find((bot) => bot.Name === remembered && bot.Connected) || state.bots.find((bot) => bot.Connected);
		state.bot = pick ? pick.Name : null;
		if (state.bot) select.value = state.bot;

		if (!state.bot) {
			$("games-status").textContent = state.bots.length ? "No connected bots." : "ASF has no bots.";
		}
	}

	// ---------- games ----------
	async function loadGames() {
		$("games").replaceChildren();
		if (!state.bot) return;
		$("games-status").textContent = "Loading games…";
		busy(true);
		try {
			const json = await api(`/${encodeURIComponent(state.bot)}/Games`);
			state.games = json.Result || [];
			renderGames();
		} catch (error) {
			$("games-status").textContent = error.message;
		} finally {
			busy(false);
		}
	}

	function renderGames() {
		const query = $("game-search").value.trim().toLowerCase();
		const isAppID = /^\d+$/.test(query);
		$("open-appid").hidden = !isAppID;

		const shown = query
			? state.games.filter((game) => game.Name.toLowerCase().includes(query) || String(game.AppID) === query)
			: state.games;

		$("games-status").textContent = `${shown.length} of ${state.games.length} games`;
		$("games").replaceChildren(...shown.map((game) =>
			el("button", { class: "card", type: "button", onclick: () => openGame(game.AppID, game.Name) },
				el("img", { src: headerImage(game.AppID), alt: "", loading: "lazy", onerror: (event) => { event.target.style.visibility = "hidden"; } }),
				el("span", {}, game.Name, el("small", {}, `AppID ${game.AppID}`)))));
	}

	// ---------- one game ----------
	async function openGame(appID, name) {
		state.achChanges.clear();
		state.statChanges.clear();
		state.game = { appID, name: name || `App ${appID}`, achievements: [], stats: [] };
		showView("game");
		$("game-name").textContent = state.game.name;
		$("game-logo").src = headerImage(appID);
		$("game-summary").textContent = "Loading achievements…";
		$("achievements").replaceChildren();
		$("stats").replaceChildren();
		await reloadGame();
	}

	async function reloadGame() {
		if (!state.game) return;
		busy(true);
		try {
			const json = await api(`/${encodeURIComponent(state.bot)}/Games/${state.game.appID}`);
			state.game.achievements = json.Result.Achievements || [];
			state.game.stats = json.Result.Stats || [];
			state.achChanges.clear();
			state.statChanges.clear();
			renderGame();
		} catch (error) {
			$("game-summary").textContent = error.message;
			toast(error.message, true);
		} finally {
			busy(false);
		}
	}

	function desiredUnlocked(achievement) {
		return state.achChanges.has(achievement.ApiName) ? state.achChanges.get(achievement.ApiName) : achievement.Unlocked;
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

	function renderGame() {
		const game = state.game;
		const unlocked = game.achievements.filter((achievement) => achievement.Unlocked).length;
		$("game-summary").textContent = `AppID ${game.appID} · ${unlocked}/${game.achievements.length} achievements unlocked · ${game.stats.length} stats`;
		renderAchievements();
		renderStats();
		renderPending();
	}

	function renderAchievements() {
		const list = shownAchievements();

		if (list.length === 0) {
			$("achievements").replaceChildren(el("li", { class: "muted" }, state.game.achievements.length ? "Nothing matches the filter." : "This game has no achievements."));
			return;
		}

		$("achievements").replaceChildren(...list.map((achievement) => {
			const wanted = desiredUnlocked(achievement);
			const changed = state.achChanges.has(achievement.ApiName);
			const icon = wanted ? achievement.IconUrl : (achievement.IconGrayUrl || achievement.IconUrl);
			const id = `ach-${achievement.ApiName}`;
			const time = achievement.UnlockTime ? new Date(achievement.UnlockTime * 1000).toLocaleString() : null;

			return el("li", { class: `row${changed ? " changed" : ""}${achievement.Protected ? " protected" : ""}` },
				el("input", {
					type: "checkbox",
					id,
					checked: wanted,
					disabled: achievement.Protected,
					title: achievement.Protected ? "Protected: can't be changed" : (wanted ? "Unlocked" : "Locked"),
					onchange: (event) => setAchievement(achievement, event.target.checked)
				}),
				icon ? el("img", { src: icon, alt: "", loading: "lazy" }) : null,
				el("label", { class: "text", for: id },
					el("div", { class: "name" }, achievement.Name,
						achievement.Hidden ? el("span", { class: "badge" }, "hidden") : null,
						achievement.Protected ? el("span", { class: "badge" }, "protected") : null),
					achievement.Description ? el("div", { class: "desc" }, achievement.Description) : null,
					el("div", { class: "meta" }, el("code", {}, achievement.ApiName), time ? ` · unlocked ${time}` : "")));
		}));
	}

	function setAchievement(achievement, unlocked) {
		if (achievement.Protected) return;
		if (unlocked === achievement.Unlocked) state.achChanges.delete(achievement.ApiName);
		else state.achChanges.set(achievement.ApiName, unlocked);
	}

	function bulk(mode) {
		for (const achievement of shownAchievements()) {
			if (achievement.Protected) continue;
			const target = mode === "invert" ? !desiredUnlocked(achievement) : mode === "unlock";
			setAchievement(achievement, target);
		}
		renderAchievements();
		renderPending();
	}

	function renderStats() {
		const stats = state.game.stats;
		const enabled = $("stats-ack").checked;

		if (stats.length === 0) {
			$("stats").replaceChildren(el("li", { class: "muted" }, "This game has no editable stats."));
			return;
		}

		$("stats").replaceChildren(...stats.map((stat) => {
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

	function renderPending() {
		const count = state.achChanges.size + state.statChanges.size;
		$("pending").textContent = count ? `${count} pending change${count === 1 ? "" : "s"}` : "No changes";
		$("commit").disabled = count === 0;
		$("discard").disabled = count === 0;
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
			await sleep(SETTLE_MS);
		} catch (error) {
			toast(error.message, true);
		} finally {
			busy(false);
			await reloadGame();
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
	function showView(view) {
		const inGame = view === "game";
		$("games-view").hidden = inGame;
		$("game-view").hidden = !inGame;
		$("actions").hidden = !inGame;
		$("back").hidden = !inGame;
		$("title").textContent = inGame && state.game ? state.game.name : "SAM for ASF";
		if (!inGame) state.game = null;
	}

	function leaveGame() {
		const count = state.achChanges.size + state.statChanges.size;
		if (count && !confirm(`Discard ${count} pending change${count === 1 ? "" : "s"}?`)) return false;
		showView("games");
		return true;
	}

	function selectTab(tab) {
		state.tab = tab;
		for (const button of document.querySelectorAll(".tab")) button.classList.toggle("active", button.dataset.tab === tab);
		$("tab-achievements").hidden = tab !== "achievements";
		$("tab-stats").hidden = tab !== "stats";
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
		if (state.game) {
			const count = state.achChanges.size + state.statChanges.size;
			if (count && !confirm(`Reload and discard ${count} pending change${count === 1 ? "" : "s"}?`)) return;
			await reloadGame();
		} else {
			await start();
		}
	});

	$("back").addEventListener("click", leaveGame);
	$("game-search").addEventListener("input", renderGames);
	$("game-search").addEventListener("keydown", (event) => {
		if (event.key === "Enter" && /^\d+$/.test(event.target.value.trim())) openAppID();
	});

	function openAppID() {
		const appID = Number($("game-search").value.trim());
		const known = state.games.find((game) => game.AppID === appID);
		openGame(appID, known ? known.Name : null);
	}

	$("open-appid").addEventListener("click", openAppID);
	$("ach-search").addEventListener("input", renderAchievements);

	for (const chip of document.querySelectorAll(".chip")) {
		chip.addEventListener("click", () => {
			state.achFilter = chip.dataset.filter;
			for (const other of document.querySelectorAll(".chip")) other.classList.toggle("active", other === chip);
			renderAchievements();
		});
	}

	for (const tab of document.querySelectorAll(".tab")) tab.addEventListener("click", () => selectTab(tab.dataset.tab));

	$("achievements").addEventListener("change", () => {
		renderAchievements();
		renderPending();
	});

	$("lock-all").addEventListener("click", () => bulk("lock"));
	$("unlock-all").addEventListener("click", () => bulk("unlock"));
	$("invert").addEventListener("click", () => bulk("invert"));
	$("stats-ack").addEventListener("change", renderStats);
	$("commit").addEventListener("click", commit);
	$("reset").addEventListener("click", reset);
	$("discard").addEventListener("click", () => {
		state.achChanges.clear();
		state.statChanges.clear();
		renderGame();
	});

	async function start() {
		try {
			await loadBots();
			await loadGames();
		} catch (error) {
			$("games-status").textContent = error.message;
			toast(error.message, true);
		}
	}

	start();
})();

"use strict";

// Applies ASF-ui's look to the SAM page before its first paint: loaded in <head>, so the page never shows
// light while ASF-ui is dark. style.css carries ASF-ui's tokens; ASF-ui switches them with a theme-<name>
// class and app--dark-mode. We set the same classes on <html>: copied live from ASF-ui when embedded,
// else from ASF-ui's saved settings.
(() => {
	const ASF_UI_THEMES = ["blue", "red", "teal", "purple", "green", "orange"];
	const EMBEDDED = new URLSearchParams(location.search).get("embedded") === "1" && window.parent !== window;

	function load(key) {
		try { return localStorage.getItem(key); } catch { return null; }
	}

	function setThemeClasses(theme, dark) {
		const root = document.documentElement;
		for (const name of ASF_UI_THEMES) root.classList.toggle(`theme-${name}`, name === theme);
		root.classList.toggle("app--dark-mode", dark === true);
		root.style.colorScheme = dark === true ? "dark" : "light";
	}

	function themeFromParent() {
		try {
			const app = window.parent.document.querySelector(".app");
			if (!app) return false;
			const theme = ASF_UI_THEMES.find((name) => app.classList.contains(`theme-${name}`)) || "blue";
			setThemeClasses(theme, app.classList.contains("app--dark-mode"));
			return true;
		} catch {
			return false;
		}
	}

	function themeFromStorage() {
		const parse = (key) => {
			const raw = load(`asf-ui:${key}`);
			if (raw === null) return undefined;
			try { return JSON.parse(raw); } catch { return raw; }
		};
		const theme = parse("layout:theme");
		const dark = parse("layout:dark-mode");
		// No ASF-ui setting saved yet: follow the OS for dark mode, like a fresh ASF-ui would show light
		const prefersDark = typeof dark !== "boolean" && window.matchMedia && window.matchMedia("(prefers-color-scheme: dark)").matches;
		setThemeClasses(ASF_UI_THEMES.includes(theme) ? theme : "blue", typeof dark === "boolean" ? dark : prefersDark);
	}

	if (EMBEDDED && themeFromParent()) {
		// Follow ASF-ui's theme switcher and dark mode toggle live
		try {
			const app = window.parent.document.querySelector(".app");
			new MutationObserver(themeFromParent).observe(app, { attributes: true, attributeFilter: ["class"] });
		} catch { /* ignore */ }
	} else {
		themeFromStorage();
	}
})();

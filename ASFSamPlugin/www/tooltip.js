"use strict";

// Tooltip markup and behaviour follow ASF-ui's v-tooltip (JustArchiNET/ASF-ui, Apache License 2.0).
// See THIRD-PARTY-NOTICES.md.
// Tooltips that look and behave like ASF-ui's (v-tooltip): the same .tooltip / .tooltip-arrow / .tooltip-inner
// markup with x-placement, so ASF-ui's own CSS styles them on its page and SAM's copy of that CSS styles them in
// SAM. Shown above the element (below when there's no room), centred, after ASF-ui's tooltip delay setting.
// Usage: SamTooltip.enable(selector). Matching elements' title attributes are turned into tooltips.
(() => {
	if (window.SamTooltip) return;

	function delay() {
		// ASF-ui saves its "tooltip delay" setting (ms) as JSON under asf-ui:settings:tooltip-delay
		try {
			const value = JSON.parse(localStorage.getItem("asf-ui:settings:tooltip-delay"));
			return typeof value === "number" && value >= 0 ? value : 0;
		} catch {
			return 0;
		}
	}

	function enable(selector) {
		let tip = null;
		let current = null;
		let timer = 0;

		function textOf(element) {
			const title = element.getAttribute("title");
			if (title !== null) {
				// Native titles would show a second, browser-styled box
				element.removeAttribute("title");
				if (title) {
					element.dataset.tooltip = title;
					if (!element.hasAttribute("aria-label") && !element.textContent.trim()) element.setAttribute("aria-label", title);
				}
			}
			return element.dataset.tooltip || "";
		}

		function hide() {
			clearTimeout(timer);
			if (tip) tip.remove();
			tip = null;
			current = null;
		}

		function place() {
			if (!tip || !current) return;
			const rect = current.getBoundingClientRect();
			const width = tip.offsetWidth;
			const height = tip.offsetHeight;
			let placement = "top";
			let top = rect.top - height - 5;
			if (top < 4) {
				placement = "bottom";
				top = rect.bottom + 5;
			}
			let left = rect.left + rect.width / 2 - width / 2;
			left = Math.max(4, Math.min(left, window.innerWidth - width - 4));
			tip.setAttribute("x-placement", placement);
			tip.style.left = `${Math.round(left)}px`;
			tip.style.top = `${Math.round(top)}px`;
			// Keep the arrow pointing at the element even when the bubble is pushed in from the window edge
			tip.firstChild.style.left = `${Math.round(rect.left + rect.width / 2 - left - 5)}px`;
		}

		function show(element) {
			const text = textOf(element);
			if (!text || !element.isConnected) return;
			if (tip) tip.remove();
			current = element;
			tip = document.createElement("div");
			tip.className = "tooltip vue-tooltip-theme sam-tooltip";
			tip.setAttribute("role", "tooltip");
			tip.setAttribute("aria-hidden", "false");
			tip.style.position = "fixed";
			tip.style.margin = "0";
			tip.style.left = "0";
			tip.style.top = "0";
			const arrow = document.createElement("div");
			arrow.className = "tooltip-arrow";
			const inner = document.createElement("div");
			inner.className = "tooltip-inner";
			inner.textContent = text;
			tip.append(arrow, inner);
			document.body.appendChild(tip);
			place();
		}

		function schedule(element) {
			clearTimeout(timer);
			textOf(element); // strip the native title right away
			const wait = delay();
			if (wait === 0) show(element);
			else timer = setTimeout(() => show(element), wait);
		}

		const find = (node) => (node && node.closest ? node.closest(selector) : null);

		document.addEventListener("mouseover", (event) => {
			const element = find(event.target);
			if (element === current && tip) return;
			if (element) schedule(element);
			else hide();
		}, true);

		document.addEventListener("mouseout", (event) => {
			const element = find(event.target);
			if (element && (!event.relatedTarget || !element.contains(event.relatedTarget))) hide();
		}, true);

		document.addEventListener("focusin", (event) => {
			const element = find(event.target);
			if (element && element.matches(":focus-visible")) schedule(element);
		}, true);

		document.addEventListener("focusout", hide, true);
		document.addEventListener("click", hide, true);
		document.addEventListener("scroll", hide, true);
		document.addEventListener("keydown", (event) => { if (event.key === "Escape") hide(); }, true);
		window.addEventListener("resize", hide);
	}

	window.SamTooltip = { enable };
})();

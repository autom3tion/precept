"use strict";
// Shared feedback pieces. Every node is built with el() from app.js, so no text is ever parsed as HTML.
window.ui = (() => {
  const region = () => document.getElementById("toasts");

  function toast({ text, kind = "info", action = null, sticky = kind === "error" }) {
    const close = () => { node.classList.add("leaving"); setTimeout(() => node.remove(), 160); };
    const node = el("div", { class: `toast ${kind}`, role: kind === "error" ? "alert" : "status" },
      el("span", { class: "toast-text" }, text),
      action ? el("button", { class: "btn ghost", type: "button", onclick: () => { action.onClick(); close(); } }, action.label) : null,
      el("button", { class: "icon-btn", type: "button", "aria-label": "Dismiss", onclick: close }, "✕"));
    region().append(node);
    if (!sticky) setTimeout(close, 5000);
    return { close };
  }

  function dialog({ title, subtitle = null, body, actions }) {
    const opener = document.activeElement;
    const foot = el("div", { class: "dialog-foot" });
    const box = el("div", { class: "dialog", role: "dialog", "aria-modal": "true", "aria-label": title },
      el("div", { class: "dialog-head" }, el("h2", {}, title), subtitle ? el("p", { class: "muted" }, subtitle) : null),
      el("div", { class: "dialog-body" }, body), foot);
    const backdrop = el("div", { class: "dialog-backdrop" }, box);
    const buttons = new Map();
    function setActions(list) {
      foot.replaceChildren();
      buttons.clear();
      for (const a of list) {
        const b = el("button", { class: `btn ${a.kind || "ghost"}`, type: "button", onclick: a.onClick }, a.label);
        if (a.disabled) b.disabled = true;
        buttons.set(a.label, b);
        foot.append(b);
      }
    }
    function close() { document.removeEventListener("keydown", onKey, true); backdrop.remove(); opener?.focus?.(); }
    function onKey(e) {
      if (e.key === "Escape") { e.preventDefault(); close(); return; }
      if (e.key !== "Tab") return;
      const focusable = [...box.querySelectorAll("button:not([disabled]), input, select, textarea, a[href], [tabindex='0']")];
      if (focusable.length === 0) return;
      const first = focusable[0], last = focusable.at(-1);
      if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus(); }
      else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
    }
    setActions(actions);
    document.addEventListener("keydown", onKey, true);
    backdrop.addEventListener("mousedown", e => { if (e.target === backdrop) close(); });
    document.body.append(backdrop);
    (box.querySelector("input, button.primary, button") || box).focus();
    return { close, el: box, setActions, setBusy: (label, on) => { const b = buttons.get(label); if (b) busy(b, on); } };
  }

  function busy(button, on) {
    button.toggleAttribute("aria-busy", on);
    button.setAttribute("aria-busy", on ? "true" : "false");
    button.disabled = on;
    const existing = button.querySelector(".spinner");
    if (on && !existing) button.prepend(spinner());
    if (!on && existing) existing.remove();
  }

  const spinner = () => el("span", { class: "spinner", "aria-hidden": "true" });

  function progress(fraction) {
    const fill = el("i", {});
    const node = el("div", { class: "progress", role: "progressbar" }, fill);
    node.set = f => {
      node.classList.toggle("indeterminate", f == null);
      if (f == null) { node.removeAttribute("aria-valuenow"); fill.style.width = ""; }
      else { const pct = Math.round(Math.max(0, Math.min(1, f)) * 100); node.setAttribute("aria-valuenow", String(pct)); fill.style.width = `${pct}%`; }
    };
    node.set(fraction);
    return node;
  }

  function banner(text) {
    const node = document.getElementById("banner");
    node.hidden = text == null;
    node.replaceChildren(...(text == null ? [] : [spinner(), el("span", {}, text)]));
    document.body.classList.toggle("offline", text != null);
  }

  return { toast, dialog, busy, spinner, progress, banner };
})();

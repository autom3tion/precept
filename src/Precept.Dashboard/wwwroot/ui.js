"use strict";
// Shared feedback pieces. Every node is built with el() from app.js, so no text is ever parsed as HTML.
window.ui = (() => {
  // Two live regions: a toast is announced once, by the region it lands in, and an error interrupts.
  const region = kind => document.getElementById(kind === "error" ? "toast-alerts" : "toast-status");

  // An action that returns false keeps the toast open: its result is still on the way, and the
  // caller shows that on the returned button and closes the toast once it arrives. onClose hears every
  // way a toast goes, ✕ included, so a caller waiting on one can tell the reader has let it go.
  function toast({ text, kind = "info", action = null, sticky = kind === "error", onClose = null }) {
    let timer = null;
    let closed = false;
    const close = () => {
      if (closed) return;
      closed = true;
      clearTimeout(timer);
      node.classList.add("leaving");
      setTimeout(() => node.remove(), 160);
      onClose?.();
    };
    const button = action ? el("button", { class: "btn ghost", type: "button", onclick: () => { if (action.onClick() !== false) close(); } }, action.label) : null;
    const node = el("div", { class: `toast ${kind}` },
      el("span", { class: "toast-text" }, text),
      button,
      el("button", { class: "icon-btn keep-online", type: "button", "aria-label": "Dismiss", onclick: close }, "✕"));
    region(kind).append(node);
    if (!sticky) timer = setTimeout(close, 5000);
    return { close, keep: () => clearTimeout(timer), action: button };
  }

  // Open dialogs, innermost last. Only the top one takes keys; closing one hands focus back down.
  const stack = [];
  const focusableSelector = "button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), a[href], [tabindex='0']";

  function initialFocus(box) {
    for (const selector of ["input:not([disabled])", "button.primary:not([disabled])", "button:not([disabled])"]) {
      const found = box.querySelector(selector);
      if (found) return found;
    }
    return box;
  }

  function trapTab(box, e) {
    const focusable = [...box.querySelectorAll(focusableSelector)];
    if (focusable.length === 0) { e.preventDefault(); box.focus(); return; }
    const first = focusable[0], last = focusable.at(-1);
    if (!box.contains(document.activeElement)) { e.preventDefault(); (e.shiftKey ? last : first).focus(); }
    else if (e.shiftKey && (document.activeElement === first || document.activeElement === box)) { e.preventDefault(); last.focus(); }
    else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
  }

  // Focus that escaped every dialog (a click on the backdrop, a removed button) never reaches a
  // dialog's own handler, so the page catches it here and pulls it back into the top one.
  document.addEventListener("keydown", e => {
    const top = stack.at(-1);
    if (!top || top.box.contains(document.activeElement)) return;
    if (e.key === "Escape") { e.preventDefault(); top.close(); }
    else if (e.key === "Tab") trapTab(top.box, e);
  });

  function dialog({ title, subtitle = null, body, actions, onClose = null, size = null }) {
    const opener = document.activeElement;
    const foot = el("div", { class: "dialog-foot" });
    const box = el("div", { class: `dialog${size ? ` dialog-${size}` : ""}`, role: "dialog", "aria-modal": "true", "aria-label": title, tabindex: "-1" },
      el("div", { class: "dialog-head" }, el("h2", {}, title), subtitle ? el("p", { class: "muted" }, subtitle) : null),
      el("div", { class: "dialog-body" }, body), foot);
    const backdrop = el("div", { class: "dialog-backdrop" }, box);
    const buttons = new Map();
    function setActions(list) {
      foot.replaceChildren();
      buttons.clear();
      for (const a of list) {
        const kind = a.kind || "ghost";
        // Cancel still has to work while the dashboard is unreachable. It is marked rather than read off
        // the look: a ghost action that sends a command must stay blocked offline like any other. An
        // action on data the page already holds (saving a fetched file) is marked the same way.
        const b = el("button", { class: `btn ${kind}${a.dismiss || a.keepOnline ? " keep-online" : ""}`, type: "button", onclick: a.onClick }, a.label);
        if (a.disabled) b.disabled = true;
        buttons.set(a.label, b);
        foot.append(b);
      }
    }
    const entry = { box, close };
    function close() {
      const at = stack.indexOf(entry);
      if (at < 0) return;
      stack.splice(at, 1);
      backdrop.remove();
      if (opener?.isConnected && opener !== document.body) opener.focus();
      else if (stack.length) stack.at(-1).box.focus();
      else document.activeElement?.blur?.();
      // Esc and a click outside close the dialog here rather than through the caller's own action, and
      // a dialog that holds a search open on the dashboard has to be told either way. Last, so a caller
      // whose opener was rebuilt while it was open can put focus on the new one.
      onClose?.();
    }
    // Bubbling, on the dialog itself: a widget inside (a suggestion list) can take Esc first and stop it.
    backdrop.addEventListener("keydown", e => {
      if (stack.at(-1) !== entry) return;
      if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); close(); }
      else if (e.key === "Tab") { e.stopPropagation(); trapTab(box, e); }
    });
    setActions(actions);
    backdrop.addEventListener("mousedown", e => { if (e.target === backdrop) close(); });
    stack.push(entry);
    document.body.append(backdrop);
    initialFocus(box).focus();
    return { close, el: box, setActions, setBusy: (label, on) => { const b = buttons.get(label); if (b) busy(b, on); } };
  }

  // Innermost first, so each close hands focus to a dialog that is itself about to go.
  function closeAll() {
    while (stack.length) stack.at(-1).close();
  }

  // Restores what the button was before, so a button disabled for its own reason stays disabled.
  function busy(button, on) {
    const isBusy = button.getAttribute("aria-busy") === "true";
    if (on && !isBusy) {
      button.dataset.wasDisabled = button.disabled ? "true" : "false";
      button.disabled = true;
    } else if (!on && isBusy) {
      button.disabled = button.dataset.wasDisabled === "true";
      delete button.dataset.wasDisabled;
    }
    button.setAttribute("aria-busy", on ? "true" : "false");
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

  // pointer-events only stops the mouse. Enter and Space on a focused button, and Enter in a form,
  // all arrive as a click, so one capturing check stops every way of firing an action offline.
  const offlineControls = ".btn:not(.keep-online), .icon-btn:not(.keep-online), .chip-x";
  document.addEventListener("click", e => {
    if (!document.body.classList.contains("offline")) return;
    if (e.target instanceof Element && e.target.closest(offlineControls)) { e.preventDefault(); e.stopImmediatePropagation(); }
  }, true);

  return { toast, dialog, closeAll, busy, spinner, progress, banner };
})();

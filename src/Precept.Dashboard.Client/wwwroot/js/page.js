// The browser APIs the C# page cannot reach on its own. Each export does one small thing; the rules
// about when to call them live in C#. Nothing here writes markup: frames are set as an <img> src.
"use strict";

export function storageGet(name) {
  try { return localStorage.getItem(name); } catch { return null; }
}

// Storage can refuse (a private window); the page still works for this tab without it.
export function storageSet(name, value) {
  try { localStorage.setItem(name, value); } catch { }
}

export function storageRemove(name) {
  try { localStorage.removeItem(name); } catch { }
}

export function isVisible() {
  return document.visibilityState === "visible";
}

// Tells the page when its tab is hidden or shown, and when another tab stores a value: opening the
// dashboard's new link in any tab stores its key, and a locked tab picks it up from there.
export function listen(page) {
  document.addEventListener("visibilitychange", () => page.invokeMethod("OnVisibilityChanged", isVisible()));
  window.addEventListener("storage", e => {
    if (e.key && e.newValue) page.invokeMethod("OnStored", e.key, e.newValue);
  });
}

// Blazor's NavigateTo does not act on a change to the hash alone. Setting location.hash adds a history
// entry and fires popstate, which Blazor reports as a location change; replaceState changes the
// address without one, for an old address the page has already understood.
export function goToHash(fragment) {
  location.hash = fragment;
}

export function replaceHash(fragment) {
  history.replaceState(history.state, "", fragment);
}

// False when the browser does not allow it: a page on http is not a secure context everywhere.
export async function copyText(text) {
  if (!navigator.clipboard) return false;
  try { await navigator.clipboard.writeText(text); return true; } catch { return false; }
}

export function toggleTheme() {
  const root = document.documentElement;
  const dark = root.dataset.theme
    ? root.dataset.theme === "dark"
    : window.matchMedia("(prefers-color-scheme: dark)").matches;
  root.dataset.theme = dark ? "light" : "dark";
  storageSet("precept-theme", root.dataset.theme);
}

// While the dashboard is unreachable, a command would be lost: app.css greys command buttons out
// under body.offline. pointer-events only stops the mouse, and Enter or Space on a focused button
// arrives as a click too, so one capturing check stops every way of firing one.
const offlineControls = ".btn:not(.keep-online), .icon-btn:not(.keep-online), .chip-x";

export function setOffline(offline) {
  document.body.classList.toggle("offline", offline);
}

document.addEventListener("click", e => {
  if (!document.body.classList.contains("offline")) return;
  if (e.target instanceof Element && e.target.closest(offlineControls)) { e.preventDefault(); e.stopImmediatePropagation(); }
}, true);

// Frames never become markup or .NET objects on screen: each key keeps one blob: URL, the previous one
// is revoked, and every <img data-frame="key"> shows the newest. An <img> Blazor adds later is given
// the current frame by the observer below, so the component never has to know a frame's URL.
const frames = new Map();

export function showFrame(key, bytes) {
  const url = URL.createObjectURL(new Blob([bytes], { type: "image/jpeg" }));
  const previous = frames.get(key);
  frames.set(key, url);
  for (const img of document.querySelectorAll("img[data-frame]")) {
    if (img.dataset.frame === key) img.src = url;
  }
  if (previous) URL.revokeObjectURL(previous);
}

export function forgetFrame(key) {
  const url = frames.get(key);
  if (url) URL.revokeObjectURL(url);
  frames.delete(key);
}

export function hasFrame(key) {
  return frames.has(key);
}

new MutationObserver(records => {
  for (const record of records) {
    for (const node of record.addedNodes) {
      if (!(node instanceof Element)) continue;
      const imgs = node.matches("img[data-frame]") ? [node] : node.querySelectorAll("img[data-frame]");
      for (const img of imgs) {
        const url = frames.get(img.dataset.frame);
        if (url) img.src = url;
      }
    }
  }
}).observe(document.body, { childList: true, subtree: true });

// Keeps a growing log scrolled to its end while the reader is at the end, and leaves it alone once
// they scroll up to read: Blazor only appends lines, so this is the one thing it cannot decide.
export function follow(element) {
  let atEnd = true;
  element.addEventListener("scroll", () => {
    atEnd = element.scrollTop + element.clientHeight >= element.scrollHeight - 4;
  });
  new MutationObserver(() => {
    if (atEnd) element.scrollTop = element.scrollHeight;
  }).observe(element, { childList: true, subtree: true, characterData: true });
  element.scrollTop = element.scrollHeight;
}

// A test's files are served only behind the page key, which a plain link or <img src> cannot carry.
// So a file is fetched here and shown from a blob: URL, and nothing a test wrote is ever parsed as
// markup. The status comes back as a number: 0 when the dashboard could not be reached.
async function askArtifact(key, route, run, path, method) {
  try {
    const response = await fetch(`${route}?run=${encodeURIComponent(run)}&path=${encodeURIComponent(path)}`,
      { method, headers: { "X-Precept-Key": key }, cache: "no-store" });
    return response;
  } catch {
    return null;
  }
}

export async function fetchArtifactUrl(key, run, path) {
  const response = await askArtifact(key, "/api/artifact", run, path, "GET");
  if (!response?.ok) return { status: response?.status ?? 0, url: null };
  return { status: response.status, url: URL.createObjectURL(await response.blob()) };
}

export async function fetchArtifactText(key, run, path, limit) {
  const response = await askArtifact(key, "/api/artifact", run, path, "GET");
  if (!response?.ok) return { status: response?.status ?? 0, text: null, size: 0 };
  const blob = await response.blob();
  return { status: response.status, text: await blob.slice(0, limit).text(), size: blob.size };
}

export function revokeUrl(url) {
  URL.revokeObjectURL(url);
}

// A tab opened after an await is no longer the reader's doing, and browsers block it as a pop-up.
// So the trace's tab is opened inside the click, cut loose from this page (the viewer shows pages of
// the application under test), and pointed at the viewer once its token has arrived.
const pendingTabs = new Map();
let nextTab = 0;

export function openPendingTab() {
  const tab = window.open("", "_blank");
  if (!tab) return 0;
  tab.opener = null;
  pendingTabs.set(++nextTab, tab);
  return nextTab;
}

export function sendPendingTab(id, url) {
  const tab = pendingTabs.get(id);
  pendingTabs.delete(id);
  if (tab) tab.location.replace(url);
  else window.open(url, "_blank", "noopener");
}

export function closePendingTab(id) {
  pendingTabs.get(id)?.close();
  pendingTabs.delete(id);
}

// Open dialogs, innermost last. Only the top one takes Esc and keeps Tab inside itself; closing one
// hands focus back to whatever opened it.
const dialogs = [];
const focusable = "button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), a[href], [tabindex='0']";

export function openDialog(box, dialog) {
  dialogs.push({ box, dialog, opener: document.activeElement });
  const first = box.querySelector("input:not([disabled])") ?? box.querySelector("button.primary:not([disabled])") ?? box.querySelector("button:not([disabled])") ?? box;
  first.focus();
}

export function closeDialog(box) {
  const at = dialogs.findIndex(d => d.box === box);
  if (at < 0) return;
  const [entry] = dialogs.splice(at, 1);
  if (entry.opener?.isConnected && entry.opener !== document.body) entry.opener.focus();
  else dialogs.at(-1)?.box.focus();
}

function trapTab(box, e) {
  const items = [...box.querySelectorAll(focusable)];
  if (items.length === 0) { e.preventDefault(); box.focus(); return; }
  const first = items[0], last = items.at(-1);
  if (!box.contains(document.activeElement)) { e.preventDefault(); (e.shiftKey ? last : first).focus(); }
  else if (e.shiftKey && (document.activeElement === first || document.activeElement === box)) { e.preventDefault(); last.focus(); }
  else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
}

// In the capturing phase, so the top dialog hears Esc before anything behind it does.
document.addEventListener("keydown", e => {
  const top = dialogs.at(-1);
  if (!top) return;
  if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); top.dialog.invokeMethodAsync("Close"); }
  else if (e.key === "Tab") trapTab(top.box, e);
}, true);

// "/" puts the cursor in the search box, as on a project's page. Typed into a field it is only a
// slash, and a dialog on top keeps it.
let search = null;

export function setSearch(input) {
  search = input;
}

document.addEventListener("keydown", e => {
  if (e.key !== "/" || e.ctrlKey || e.metaKey || e.altKey || e.defaultPrevented) return;
  if (!search?.isConnected || dialogs.length > 0) return;
  if (document.activeElement?.closest("input, textarea, select, [contenteditable=''], [contenteditable='true']")) return;
  e.preventDefault();
  search.focus();
  search.select();
});

// The Grid streams only tiles near the screen. Reports every [data-tile] under root that comes within
// 200 px of it, or leaves, including tiles Blazor adds or removes later, in one call per batch.
export function observeTiles(root, grid) {
  const came = [], left = [];
  let queued = false;
  const flush = () => {
    queued = false;
    grid.invokeMethod("OnNear", came.splice(0), left.splice(0));
  };
  const queue = () => { if (!queued) { queued = true; queueMicrotask(flush); } };
  const intersections = new IntersectionObserver(entries => {
    for (const entry of entries) (entry.isIntersecting ? came : left).push(entry.target.dataset.tile);
    queue();
  }, { root, rootMargin: "200px" });
  const tilesIn = node => node instanceof Element ? [...(node.matches("[data-tile]") ? [node] : []), ...node.querySelectorAll("[data-tile]")] : [];
  for (const tile of tilesIn(root)) intersections.observe(tile);
  const mutations = new MutationObserver(records => {
    for (const record of records) {
      for (const node of record.addedNodes) for (const tile of tilesIn(node)) intersections.observe(tile);
      for (const node of record.removedNodes) {
        for (const tile of tilesIn(node)) { intersections.unobserve(tile); left.push(tile.dataset.tile); }
      }
    }
    if (left.length) queue();
  });
  mutations.observe(root, { childList: true, subtree: true });
  return { stop() { intersections.disconnect(); mutations.disconnect(); } };
}

// A finished tile fades over 10 s (app.css). One drawn part-way through carries on from where it
// would be; set through the style object, which the page's policy allows where a style attribute is not.
export function startFadeAt(tile, elapsedMs) {
  tile.style.animationDelay = `-${Math.max(0, elapsedMs)}ms`;
}

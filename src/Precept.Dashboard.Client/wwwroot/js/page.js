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

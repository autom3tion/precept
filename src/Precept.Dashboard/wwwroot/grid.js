"use strict";
// The Grid: Live runs laid out as one tile per browser a running test has open, across every run. Built with el() from
// app.js, so a test name or a log line is only ever text.
window.grid = (() => {
  // Under the dashboard's 64 watches per page, with room left for a focused tile in full.
  const maxThumbs = 48;
  // How long a finished test keeps its tile, unless Keep finished holds it until the run ends.
  const lingerMs = 10000;
  const sizes = { S: 200, M: 280, L: 400 };
  const sizeKey = "precept-dashboard-grid-size";

  const view = document.getElementById("view-grid");
  const host = document.getElementById("grid");

  let size = storedSize();
  let keepFinished = false;
  let runFilter = "";
  let shown = false;
  let ticker = null;
  let signature = null;
  let runsSignature = null;
  // In display order, recomputed on every render so desiredWatches never reads a stale list.
  let current = [];
  // key -> { node, parts }, reused across rebuilds: a finished tile keeps showing its last frame only
  // because its <img> survives, since the frame's object URL is revoked when the verdict arrives.
  const tiles = new Map();
  const near = new Set();
  let capped = new Set();
  let focus = null;

  const observer = new IntersectionObserver(entries => {
    let changed = false;
    for (const entry of entries) {
      const key = entry.target.dataset.tile;
      if (entry.isIntersecting ? !near.has(key) : near.has(key)) changed = true;
      if (entry.isIntersecting) near.add(key);
      else near.delete(key);
    }
    if (changed) queueRender();
  }, { root: view, rootMargin: "200px" });

  function storedSize() {
    try {
      const stored = localStorage.getItem(sizeKey);
      return stored in sizes ? stored : "M";
    } catch {
      return "M";
    }
  }

  // Toolbar

  const runSelect = el("select", { "aria-label": "Run", "data-key": "grid-run" });
  runSelect.addEventListener("change", () => { runFilter = runSelect.value; queueRender(); });

  const sizeButtons = Object.keys(sizes).map(name =>
    el("button", { type: "button", class: "seg-btn", "data-size": name, "data-key": `grid-size:${name}`, "aria-label": `Tile size ${name}`,
        onclick: () => setSize(name) }, name));
  const sizeControl = el("div", { class: "seg", role: "group", "aria-label": "Tile size" }, sizeButtons);

  const keepBox = el("input", { type: "checkbox", id: "grid-keep", "data-key": "grid-keep" });
  keepBox.addEventListener("change", () => { keepFinished = keepBox.checked; queueRender(); });
  const keepLabel = el("label", { class: "grid-keep", for: "grid-keep" }, keepBox, "Keep finished");

  const countText = el("span", { class: "grid-live muted", role: "status" });

  // In Live runs' toolbar, beside the filter the tiles share with the list, shown only in this layout.
  document.getElementById("grid-controls").append(runSelect, sizeControl, keepLabel, countText);

  function setSize(name) {
    size = name;
    try { localStorage.setItem(sizeKey, name); } catch { }
    applySize();
  }

  function applySize() {
    host.style.setProperty("--tile-min", `${sizes[size]}px`);
    host.dataset.size = size;
    for (const b of sizeButtons) b.setAttribute("aria-pressed", b.dataset.size === size ? "true" : "false");
  }
  applySize();

  // What goes on the wall

  function projectName(s) {
    const path = s.view?.projectPath;
    if (path) {
      const file = path.split(/[\\/]/).pop();
      return file.replace(/\.[^.]+$/, "") || file;
    }
    return s.view?.assembly ?? "Run";
  }

  function runLabel(s) {
    const at = s.view?.startTime ? new Date(s.view.startTime).toLocaleTimeString() : "";
    return at ? `${projectName(s)} · ${at}` : projectName(s);
  }

  function runActive(s) {
    return s.view?.status === "running" && !s.summary;
  }

  function stateOf(t) {
    if (t.state === "running") return "running";
    if (t.outcome === "passed") return "passed";
    if (t.outcome === "failed") return "failed";
    return "skipped";
  }

  // Unfiltered only to tell an empty wall's two causes apart: nothing running, or nothing matching.
  function collect(now, filtered = true) {
    const running = [];
    const finished = [];
    for (const [runId, s] of state.sessions) {
      if (runFilter && runId !== runFilter) continue;
      for (const t of s.tests.values()) {
        if (filtered && !matchesSearch(t)) continue;
        if (t.state === "running") {
          for (const [name, kind] of t.browsers) running.push({ key: frameKey(runId, t.id, name), runId, s, t, name, kind, running: true });
        } else if (t.endedAt !== null && t.seen.size > 0) {
          const kept = keepFinished && runActive(s);
          if (!kept && now - t.endedAt >= lingerMs) continue;
          for (const [name, kind] of t.seen) finished.push({ key: frameKey(runId, t.id, name), runId, s, t, name, kind, running: false, kept });
        }
      }
    }
    running.sort((a, b) => a.t.startedAt - b.t.startedAt);
    finished.sort((a, b) => b.t.endedAt - a.t.endedAt);
    return running.concat(finished);
  }

  function liveCount() {
    let n = 0;
    for (const s of state.sessions.values()) {
      for (const t of s.tests.values()) if (t.state === "running") n += t.browsers.size;
    }
    return n;
  }

  // Tiles

  function kindLabel(kind) {
    if (kind === "firefox") return "Firefox";
    if (kind === "webkit") return "WebKit";
    return kind ? kind[0].toUpperCase() + kind.slice(1) : "this browser";
  }

  function lastLine(t) {
    if (t.live.length) return t.live[t.live.length - 1].line;
    const messages = t.final?.messages;
    return messages?.length ? messages[messages.length - 1] : "";
  }

  function elapsed(t, now) {
    const ms = t.state === "running" ? now - t.startedAt : t.durationMs;
    const seconds = Math.max(0, Math.floor(ms / 1000));
    if (seconds < 60) return `${seconds} s`;
    const m = Math.floor(seconds / 60);
    const rest = String(seconds % 60).padStart(2, "0");
    return m < 60 ? `${m}:${rest}` : `${Math.floor(m / 60)}:${String(m % 60).padStart(2, "0")}:${rest}`;
  }

  function buildTile(tile) {
    const chromium = tile.kind === "chromium";
    const img = chromium ? frameImg("tile-img", tile.runId, tile.t.id, tile.name) : null;
    const cap = el("span", { class: "tile-cap" });
    const last = el("span", { class: "tile-last" });
    const wait = chromium ? el("span", { class: "tile-wait" }) : null;
    const frame = el("span", { class: "tile-frame" },
      wait ?? el("span", { class: "tile-empty" }, `No live preview for ${kindLabel(tile.kind)} yet`),
      img, cap, last);
    const name = el("span", { class: "tile-name" });
    const where = el("span", { class: "tile-where muted" });
    const clock = el("span", { class: "tile-clock" });
    const attempt = el("span", { class: "tile-attempt" });
    // Apart from the name, which is cut short first: two tiles of one test differ only by this.
    const browser = tile.name === "" ? null : el("span", { class: "tile-browser" }, tile.name);
    const node = el("button", { type: "button", class: "tile", "data-key": `tile:${tile.key}`, "data-tile": tile.key },
      frame,
      el("span", { class: "tile-meta" }, name, where, el("span", { class: "tile-facts muted" }, clock, attempt, browser)));
    node.addEventListener("click", () => open(tile.key));
    const entry = { node, parts: { name, where, clock, attempt, last, cap, wait } };
    tiles.set(tile.key, entry);
    observer.observe(node);
    return entry;
  }

  function updateTile(entry, tile, now) {
    const { node, parts } = entry;
    const status = stateOf(tile.t);
    node.className = `tile ${status}${tile.running ? "" : " finished"}${tile.kept ? " kept" : ""}${tile.kind === "chromium" ? "" : " no-preview"}${capped.has(tile.key) ? " capped" : ""}`;
    // The fade is a 10 s animation started in the past, so a tile rebuilt mid-fade carries on from where it was.
    node.style.animationDelay = tile.running || tile.kept ? "" : `-${Math.min(lingerMs, now - tile.t.endedAt)}ms`;
    const browser = tile.name === "" ? "" : ` · ${tile.name}`;
    parts.name.textContent = tile.t.name;
    // Behind the frame, so it shows only when there is none: a short test can finish before its first.
    if (parts.wait) parts.wait.textContent = tile.running ? "Waiting for a frame…" : "Finished. No frame to show";
    parts.where.textContent = runLabel(tile.s);
    parts.attempt.textContent = tile.t.maxAttempts > 1 ? `attempt ${tile.t.attempt} of ${tile.t.maxAttempts}` : "";
    const label = tile.running ? "running" : status;
    node.setAttribute("aria-label", `${tile.t.name}${browser}, ${label}, ${runLabel(tile.s)}`);
  }

  // Cheap, so every render does it: the last line and the clock change far more often than the set.
  function refreshTile(entry, tile, now) {
    const line = lastLine(tile.t);
    if (entry.parts.last.textContent !== line) entry.parts.last.textContent = line;
    const clock = elapsed(tile.t, now);
    if (entry.parts.clock.textContent !== clock) entry.parts.clock.textContent = clock;
  }

  function drop(key) {
    const entry = tiles.get(key);
    if (!entry) return;
    observer.unobserve(entry.node);
    near.delete(key);
    tiles.delete(key);
  }

  function render() {
    const now = Date.now();
    renderRuns();
    current = collect(now);

    const nextSignature = JSON.stringify([keepFinished, emptyReason(now), current.map(x => [x.key, x.t.state, x.t.outcome, x.t.attempt, x.kept, x.t.name, x.kind, x.s.view?.projectPath, x.s.view?.startTime])]);
    if (nextSignature !== signature) {
      signature = nextSignature;
      const keys = new Set(current.map(x => x.key));
      for (const key of [...tiles.keys()]) if (!keys.has(key)) drop(key);
      const nodes = current.map(tile => {
        const entry = tiles.get(tile.key) ?? buildTile(tile);
        updateTile(entry, tile, now);
        return entry.node;
      });
      host.replaceChildren(...(nodes.length ? [el("div", { class: "tiles" }, nodes)] : [emptyState(now)]));
    }
    for (const tile of current) refreshTile(tiles.get(tile.key), tile, now);

    const live = current.filter(x => x.running).length;
    countText.textContent = `${live} live browser${live === 1 ? "" : "s"}`;
    renderFocus();
  }

  function emptyReason(now) {
    if (current.length) return null;
    return liveFilter.search.trim() && collect(now, false).length ? "filter" : "idle";
  }

  function emptyState(now) {
    if (emptyReason(now) === "filter") return noMatch();
    return el("div", { class: "empty" }, el("p", {}, "No browsers open. Tiles appear here while tests have a browser open."),
      el("button", { type: "button", class: "btn", "data-key": "grid-back", onclick: () => navigate("#/live") }, "← Results"));
  }

  function renderRuns() {
    const runs = [...state.sessions.entries()].filter(([, s]) => s.view).reverse();
    const next = JSON.stringify(runs.map(([id, s]) => [id, runLabel(s)]));
    if (runFilter && !state.sessions.has(runFilter)) runFilter = "";
    if (next === runsSignature && runSelect.value === runFilter) return;
    runsSignature = next;
    runSelect.replaceChildren(el("option", { value: "" }, "All runs"), ...runs.map(([id, s]) => el("option", { value: id }, runLabel(s))));
    runSelect.value = runFilter;
  }

  // Watches: only tiles near the screen, and no more than the page can hold.

  function desiredWatches() {
    const want = new Map();
    const over = new Set();
    let n = 0;
    for (const tile of current) {
      if (!tile.running || tile.kind !== "chromium" || !near.has(tile.key)) continue;
      if (n < maxThumbs) { want.set(tile.key, "thumb"); n++; }
      else over.add(tile.key);
    }
    markCapped(over);
    const f = focusedTile();
    if (f && f.t.state === "running" && f.t.browsers.has(f.name)) want.set(focus.key, "full");
    return want;
  }

  function markCapped(over) {
    if (over.size === capped.size && [...over].every(k => capped.has(k))) return;
    capped = over;
    const text = `+${over.size} more below. Scroll to see them`;
    for (const [key, entry] of tiles) {
      const on = over.has(key);
      entry.node.classList.toggle("capped", on);
      entry.parts.cap.textContent = on ? text : "";
    }
  }

  // Focus: one tile in full, with its log beside it.

  let overlay = null;

  function focusedTile() {
    if (!focus) return null;
    const s = state.sessions.get(focus.runId);
    const t = s?.tests.get(focus.testId);
    return t ? { s, t, name: focus.name } : null;
  }

  function open(key) {
    const [runId, testId, name] = JSON.parse(key);
    focus = { key, runId, testId, name, version: -1, frame: null };
    buildOverlay();
    queueRender();
  }

  function close(returnFocus) {
    if (!focus) return;
    const key = focus.key;
    focus = null;
    overlay?.root.remove();
    overlay = null;
    if (returnFocus) {
      for (const node of host.querySelectorAll(".tile")) {
        if (node.dataset.tile === key) { node.focus(); break; }
      }
    }
    queueRender();
  }

  function buildOverlay() {
    overlay?.root.remove();
    const title = el("h2", { class: "gf-title" });
    const where = el("div", { class: "gf-where muted" });
    const status = el("span", { class: "chip" });
    const frame = el("div", { class: "gf-frame" });
    const log = el("pre", { class: "gf-log" });
    const failure = el("div", { class: "notice bad", hidden: "" });
    const closeButton = el("button", { type: "button", class: "icon-btn keep-online", "aria-label": "Close", "data-key": "grid-focus-close", onclick: () => close(true) }, "✕");
    const openLive = el("button", { type: "button", class: "btn ghost keep-online", "data-key": "grid-focus-live", onclick: openInLive }, "Open in results →");
    const panel = el("div", { class: "gf-panel", role: "dialog", "aria-modal": "true", "aria-label": "Focused browser" },
      el("div", { class: "gf-head" },
        el("div", { class: "gf-heading" }, title, el("div", { class: "gf-meta" }, status, where)),
        el("div", { class: "gf-actions" }, openLive, closeButton)),
      el("div", { class: "gf-body" }, frame, el("div", { class: "gf-side" }, el("h4", {}, "Log"), failure, log)));
    // Modal while it is open: Tab would otherwise walk on into the tiles hidden behind it.
    panel.addEventListener("keydown", e => {
      if (e.key !== "Tab") return;
      const stops = [...panel.querySelectorAll("button")];
      const first = stops[0], last = stops.at(-1);
      if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus(); }
      else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
    });
    const root = el("div", { class: "grid-focus" }, el("div", { class: "gf-backdrop", onclick: () => close(true) }), panel);
    view.append(root);
    overlay = { root, title, where, status, frame, log, failure };
    closeButton.focus();
  }

  function openInLive() {
    if (!focus) return;
    state.selectedSession = focus.runId;
    state.selectedTest = focus.testId;
    state.selectedBrowser = focus.name;
    close(false);
    navigate("#/live");
  }

  function renderFocus() {
    if (!focus) return;
    const f = focusedTile();
    if (!f) { close(false); return; }
    if (!overlay) buildOverlay();
    const { s, t, name } = f;
    const status = stateOf(t);
    overlay.title.textContent = name === "" ? t.name : `${t.name} · ${name}`;
    overlay.where.textContent = [runLabel(s), t.maxAttempts > 1 ? `attempt ${t.attempt} of ${t.maxAttempts}` : null].filter(Boolean).join(" · ");
    overlay.status.textContent = status;
    overlay.status.className = `chip ${{ passed: "pass", failed: "fail", skipped: "skip", running: "env" }[status]}`;

    // Rebuilt only when what it shows changes, so a new frame swaps the <img> src rather than the node.
    const live = t.state === "running" && t.browsers.has(name);
    const frameState = live ? "live" : t.state === "running" ? "gone" : "finished";
    if (focus.frame !== frameState) {
      focus.frame = frameState;
      if (live) {
        overlay.frame.replaceChildren(el("span", { class: "tile-wait" }, "Waiting for a frame…"), frameImg("gf-img", focus.runId, t.id, name),
          el("p", { class: "gf-note faint small" }, "Live. Shows whatever the application shows, test credentials included."));
      } else {
        overlay.frame.replaceChildren(el("p", { class: "gf-gone muted" }, frameState === "gone" ? "The browser session ended." : "The test finished. Its browser is closed."));
      }
    }

    if (focus.version !== t.version) {
      focus.version = t.version;
      const fin = t.final;
      overlay.failure.hidden = !fin?.failure;
      overlay.failure.textContent = fin?.failure ? `${fin.failure.type}: ${fin.failure.message}` : "";
      const lines = fin ? fin.messages : liveLog(t);
      const pre = overlay.log;
      const atBottom = pre.scrollTop + pre.clientHeight >= pre.scrollHeight - 8;
      pre.textContent = t.state === "finished" && !fin
        ? "This test finished before the dashboard connected. Its log is in the run's TRX report."
        : lines.length ? lines.join("\n") : "Nothing logged yet.";
      if (atBottom) pre.scrollTop = pre.scrollHeight;
    }
  }

  // Esc belongs to the overlay on this tab; a dialog above it, or a menu, takes it first.
  document.addEventListener("keydown", e => {
    if (e.key !== "Escape" || !focus || e.defaultPrevented || route().mode !== "grid") return;
    if (document.querySelector(".dialog-backdrop")) return;
    e.preventDefault();
    close(true);
  });

  // Shown and hidden

  function tick() {
    const now = Date.now();
    let expired = false;
    for (const tile of current) {
      const entry = tiles.get(tile.key);
      if (entry && tile.running) refreshTile(entry, tile, now);
      if (!tile.running && !tile.kept && now - tile.t.endedAt >= lingerMs) expired = true;
    }
    if (expired) queueRender();
  }

  // Called on every render with whether the Grid is the tab on screen. Leaving it drops every tile, its
  // observer entry and the overlay, so nothing the Grid set up runs on while another view is shown.
  function setShown(on) {
    const ticking = on && document.visibilityState === "visible";
    if (ticking && !ticker) ticker = setInterval(tick, 1000);
    if (!ticking && ticker) { clearInterval(ticker); ticker = null; }
    if (on === shown) return;
    shown = on;
    if (on) return;
    if (focus) { focus = null; overlay?.root.remove(); overlay = null; }
    observer.disconnect();
    tiles.clear();
    near.clear();
    capped = new Set();
    current = [];
    signature = null;
    host.replaceChildren();
  }

  return { render, desiredWatches, liveCount, setShown };
})();

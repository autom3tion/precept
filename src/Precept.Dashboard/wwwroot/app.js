// The dashboard page. Every string that came from a test is written with textContent: test names,
// logs and failures can contain markup, and this page must show it rather than run it.
"use strict";

const state = { sessions: new Map(), selectedSession: null, selectedTest: null, selectedBrowser: null, frames: new Map() };
let renderQueued = false;
// Bumped whenever a message touches a test. One counter for the whole page, so a test rebuilt after
// a reconnect can never repeat a version the detail pane already showed.
let version = 0;
let renderedDetail = null;

function el(tag, props, ...children) {
  const node = document.createElement(tag);
  for (const [key, value] of Object.entries(props || {})) {
    if (key === "class") node.className = value;
    else if (key === "onclick") node.addEventListener("click", value);
    else node.setAttribute(key, value);
  }
  for (const child of children.flat()) {
    if (child == null) continue;
    node.append(typeof child === "string" ? document.createTextNode(child) : child);
  }
  return node;
}

// The hash is the page's only navigation state, so a reload or a shared link lands on the same view.
// With no hash it is Live runs: the view a run started from a terminal is looked for in.
let replayed = false;

function route() {
  const hash = location.hash;
  if (hash === "#/live/grid") return { tab: "live", mode: "grid" };
  // The Grid had a tab of its own before it became a layout of Live runs.
  if (hash === "#/grid") { history.replaceState(history.state, "", "#/live/grid"); return { tab: "live", mode: "grid" }; }
  if (hash === "#/projects") return { tab: "projects" };
  if (hash.startsWith("#/projects/")) {
    try {
      return { tab: "projects", projectId: decodeURIComponent(hash.slice("#/projects/".length)) };
    } catch {
      return { tab: "projects" };
    }
  }
  return { tab: "live", mode: "list" };
}

function navigate(hash) {
  location.hash = hash;
}

window.addEventListener("hashchange", () => queueRender());

function runningSessions() {
  let n = 0;
  for (const s of state.sessions.values()) if (s.view?.status === "running") n++;
  return n;
}

// Someone who only ever runs tests from a terminal has no catalog; showing them an empty Projects tab
// while a run is in progress would hide the one thing they came to see.
// Waits for the end of the replay: the catalog arrives before the runs, so a render in between would
// see no running run.
function session(id) {
  let s = state.sessions.get(id);
  if (!s) {
    s = { view: null, tests: new Map(), dropped: 0, summary: null };
    state.sessions.set(id, s);
  }
  return s;
}

function test(s, id, fields) {
  let t = s.tests.get(id);
  if (!t) {
    // startedAt is when the page first heard of the test until testStarting says better: a snapshot row
    // carries no times. seen keeps every browser a test opened, because a browser is usually closed
    // before its verdict arrives and the Grid still shows the finished test's tile for a while.
    t = { id, name: id, className: "", state: "running", outcome: null, attempt: 1, maxAttempts: 1, durationMs: 0, live: [], final: null,
      browsers: new Map(), seen: new Map(), startedAt: Date.now(), endedAt: null, version: 0 };
    s.tests.set(id, t);
  }
  // Only apply() comes here, so every call is a change the detail pane may need to show.
  t.version = ++version;
  return Object.assign(t, fields || {});
}

function apply(s, m, runId) {
  switch (m.type) {
    case "snapshot":
      for (const row of m.tests || []) {
        test(s, row.testId, { name: row.displayName, className: row.className, state: row.state, outcome: row.outcome ?? null,
          attempt: row.attempt, maxAttempts: row.maxAttempts, durationMs: row.durationMs });
      }
      // A snapshot's log is a running test's log from its start: a run that reconnected sends it
      // again, so it replaces what the page has rather than adding to it.
      for (const id of new Set((m.logs || []).map(entry => entry.testId))) test(s, id, { live: [] });
      for (const entry of m.logs || []) addLines(s, entry);
      for (const live of m.sessions || []) attach(test(s, live.testId), live.session, live.kind);
      break;
    case "testStarting":
      test(s, m.testId, { name: m.displayName, className: m.className, state: "running", outcome: null, attempt: 1, maxAttempts: m.maxAttempts, live: [], final: null,
        startedAt: timeOf(m.startTime), endedAt: null, seen: new Map() });
      break;
    case "attemptStarting":
      test(s, m.testId, { attempt: m.attempt });
      break;
    case "log":
      for (const entry of m.entries || []) addLines(s, entry);
      break;
    case "testFinished":
      // The verdict carries the whole log, so the live lines are only a copy of it now.
      test(s, m.testId, { name: m.displayName, className: m.className, state: "finished", outcome: m.outcome,
        attempt: m.attempts, maxAttempts: m.maxAttempts, durationMs: m.durationMs, final: m, live: [], endedAt: timeOf(m.endTime) });
      forgetFrames(runId, m.testId);
      break;
    case "liveSessionAttached":
      attach(test(s, m.testId), m.session, m.kind);
      break;
    case "liveSessionDetached":
      test(s, m.testId).browsers.delete(m.session);
      break;
    case "dropped":
      s.dropped += m.count;
      break;
    case "runFinished":
      s.summary = m;
      break;
    // Anything else is from a newer run; ignoring it is the protocol's rule.
  }
}

function attach(t, name, kind) {
  t.browsers.set(name, kind);
  t.seen.set(name, kind);
}

function timeOf(value) {
  const at = Date.parse(value);
  return Number.isNaN(at) ? Date.now() : at;
}

function addLines(s, entry) {
  const t = test(s, entry.testId);
  for (const line of entry.lines || []) t.live.push({ attempt: entry.attempt, line });
}

// A string that names one browser session across runs; also the img's data-frame value.
function frameKey(runId, testId, name) { return JSON.stringify([runId, testId, name]); }

// Forgets the watches too, not only the frames: a frame still in flight would otherwise pass onFrame's
// sentWatches check before the next render's syncWatches drops the key, and its object URL would leak.
// The unwatch is sent here because syncWatches only unwatches keys it still finds in sentWatches.
function forgetFrames(runId, testId) {
  const matches = (key) => {
    const [r, t] = JSON.parse(key);
    return r === runId && (testId === undefined || t === testId);
  };
  for (const [key, frame] of state.frames) {
    if (matches(key)) { URL.revokeObjectURL(frame.url); state.frames.delete(key); }
  }
  for (const key of [...sentWatches.keys()]) {
    if (!matches(key)) continue;
    const [run, t, name] = JSON.parse(key);
    if (socket?.readyState === WebSocket.OPEN) socket.send(JSON.stringify({ kind: "unwatch", run, testId: t, name }));
    sentWatches.delete(key);
  }
}

// The session a thumbnail shows: the default one if the test has it, else the first it opened.
function thumbSession(t) { return t.browsers.has("") ? "" : t.browsers.keys().next().value; }

function selectedBrowser(t) {
  return state.selectedBrowser !== null && t.browsers.has(state.selectedBrowser) ? state.selectedBrowser : thumbSession(t);
}

function frameImg(cls, runId, testId, name) {
  const key = frameKey(runId, testId, name);
  const props = { class: cls, "data-frame": key, alt: "" };
  const frame = state.frames.get(key);
  if (frame) props.src = frame.url;
  return el("img", props);
}

const decoder = new TextDecoder();

function onFrame(buffer) {
  const view = new DataView(buffer);
  const metaLength = view.getUint32(0, true);
  const meta = JSON.parse(decoder.decode(new Uint8Array(buffer, 4, metaLength)));
  const at = 4 + metaLength;
  const streamId = view.getUint32(at, true);
  const seq = view.getUint32(at + 4, true);
  const key = frameKey(meta.run, meta.testId, meta.name);
  // The page may still unwatch and receive one frame in flight; storing it would leak its object URL.
  if (!sentWatches.has(key)) return;
  const previous = state.frames.get(key);
  // Older than what is shown: a frame that overtook it, or a stream that has since restarted.
  if (previous && previous.streamId === streamId && seq <= previous.seq) return;

  const url = URL.createObjectURL(new Blob([new Uint8Array(buffer, at + 20)], { type: "image/jpeg" }));
  state.frames.set(key, { streamId, seq, url });
  for (const img of document.querySelectorAll("img[data-frame]")) {
    if (img.dataset.frame === key) img.src = url;
  }
  if (previous) URL.revokeObjectURL(previous.url);
}

let socket = null;
const sentWatches = new Map(); // frameKey -> mode

function desiredWatches() {
  const want = new Map();
  if (document.visibilityState !== "visible" || socket?.readyState !== WebSocket.OPEN) return want;
  const { tab, mode } = route();
  if (tab !== "live") return want;
  if (mode === "list") liveWatches(want);
  else for (const [key, m] of window.grid?.desiredWatches() ?? []) want.set(key, m);
  return want;
}

function liveWatches(want) {
  const runId = state.selectedSession;
  const s = state.sessions.get(runId);
  if (!s) return;
  for (const t of s.tests.values()) {
    if (t.state === "running" && t.browsers.size > 0 && matchesLiveFilter(t)) want.set(frameKey(runId, t.id, thumbSession(t)), "thumb");
  }
  const t = s.tests.get(state.selectedTest);
  if (t && t.state === "running" && t.browsers.size > 0) want.set(frameKey(runId, t.id, selectedBrowser(t)), "full");
}

// Unwatches go first: the dashboard refuses a page's 65th watch outright, and a Grid scroll that swaps
// 48 tiles for 48 others would pass through 96 if the new watches were sent before the old were dropped.
function syncWatches() {
  const want = desiredWatches();
  for (const key of [...sentWatches.keys()]) {
    if (want.has(key)) continue;
    const [run, testId, name] = JSON.parse(key);
    if (socket?.readyState === WebSocket.OPEN) socket.send(JSON.stringify({ kind: "unwatch", run, testId, name }));
    sentWatches.delete(key);
  }
  for (const [key, mode] of want) {
    if (sentWatches.get(key) === mode) continue;
    const [run, testId, name] = JSON.parse(key);
    socket.send(JSON.stringify({ kind: "watch", run, testId, name, mode }));
    sentWatches.set(key, mode);
  }
}

// A hidden tab watches nothing: every source in every run stops until it is shown again.
document.addEventListener("visibilitychange", () => {
  if (document.visibilityState !== "visible" && socket?.readyState === WebSocket.OPEN) {
    socket.send(JSON.stringify({ kind: "unwatchAll" }));
    sentWatches.clear();
  }
  queueRender();
});

// Answers only the page that asked; they never change what the Projects page itself shows.
const folderKinds = new Set(["folderSuggestions", "folderPreview"]);
const projectKinds = new Set(["project", "projectRemoved", "folders", "catalogProblem", "tests", "output", "launch", "launchRefused"]);

function onMessage(data) {
  const m = JSON.parse(data);
  if (m.kind === "replayed") {
    replayed = true;
    // Runs the dashboard forgot while this page was away; the catalog replays before the runs, so
    // this is the first moment a missing session means a gone one.
    for (const runId of [...launchedFrom.keys()]) if (!state.sessions.has(runId)) launchedFrom.delete(runId);
  } else if (m.kind === "testSourceResult") {
    window.detail?.onMessage(m);
  } else if (folderKinds.has(m.kind)) {
    window.folders?.onMessage(m);
  } else if (projectKinds.has(m.kind)) {
    window.projects?.onMessage(m);
    if (m.kind === "launch") noteLaunch(m.id, m.launch);
    if (m.kind === "tests" && m.listing) window.detail?.onListing(m.id);
    // The Projects page counts the folders; the dialogs show them and wait on them.
    if (m.kind === "folders") window.folders?.onMessage(m);
  } else if (m.kind === "session") {
    session(m.session.id).view = m.session;
    if (!state.selectedSession) state.selectedSession = m.session.id;
  } else if (m.kind === "removed") {
    state.sessions.delete(m.id);
    launchedFrom.delete(m.id);
    if (state.selectedSession === m.id) state.selectedSession = null;
    forgetFrames(m.id);
  } else if (m.kind === "message") {
    apply(session(m.session), m.message, m.session);
  }
  queueRender();
}

function counts(s) {
  const c = { passed: 0, failed: 0, skipped: 0, running: 0 };
  for (const t of s.tests.values()) {
    if (t.state === "running") c.running++;
    else if (t.outcome === "passed") c.passed++;
    else if (t.outcome === "failed") c.failed++;
    else c.skipped++;
  }
  c.pending = Math.max(0, (s.view?.testCount ?? 0) - s.tests.size);
  return c;
}

// Remembered per run, from every launch message on whatever tab is showing: the Projects page keeps
// only each project's latest launch, so a suite run straight after another would take the first
// one's link with it.
const launchedFrom = new Map(); // run id -> { projectId, scope }

function noteLaunch(projectId, launch) {
  if (launch?.runId && !launchedFrom.has(launch.runId)) launchedFrom.set(launch.runId, { projectId, scope: launch.scope || "Tests" });
}

function sessionStatus(s) {
  const status = s.view?.status;
  if (status === "running") return "running";
  if (status === "rejected" || status === "disconnected") return "failed";
  const c = counts(s);
  return c.failed > 0 ? "failed" : c.passed > 0 ? "passed" : "idle";
}

function countChips(c) {
  const chips = [];
  if (c.passed) chips.push(el("span", { class: "chip pass" }, `${c.passed} passed`));
  if (c.failed) chips.push(el("span", { class: "chip fail" }, `${c.failed} failed`));
  if (c.skipped) chips.push(el("span", { class: "chip skip" }, `${c.skipped} skipped`));
  if (c.running) chips.push(el("span", { class: "chip run" }, `${c.running} running`));
  if (c.pending) chips.push(el("span", { class: "chip" }, `${c.pending} to go`));
  return chips.length ? chips : [el("span", { class: "faint small" }, "No results yet")];
}

function renderSessions() {
  const list = document.getElementById("sessions");
  const items = [...state.sessions.entries()].filter(([, s]) => s.view).reverse().map(([id, s]) => {
    const selected = id === state.selectedSession;
    const from = launchedFrom.get(id);
    const projectPath = from ? window.projects?.pathOf(from.projectId) : null;
    // A sibling of the card's button, not inside it: a link within a button is neither one nor the other.
    const link = projectPath != null
      ? el("a", { class: "run-from", href: "#/projects/" + encodeURIComponent(from.projectId), title: projectPath, "data-key": `from:${id}` },
        `from Projects · ${from.scope}`)
      : null;
    return el("li", { class: "card run-card" + (selected ? " selected" : "") },
      el("button", { type: "button", class: "run-select", "aria-pressed": selected ? "true" : "false",
          "data-key": `session:${id}`,
          onclick: () => { state.selectedSession = id; state.selectedTest = null; queueRender(); } },
        el("span", { class: "run-name" }, el("span", { class: `dot ${sessionStatus(s)}` }), s.view.assembly),
        el("span", { class: "run-meta" },
          el("span", { class: "chip env" }, s.view.environment),
          el("span", { class: "faint" }, `${new Date(s.view.startTime).toLocaleTimeString()} · ${s.view.status}`)),
        el("span", { class: "chips" }, countChips(counts(s)))),
      link);
  });
  document.getElementById("live-empty").hidden = items.length > 0;
  list.replaceChildren(...items);
}

function renderTests() {
  const host = document.getElementById("tests");
  const s = state.sessions.get(state.selectedSession);
  if (!s) { host.replaceChildren(); return; }

  const nodes = [];
  if (s.view?.status === "rejected" || s.view?.status === "disconnected") nodes.push(el("div", { class: "notice bad" }, s.view.detail ?? ""));
  if (s.view?.truncated) nodes.push(el("div", { class: "notice" }, "This run was long, so earlier live log lines were trimmed. Finished tests still show their whole log."));
  if (s.dropped > 0) nodes.push(el("div", { class: "notice" }, `${s.dropped} events were missed because the dashboard fell behind.`));

  const all = [...s.tests.values()].filter(matchesLiveFilter);
  if (all.length === 0 && s.tests.size > 0 && liveFilterActive()) {
    nodes.push(noMatch());
    host.replaceChildren(...nodes);
    return;
  }
  const running = all.filter(t => t.state === "running");
  if (running.length) {
    nodes.push(el("div", { class: "group" }, "Running"));
    nodes.push(el("ol", { class: "list" }, running.map(t => row(t, true, state.selectedSession))));
  }
  const byClass = new Map();
  for (const t of all.filter(t => t.state !== "running")) {
    if (!byClass.has(t.className)) byClass.set(t.className, []);
    byClass.get(t.className).push(t);
  }
  for (const [className, tests] of byClass) {
    nodes.push(el("div", { class: "group" }, className));
    nodes.push(el("ol", { class: "list" }, tests.map(t => row(t, false, state.selectedSession))));
  }
  host.replaceChildren(...nodes);
}

// Live runs' filter, one for the list and the Grid, so switching layout keeps what the reader narrowed to.
// A running test passes any status: a run under way would otherwise look empty until its first verdict.
const liveFilter = { status: "all", search: "" };
const filterStatuses = [["all", "All"], ["failed", "Failed"], ["passed", "Passed"], ["skipped", "Skipped"]];

// The same three buckets as counts(): anything that neither passed nor failed is skipped, inconclusive included.
function filterStatusOf(t) { return t.outcome === "passed" || t.outcome === "failed" ? t.outcome : "skipped"; }

function matchesSearch(t) {
  const q = liveFilter.search.trim().toLowerCase();
  return !q || t.name.toLowerCase().includes(q) || t.className.toLowerCase().includes(q);
}

function matchesLiveFilter(t) {
  if (!matchesSearch(t)) return false;
  return t.state === "running" || liveFilter.status === "all" || filterStatusOf(t) === liveFilter.status;
}

function liveFilterActive() { return liveFilter.status !== "all" || liveFilter.search.trim() !== ""; }

function clearLiveFilter() {
  liveFilter.status = "all";
  liveFilter.search = "";
  document.getElementById("test-search").value = "";
  queueRender();
}

function noMatch() {
  return el("div", { class: "empty no-match" }, el("p", {}, "No test matches this filter."),
    el("button", { type: "button", class: "btn", "data-key": "clear-filter", onclick: clearLiveFilter }, "Clear filter"));
}

const statusButtons = filterStatuses.map(([value, label]) =>
  el("button", { type: "button", class: "seg-btn", "data-key": `status:${value}`, "data-status": value,
      onclick: () => { liveFilter.status = value; queueRender(); } },
    label, el("span", { class: "seg-count" })));
document.getElementById("status-filter").append(...statusButtons);
document.getElementById("test-search").addEventListener("input", e => { liveFilter.search = e.target.value; queueRender(); });
document.getElementById("watch-browsers").addEventListener("click", () => navigate("#/live/grid"));
document.getElementById("back-to-results").addEventListener("click", () => navigate("#/live"));

// "/" is the search's shortcut here too, as on a project's page; typed into a field, it is only a slash.
document.addEventListener("keydown", e => {
  if (e.key !== "/" || e.ctrlKey || e.metaKey || e.altKey || e.defaultPrevented || route().tab !== "live") return;
  if (document.activeElement?.closest("input, textarea, select, [contenteditable=''], [contenteditable='true']")) return;
  if (document.querySelector(".dialog-backdrop") || document.querySelector(".grid-focus")) return;
  e.preventDefault();
  const search = document.getElementById("test-search");
  search.focus();
  search.select();
});

// The Grid is for watching, not for results: it is entered only while a browser is open, and its
// finished tiles fade in seconds, so an outcome filter there would match almost nothing. It keeps the
// search, and stays on screen after the last browser closes until the reader goes back.
let toolbarMode = null;

function renderLiveToolbar(mode) {
  const grid = mode === "grid";
  const switched = toolbarMode !== null && toolbarMode !== mode;
  toolbarMode = mode;
  const browsers = window.grid?.liveCount() ?? 0;
  document.getElementById("watch-browsers").hidden = grid || browsers === 0;
  document.getElementById("grid-count").textContent = String(browsers);
  document.getElementById("back-to-results").hidden = !grid;
  document.getElementById("status-filter").hidden = grid;
  document.getElementById("live-list").hidden = grid;
  document.getElementById("view-grid").hidden = !grid;
  // The button that switched hides itself, which would drop keyboard focus to <body>.
  if (switched && [null, document.body].includes(document.activeElement)) {
    const watch = document.getElementById("watch-browsers");
    (grid ? document.getElementById("back-to-results") : watch.hidden ? document.getElementById("test-search") : watch).focus();
  }
  document.getElementById("grid-controls").hidden = !grid;
  const hasRuns = [...state.sessions.values()].some(s => s.view);
  document.getElementById("view-live").classList.toggle("no-runs", !hasRuns);

  if (grid) return;
  // Of what the search leaves in the selected run.
  const tally = { all: 0, passed: 0, failed: 0, skipped: 0 };
  for (const [runId, s] of state.sessions) {
    if (runId !== state.selectedSession) continue;
    for (const t of s.tests.values()) {
      if (!matchesSearch(t)) continue;
      tally.all++;
      if (t.state !== "running") tally[filterStatusOf(t)]++;
    }
  }
  for (const button of statusButtons) {
    const value = button.dataset.status;
    button.setAttribute("aria-pressed", value === liveFilter.status ? "true" : "false");
    const text = String(tally[value]);
    const count = button.querySelector(".seg-count");
    if (count.textContent !== text) count.textContent = text;
  }
}

const chipTone = { passed: "pass", failed: "fail", skipped: "skip", inconclusive: "skip", running: "run" };

function statusOfTest(t) { return t.state === "running" ? "running" : (t.outcome ?? "skipped"); }

// The project view's row, in the same order: status dot, name with its facts, duration.
function row(t, showLastLine, runId) {
  const status = statusOfTest(t);
  const facts = [];
  if (t.maxAttempts > 1) facts.push(el("span", { class: "tag" }, `attempt ${t.attempt} of ${t.maxAttempts}`));
  const last = showLastLine && t.live.length ? t.live[t.live.length - 1].line : null;
  const selected = t.id === state.selectedTest;
  return el("li", {},
    el("button", { type: "button", class: "lr-row" + (selected ? " selected" : ""), "aria-pressed": selected ? "true" : "false",
        "data-key": `test:${t.id}`,
        onclick: () => { state.selectedTest = t.id; state.selectedBrowser = null; queueRender(); } },
      el("span", { class: `dot ${status}`, title: status }),
      el("span", { class: "lr-main" },
        el("span", { class: "lr-name" }, t.name, facts),
        last ? el("span", { class: "lr-last" }, last) : null,
        showLastLine && t.browsers.size > 0 ? frameImg("thumb", runId, t.id, thumbSession(t)) : null),
      el("span", { class: "lr-time faint" }, t.state === "finished" ? `${t.durationMs} ms` : "")));
}

// Rebuilt only when what it shows changed: a rebuild on every message of a live run would clear any
// text the reader is selecting in the log.
function renderDetail() {
  const host = document.getElementById("detail");
  const t = state.sessions.get(state.selectedSession)?.tests.get(state.selectedTest);
  const key = `${state.selectedSession}|${state.selectedTest}|${t?.version ?? "none"}|${state.selectedBrowser}`;
  if (key === renderedDetail) return;
  renderedDetail = key;
  if (!t) { host.replaceChildren(el("p", { class: "faint" }, "Pick a test to see its log.")); return; }

  const status = statusOfTest(t);
  const facts = [el("span", { class: `chip ${chipTone[status] ?? ""}` }, el("span", { class: `dot ${status}` }), status)];
  if (t.state === "finished") facts.push(el("span", {}, `${t.durationMs} ms`));
  if (t.maxAttempts > 1) facts.push(el("span", {}, `Attempt ${t.attempt} of ${t.maxAttempts}`));
  const nodes = [el("h3", {}, t.name), el("div", { class: "lr-class" }, t.className), el("div", { class: "lr-facts" }, facts)];

  if (t.state === "running" && t.browsers.size > 0) {
    const shown = selectedBrowser(t);
    nodes.push(el("h4", {}, "Browser"));
    if (t.browsers.size > 1) {
      nodes.push(el("div", { class: "tabs", role: "tablist" }, [...t.browsers.keys()].map(name =>
        el("button", { type: "button", role: "tab", "aria-selected": name === shown ? "true" : "false",
            class: name === shown ? "selected" : "", "data-key": `browser:${name}`,
            onclick: () => { state.selectedBrowser = name; queueRender(); } },
          name === "" ? "default" : name))));
    }
    nodes.push(el("div", { class: "panel lr-screen" },
      frameImg("full", state.selectedSession, t.id, shown),
      el("p", { class: "faint small" }, "Live. Shows whatever the application shows, test credentials included.")));
  } else if (t.state === "running" && [...state.frames.keys()].some(k => { const [r, id] = JSON.parse(k); return r === state.selectedSession && id === t.id; })) {
    nodes.push(el("h4", {}, "Browser"));
    nodes.push(el("p", { class: "faint" }, "The browser session ended."));
  }

  const f = t.final;
  if (f?.failure) {
    nodes.push(el("h4", {}, "Failure"));
    nodes.push(el("pre", { class: "log bad" }, `${f.failure.type}: ${f.failure.message}${f.failure.stackTrace ? "\n\n" + f.failure.stackTrace : ""}`));
  } else if (f?.skipReason) {
    nodes.push(el("div", { class: "notice" }, f.skipReason));
  }

  nodes.push(el("h4", {}, t.state === "running" ? "Log (live)" : "Log"));
  if (t.state === "finished" && !f) {
    // Known only from a snapshot row: the run sent the verdict before this dashboard was listening.
    nodes.push(el("p", { class: "faint" }, "This test finished before the dashboard connected. Its log is in the run's TRX report."));
  } else {
    const lines = f ? f.messages : liveLog(t);
    nodes.push(el("pre", { class: "log" }, lines.length ? lines.join("\n") : "Nothing logged yet."));
  }

  if (f?.artifacts?.length) {
    nodes.push(el("h4", {}, `Artifacts · ${f.artifacts.length}`));
    nodes.push(attachments.list({ runId: state.selectedSession, artifacts: f.artifacts, key: `artifact:${t.id}` }));
  }
  host.replaceChildren(...nodes);
}

// The same shape the finished log has, so a retried test reads the same before and after it ends.
function liveLog(t) {
  if (t.maxAttempts <= 1) return t.live.map(l => l.line);
  const out = [];
  let current = 0;
  for (const { attempt, line } of t.live) {
    if (attempt !== current) { out.push(`[Attempt ${attempt} of ${t.maxAttempts}]`); current = attempt; }
    out.push(line);
  }
  return out;
}

// replaceChildren tears down and rebuilds every focusable element on each render, which would
// otherwise drop keyboard focus back to <body> on the next message of a live run. A stable data-key
// survives the rebuild, so focus can be found again by identity rather than by position in the list.
// Any element can carry one — row buttons and the detail pane's per-artifact "Copy path" buttons —
// so this looks at data-key itself rather than at what kind of element it is on.
function focusedItemKey() {
  return document.activeElement?.dataset.key ?? null;
}

function restoreFocus(key) {
  if (!key) return;
  for (const element of document.querySelectorAll("[data-key]")) {
    if (element.dataset.key === key) { element.focus({ preventScroll: true }); return; }
  }
  // The focused element is gone from this render (e.g. its session was removed); leave focus where it fell.
}

function renderChrome() {
  const tab = route().tab;
  for (const [name, tabId, viewId] of [["live", "tab-live", "view-live"], ["projects", "tab-projects", "view-projects"]]) {
    const on = name === tab;
    const link = document.getElementById(tabId);
    if (on) link.setAttribute("aria-current", "page");
    else link.removeAttribute("aria-current");
    document.getElementById(viewId).hidden = !on;
  }
  const running = runningSessions();
  const count = document.getElementById("live-count");
  count.textContent = String(running);
  count.hidden = running === 0;
}

// A frame callback alone never runs in a hidden document, and a throttled one can lag by seconds: the
// page's DOM then goes stale while runs change under it, and a Grid opened in a background window
// showed no tiles for as long as it stayed there. The timer is the floor; whichever fires first renders.
function queueRender() {
  if (renderQueued) return;
  renderQueued = true;
  const timer = setTimeout(renderNow, 250);
  requestAnimationFrame(() => { clearTimeout(timer); renderNow(); });
}

function renderNow() {
  if (!renderQueued) return;
  renderQueued = false;
  const focusedKey = focusedItemKey();
  renderChrome();
  // Only the view on screen is rebuilt: the others are hidden, and their next render catches them up.
  const { tab, mode } = route();
  window.grid?.setShown(tab === "live" && mode === "grid");
  if (tab === "live") {
    renderLiveToolbar(mode);
    if (mode === "grid") {
      window.grid?.render();
    } else {
      renderSessions();
      renderTests();
      renderDetail();
    }
  } else {
    window.projects?.render();
  }
  restoreFocus(focusedKey);
  syncWatches();
}

// The key precept-dashboard put in the link. Kept in localStorage, which only this origin can read,
// port included: a cookie would be sent to every other service on 127.0.0.1 as well. Taken out of
// the address at once, so it is not left on screen or in history.
const keyName = "precept-dashboard-key";
let pageKey = null;
let locked = false;

function readStoredKey() {
  try { return localStorage.getItem(keyName); } catch { return null; }
}

function takeKey() {
  const params = new URLSearchParams(location.search);
  const fromAddress = params.get("key");
  if (fromAddress !== null) {
    params.delete("key");
    const rest = params.toString();
    history.replaceState(history.state, "", location.pathname + (rest ? `?${rest}` : "") + location.hash);
    if (fromAddress) {
      // Without storage (a private window that refuses it) the key still works for this tab.
      try { localStorage.setItem(keyName, fromAddress); } catch { }
      return fromAddress;
    }
  }
  return readStoredKey();
}

function showLocked() {
  locked = true;
  document.getElementById("app").hidden = true;
  document.getElementById("views").hidden = true;
  document.getElementById("connection").hidden = true;
  document.getElementById("locked").hidden = false;
  // A locked page is not reconnecting: it waits for a new link, which the banner would only obscure.
  ui.banner(null);
  // What was open answered the old dashboard, and its buttons would send to one that no longer knows this page.
  ui.closeAll();
  document.getElementById("toast-status").replaceChildren();
  document.getElementById("toast-alerts").replaceChildren();
}

function unlock(key) {
  pageKey = key;
  locked = false;
  document.getElementById("locked").hidden = true;
  document.getElementById("app").hidden = false;
  document.getElementById("views").hidden = false;
  document.getElementById("connection").hidden = false;
  // Offline until the first open, like a dropped connection: a command sent before it would be lost.
  ui.banner("Connecting…");
  connect();
  queueRender();
}

// A browser does not say why a socket would not open. A dashboard that is down fails this request
// too, and is retried; one that answers 401 has a different key (it restarted on the same port), and
// retrying would only show "reconnecting…" for ever.
async function keyRefused() {
  try {
    const response = await fetch("/api/key", { headers: { "X-Precept-Key": pageKey }, cache: "no-store" });
    return response.status === 401;
  } catch {
    return false;
  }
}

function connect() {
  const pill = document.getElementById("connection");
  socket = new WebSocket(`ws://${location.host}/ui?key=${encodeURIComponent(pageKey)}`);
  socket.binaryType = "arraybuffer";
  socket.onopen = () => {
    pill.textContent = "live";
    pill.className = "pill live";
    ui.banner(null);
    window.folders?.opened();
    queueRender();
  };
  socket.onmessage = e => (typeof e.data === "string" ? onMessage(e.data) : onFrame(e.data));
  socket.onclose = async () => {
    pill.textContent = "reconnecting…";
    pill.className = "pill";
    ui.banner("Connection lost. Reconnecting…");
    // The dashboard replays everything on connect, so the old view is thrown away rather than merged.
    sentWatches.clear();
    for (const f of state.frames.values()) URL.revokeObjectURL(f.url);
    state.frames.clear();
    state.sessions.clear();
    window.projects?.reset();
    window.folders?.reset();
    // Until the new connection's replay ends, a project missing from the catalog is only not back yet.
    replayed = false;
    queueRender();
    if (await keyRefused()) {
      // Only if it is still this tab's key: another tab may have stored a newer one meanwhile.
      let stored = null;
      try { stored = localStorage.getItem(keyName); } catch { }
      // Another tab may have stored a newer key while the check was in flight; the storage event
      // skipped it because this tab was not locked yet.
      if (stored && stored !== pageKey) { unlock(stored); return; }
      try { if (stored === pageKey) localStorage.removeItem(keyName); } catch { }
      showLocked();
      return;
    }
    setTimeout(connect, 1000);
  };
}

// Opening the new link in another tab stores its key; a locked tab takes it up from there.
window.addEventListener("storage", e => {
  if (locked && e.key === keyName && e.newValue) unlock(e.newValue);
});

const docsUrl = "https://autom3tion.github.io/precept-docs/dashboard.html";

// The ⚙ popover. Built here rather than in the markup so later settings can be appended to it.
function setUpSettings() {
  const button = document.getElementById("settings");
  // A group, not a menu: a menu may hold only menu items, and this one holds a select.
  const menu = el("div", { id: "settings-menu", class: "menu", role: "group", "aria-label": "Settings", hidden: "" },
    el("div", { class: "menu-title" }, "Settings"),
    editorChoice(),
    el("a", { href: docsUrl, target: "_blank", rel: "noopener noreferrer" }, "Dashboard documentation ↗"));
  button.after(menu);

  const open = on => {
    menu.hidden = !on;
    button.setAttribute("aria-expanded", on ? "true" : "false");
  };
  button.addEventListener("click", () => {
    open(menu.hidden);
    if (!menu.hidden) menu.querySelector("select")?.focus();
  });
  document.addEventListener("mousedown", e => {
    if (!menu.hidden && !menu.contains(e.target) && !button.contains(e.target)) open(false);
  });
  // On the document, in the capturing phase: focus can still be on ⚙ itself, and the detail panel's
  // own Esc handler would otherwise close the panel under an open menu.
  document.addEventListener("keydown", e => {
    if (e.key !== "Escape" || menu.hidden) return;
    e.preventDefault();
    e.stopPropagation();
    open(false);
    button.focus();
  }, true);
  menu.addEventListener("focusout", e => {
    // Only when focus went somewhere else: a click on the menu's own text moves it to nothing.
    if (e.relatedTarget && !menu.contains(e.relatedTarget) && e.relatedTarget !== button) open(false);
  });
}

// Per browser, like the choice itself: the machine that clicks the link is the one whose editor opens.
function editorChoice() {
  const select = el("select", { id: "editor-choice", "data-key": "editor-choice" },
    window.editor.list.map(e => el("option", { value: e.id }, e.label)));
  select.value = window.editor.current();
  select.addEventListener("change", () => {
    window.editor.set(select.value);
    window.detail?.render();
    queueRender();
  });
  return el("label", { class: "menu-field", for: "editor-choice" }, el("span", {}, "Open tests in"), select);
}

// Deferred scripts all run before DOMContentLoaded, so by then projects.js has defined window.projects
// and no message the replay sends it can arrive first and be lost.
document.addEventListener("DOMContentLoaded", () => {
  setUpSettings();
  const key = takeKey();
  if (key) unlock(key);
  else showLocked();
});

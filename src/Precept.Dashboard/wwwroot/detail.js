// The project view's detail panel: a test's scenario or method beside its last run. The source is the
// project's own text and the run's log is the test's own, so both are written as text nodes only:
// through app.js's el() or the highlighter, which builds spans and never parses markup.
"use strict";

((live) => {
  const widthKey = "precept-dashboard-panel";
  const minWidth = 320;
  const narrow = window.matchMedia("(max-width: 900px)");

  // What the panel shows. `source` is the latest reply to the latest request; `sentOn` is the socket
  // that request went out on, because a reply lost with a dropped connection has to be asked for again.
  let sel = null;
  let seq = 0;
  // Holding ↑/↓ walks the list faster than the dashboard can read files: a request that follows another
  // within this long waits it out, so only the row the reader stops on is read.
  const settleMs = 120;
  let sendTimer = null;
  let lastRequestAt = -Infinity;
  // The width on screen, which a saved one may not be: the clamp keeps room for the list.
  let applied = null;
  let headKey = null;
  let bodyKey = null;
  // The Last run log is appended to while the test runs rather than rewritten, so a reader selecting
  // text in it, or scrolled up, keeps their place: the run tab rebuilds only when more than that changed.
  let logPre = null;
  let logShown = 0;
  let logBase = null;

  const head = el("div", { class: "dp-head" });
  const tabs = el("div", { class: "dp-tabs", role: "tablist", "aria-label": "Test detail" });
  const body = el("div", { class: "dp-body" });
  const handle = el("div", { class: "dp-handle", role: "separator", "aria-orientation": "vertical", "aria-label": "Resize the detail panel", tabindex: "0" });
  const panel = el("aside", { class: "detail-panel", role: "complementary", "aria-label": "Test detail" }, handle, head, tabs, body);
  const backdrop = el("div", { class: "dp-backdrop", onclick: () => close() });
  const wrap = el("div", { class: "dp-wrap", hidden: "" }, backdrop, panel);

  function storedWidth() {
    let w = null;
    try { w = Number(localStorage.getItem(widthKey)); } catch { }
    return Number.isFinite(w) && w >= minWidth ? w : 420;
  }

  // The body keeps at least room for the list beside the panel, whatever width was saved on a wider screen.
  function applyWidth(w) {
    const grid = wrap.parentElement;
    const max = Math.max(minWidth, (grid?.clientWidth ?? window.innerWidth) - 380);
    const clamped = Math.round(Math.min(Math.max(w, minWidth), max));
    grid?.style.setProperty("--panel-w", `${clamped}px`);
    applied = clamped;
    return clamped;
  }

  function saveWidth(w) { try { localStorage.setItem(widthKey, String(w)); } catch { } }

  handle.addEventListener("pointerdown", e => {
    if (narrow.matches) return;
    e.preventDefault();
    handle.setPointerCapture(e.pointerId);
    const grid = wrap.parentElement;
    let last = storedWidth();
    const move = ev => { last = applyWidth(grid.getBoundingClientRect().right - ev.clientX); };
    // Capture can also end without an up or a cancel (the handle rebuilt, the window losing focus), and
    // then only lostpointercapture says so; the listeners would otherwise follow the pointer for ever.
    let done = false;
    const up = () => {
      if (done) return;
      done = true;
      handle.removeEventListener("pointermove", move);
      handle.removeEventListener("pointerup", up);
      handle.removeEventListener("pointercancel", up);
      handle.removeEventListener("lostpointercapture", up);
      saveWidth(last);
    };
    handle.addEventListener("pointermove", move);
    handle.addEventListener("pointerup", up);
    handle.addEventListener("pointercancel", up);
    handle.addEventListener("lostpointercapture", up);
  });
  handle.addEventListener("keydown", e => {
    const step = e.key === "ArrowLeft" ? 16 : e.key === "ArrowRight" ? -16 : 0;
    if (!step) return;
    e.preventDefault();
    saveWidth(applyWidth((applied ?? storedWidth()) + step));
  });
  window.addEventListener("resize", () => { if (sel) applyWidth(storedWidth()); });

  function send(command) {
    if (socket?.readyState !== WebSocket.OPEN) return false;
    socket.send(JSON.stringify(command));
    return true;
  }

  // The request id is taken at once, so an answer to the row the reader just left is dropped even while
  // the new one is still waiting to be sent.
  function request() {
    sel.requestId = String(++seq);
    sel.source = null;
    sel.problem = null;
    sel.loading = true;
    sel.sentOn = null;
    clearTimeout(sendTimer);
    sendTimer = null;
    const now = performance.now();
    const rapid = now - lastRequestAt < settleMs;
    lastRequestAt = now;
    const target = sel;
    const go = () => {
      sendTimer = null;
      if (sel !== target) return;
      sel.sentOn = send({ kind: "testSource", id: sel.projectId, testId: sel.testId, requestId: sel.requestId }) ? socket : null;
    };
    if (rapid) sendTimer = setTimeout(go, settleMs);
    else go();
  }

  function open(projectId, testId, tab) {
    const same = sel?.projectId === projectId && sel?.testId === testId;
    const status = window.projects.statusOf(projectId, testId);
    const chosen = tab ?? (same ? sel.tab : status === "failed" ? "run" : "source");
    if (!same) {
      sel = { projectId, testId, tab: chosen, whole: false };
      request();
    } else {
      sel.tab = chosen;
    }
    headKey = bodyKey = null;
    queueRender();
    // A sheet covers the list, so the keyboard goes with it; beside the list it stays on the row.
    if (narrow.matches) requestAnimationFrame(() => panel.querySelector(".dp-close")?.focus());
  }

  function close() {
    if (!sel) return;
    const rowKey = `row:${sel.testId}`;
    sel = null;
    clearTimeout(sendTimer);
    sendTimer = null;
    headKey = bodyKey = null;
    logPre = null;
    wrap.hidden = true;
    wrap.parentElement?.classList.remove("has-panel");
    queueRender();
    requestAnimationFrame(() => {
      for (const node of document.querySelectorAll(".pv-row[data-key]")) if (node.dataset.key === rowKey) { node.focus({ preventScroll: true }); return; }
    });
  }

  function onMessage(m) {
    // Only the newest request's answer: an older one is for a test the reader has moved on from.
    if (m.kind !== "testSourceResult" || !sel || m.requestId !== sel.requestId) return;
    sel.loading = false;
    sel.source = m.ok && m.source ? m.source : null;
    sel.problem = sel.source ? null : (m.problem ?? "The source could not be read.");
    bodyKey = headKey = null;
  }

  // A dashboard that restarted answers "still being listed" until the project is listed again, and a
  // new listing can also bring a source location the old one lacked: either way, it is worth asking again.
  function onListing(projectId) {
    if (!sel || sel.projectId !== projectId || sel.loading || !sel.problem) return;
    request();
    headKey = bodyKey = null;
  }

  function selectedFor(projectId) { return sel?.projectId === projectId ? sel.testId : null; }

  // The linked run of the project's latest launch; else the newest run of this same project file that ran
  // the test, such as one started from a terminal. Only the same file: two checkouts of one project share
  // every test id, and one's failure is not the other's last run. A run that did not say where it was
  // built from matches nothing.
  function lastRun() {
    const linked = window.projects.linkedRun(window.projects.launches.get(sel.projectId));
    if (linked?.tests.has(sel.testId)) return { runId: window.projects.launches.get(sel.projectId).runId, t: linked.tests.get(sel.testId) };
    const path = window.projects.pathOf(sel.projectId);
    if (!path) return null;
    for (const [runId, s] of [...live.sessions.entries()].reverse()) {
      if (s.view?.projectPath === path && s.tests.has(sel.testId)) return { runId, t: s.tests.get(sel.testId) };
    }
    return null;
  }

  const chipClass = { passed: "chip pass", failed: "chip fail", skipped: "chip skip", running: "chip env" };

  function renderHead(test, status) {
    const p = window.projects;
    const runKey = `detail-run:${sel.testId}`;
    const link = sel.source ? window.editor.link(sel.source.absolutePath, sel.source.block?.markLine ?? sel.source.line) : null;
    const key = JSON.stringify([sel.projectId, sel.testId, test?.name, status, p.canRun(sel.projectId), p.isPending(sel.projectId, runKey), link, window.editor.label(), sel.tab]);
    if (key === headKey) return;
    headKey = key;

    // Busy at once, not on the next render: the click has to answer before the dashboard does.
    const run = el("button", { type: "button", class: "btn primary dp-run", "data-key": runKey,
      onclick: () => { p.runTest(sel.projectId, sel.testId, runKey); if (p.isPending(sel.projectId, runKey)) ui.busy(run, true); } }, "▶ Run this test");
    if (!p.canRun(sel.projectId) || !test) run.disabled = true;
    if (p.isPending(sel.projectId, runKey)) ui.busy(run, true);

    head.replaceChildren(
      el("div", { class: "dp-title-row" },
        el("h3", { class: "dp-title" }, test?.name ?? sel.testId),
        el("button", { type: "button", class: "icon-btn keep-online dp-close", "data-key": "detail-close", "aria-label": "Close the detail panel", onclick: () => close() }, "✕")),
      el("div", { class: "dp-meta" },
        el("span", { class: chipClass[status] ?? "chip" }, status === "idle" ? "not run" : status),
        test?.className ? el("span", { class: "dp-class" }, test.className) : null),
      el("div", { class: "dp-actions" },
        run,
        link ? el("a", { class: "btn ghost dp-editor", href: link, "data-key": "detail-editor" }, `Open in ${window.editor.label()} ↗`) : null));

    tabs.replaceChildren(...[["source", "Source"], ["run", "Last run"]].map(([id, label]) => {
      const on = sel.tab === id;
      return el("button", { type: "button", role: "tab", class: "dp-tab" + (on ? " selected" : ""), "aria-selected": on ? "true" : "false",
        "data-key": `detail-tab:${id}`, onclick: () => { sel.tab = id; headKey = bodyKey = null; queueRender(); } }, label);
    }));
  }

  function copy(text) {
    if (!navigator.clipboard) { ui.toast({ text: "This browser does not allow copying from the page.", kind: "error" }); return; }
    navigator.clipboard.writeText(text).then(
      () => ui.toast({ text: "Copied", kind: "success" }),
      () => ui.toast({ text: "The path could not be copied.", kind: "error" }));
  }

  // One grid row per source line: the number as its own column, so a selection of the code does not
  // pick the numbers up with it.
  function code(block, language, marked, cls) {
    const lines = window.highlight[language === "gherkin" ? "gherkin" : "csharp"](block.lines);
    const rows = [];
    lines.forEach((ln, i) => {
      const n = block.startLine + i;
      const gutter = el("span", { class: "gn", "aria-hidden": "true" }, String(n));
      if (marked(n)) { ln.classList.add("hl"); gutter.classList.add("hl"); }
      rows.push(gutter, ln);
    });
    return el("div", { class: "code" + (cls ? " " + cls : "") }, rows);
  }

  function renderSource() {
    const key = JSON.stringify(["source", sel.requestId, sel.loading, !!sel.source, sel.problem, sel.whole]);
    if (key === bodyKey) return;
    bodyKey = key;
    logPre = null;
    if (sel.loading) { body.replaceChildren(el("div", { class: "dp-loading" }, ui.spinner(), "Loading source…")); return; }
    if (!sel.source) { body.replaceChildren(el("div", { class: "empty" }, sel.problem)); return; }

    const s = sel.source;
    const line = s.block.markLine ?? s.line;
    const nodes = [el("div", { class: "dp-caption" },
      el("code", { title: s.absolutePath }, `${s.file}:${line}`),
      el("button", { type: "button", class: "link-btn keep-online", "data-key": "detail-copy", onclick: () => copy(`${s.absolutePath}:${line}`) }, "Copy path"))];

    if (s.language === "gherkin") {
      const canWiden = !!s.whole && s.whole.lines.length !== s.block.lines.length;
      if (canWiden) {
        nodes.push(el("button", { type: "button", class: "link-btn keep-online dp-whole", "data-key": "detail-whole",
          onclick: () => { sel.whole = !sel.whole; bodyKey = null; queueRender(); } }, sel.whole ? "Show this scenario only" : "Show whole feature"));
      }
      if (sel.whole && canWiden) {
        const first = s.block.startLine, last = s.block.startLine + s.block.lines.length - 1;
        const view = code(s.whole, "gherkin", n => n >= first && n <= last);
        nodes.push(view);
        body.replaceChildren(...nodes);
        // Only the panel scrolls: scrollIntoView on a line wider than the panel would also slide the code sideways.
        const target = view.querySelector(".gn.hl");
        if (target) body.scrollTop += target.getBoundingClientRect().top - body.getBoundingClientRect().top - body.clientHeight / 3;
        return;
      }
      if (s.background) {
        nodes.push(el("details", { class: "dp-background", open: "" }, el("summary", {}, "Background"), code(s.background, "gherkin", () => false, "muted")));
      }
      // The listed line: an outline's Examples row for this test, or the scenario's own header.
      nodes.push(code(s.block, "gherkin", n => n === s.block.markLine));
    } else {
      if (s.approximate) nodes.push(el("div", { class: "notice" }, "Showing the lines around this test; the method's end could not be found."));
      nodes.push(code(s.block, "csharp", n => n === s.block.markLine));
    }
    body.replaceChildren(...nodes);
  }

  function formatDuration(ms) {
    const s = Math.max(0, ms) / 1000;
    return s < 1 ? `${Math.round(ms)} ms` : s < 60 ? `${s.toFixed(1)} s` : `${Math.floor(s / 60)} min ${String(Math.floor(s % 60)).padStart(2, "0")} s`;
  }

  function renderRun() {
    const found = lastRun();
    const t = found?.t;
    const base = t ? JSON.stringify(["run", found.runId, t.id, t.state, t.outcome, t.durationMs, t.attempt, t.maxAttempts, !!t.final]) : "run|none";
    const lines = t && !t.final && t.state === "running" ? liveLog(t) : null;
    // Only the log grew: append the new lines to what is on screen.
    if (base === logBase && bodyKey === base && logPre && lines && lines.length >= logShown) {
      if (lines.length > logShown) {
        const atBottom = logPre.scrollTop + logPre.clientHeight >= logPre.scrollHeight - 4;
        logPre.append(document.createTextNode((logShown ? "\n" : "") + lines.slice(logShown).join("\n")));
        logShown = lines.length;
        if (atBottom) logPre.scrollTop = logPre.scrollHeight;
      }
      return;
    }
    if (base === bodyKey && !lines) return;
    bodyKey = logBase = base;
    logPre = null;
    logShown = 0;

    if (!t) { body.replaceChildren(el("div", { class: "empty" }, "This test hasn't run here yet.")); return; }

    const status = t.state === "running" ? "running" : (t.outcome ?? "skipped");
    const facts = [el("span", { class: chipClass[status] ?? "chip" }, status)];
    if (t.state === "finished") facts.push(el("span", {}, formatDuration(t.durationMs)));
    if (t.maxAttempts > 1) facts.push(el("span", {}, `attempt ${t.attempt} of ${t.maxAttempts}`));
    const nodes = [el("div", { class: "dp-facts" }, facts)];

    const f = t.final;
    if (f?.failure) {
      nodes.push(el("h4", {}, "Failure"));
      nodes.push(el("pre", { class: "dp-failure" }, `${f.failure.type}: ${f.failure.message}${f.failure.stackTrace ? "\n\n" + f.failure.stackTrace : ""}`));
    } else if (f?.skipReason) {
      nodes.push(el("div", { class: "notice" }, f.skipReason));
    }

    nodes.push(el("h4", {}, t.state === "running" ? "Log (live)" : "Log"));
    if (t.state === "finished" && !f) {
      nodes.push(el("p", { class: "faint" }, "This test finished before the dashboard connected. Its log is in the run's TRX report."));
    } else {
      const shown = f ? f.messages : lines;
      logPre = el("pre", { class: "dp-log" }, shown.length ? shown.join("\n") : "");
      logShown = shown.length;
      nodes.push(logPre);
    }

    if (f?.artifacts?.length) {
      nodes.push(el("h4", {}, "Artifacts"));
      nodes.push(el("ul", { class: "artifacts" }, f.artifacts.map((a, i) =>
        el("li", {}, el("span", {}, a.description), el("code", {}, a.path),
          el("button", { type: "button", class: "keep-online", "data-key": `detail-artifact:${i}`, onclick: () => copy(a.path) }, "Copy path")))));
    }
    body.replaceChildren(...nodes);
    if (logPre && t.state === "running") logPre.scrollTop = logPre.scrollHeight;
  }

  // Called on every render of the project view. The panel keeps its own keys, apart from the panes',
  // so a log line redraws the Last run tab and nothing else.
  function render() {
    const { projectId } = route();
    if (sel && route().tab === "projects" && projectId !== sel.projectId) { close(); return; }
    if (!sel) { wrap.hidden = true; return; }
    const grid = wrap.parentElement;
    if (!grid) return;
    wrap.hidden = false;
    if (!grid.classList.contains("has-panel")) { grid.classList.add("has-panel"); applyWidth(storedWidth()); }
    // Asked again once there is a connection to ask on: the first answer died with the old one.
    if (sel.loading && !sendTimer && sel.sentOn !== socket && socket?.readyState === WebSocket.OPEN) { request(); bodyKey = null; }

    const test = window.projects.testOf(sel.projectId, sel.testId);
    renderHead(test, window.projects.statusOf(sel.projectId, sel.testId));
    if (sel.tab === "run") renderRun();
    else renderSource();
  }

  // Beside the list, Esc closes the panel; inside a dialog or a menu, theirs comes first. On another tab
  // the panel is not on screen, and Esc belongs to whatever is.
  document.addEventListener("keydown", e => {
    if (e.key !== "Escape" || !sel || e.defaultPrevented || route().tab !== "projects") return;
    if (document.querySelector(".dialog-backdrop")) return;
    if (e.target instanceof Element && e.target.closest("input, select, textarea")) return;
    e.preventDefault();
    close();
  });

  window.detail = { open, close, onMessage, onListing, render, selectedFor, element: wrap };
})(state);

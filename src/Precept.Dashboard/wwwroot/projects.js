// The Projects tab. Paths, names, versions and errors come from the user's projects and MSBuild, so
// like everything else on this page they are written with textContent through app.js's el().
"use strict";

// Wrapped because classic scripts share one global scope: app.js already declares a top-level `state`.
// That one, the live runs, comes in as `live`: the name `state` is taken inside for the projects' own.
((live) => {
  const state = {
    projects: new Map(), folderViews: [], note: null, problems: [], search: "",
    listings: new Map(), busy: new Set(), output: new Map(),
    // Per project, its latest launch and the reason its last run request was refused.
    launches: new Map(), refused: new Map(),
    // The reader's choices, kept across reconnects: the replay brings back the data, not these.
    // groupBy: per project, whether the left list shows suites or tags. picked: per project and per
    // grouping, the rows the reader selected, by key; the first row stands in when none is.
    groupBy: new Map(), picked: new Map(), environment: new Map(), filter: "",
  };
  // The dashboard keeps this many lines of a build's output, and so does the page. It trims only once
  // the slack is used up: every trim rewrites the whole <pre>, which on each batch would cost the
  // reader's selection and scroll for as long as a long build keeps writing.
  const maxOutputLines = 5000;
  const outputSlack = 500;
  // Per project, bumped by every message that changes what its view shows; the view rebuilds its panes
  // only when this moved, so a live run's messages do not keep tearing them down under the reader.
  const changes = new Map();
  // Per project, bumped when the output is replaced rather than added to, so the <pre> is rewritten.
  const outputGeneration = new Map();
  const openOutput = new Set();
  // The project whose view sent openProject; cleared on leaving it, so coming back asks again.
  let requested = null;
  let view = null;
  // Per project, the run bar of its latest launch: what the launch was asked to run and whether the
  // reader closed the bar. A launch message says neither, so both come from the click (pending, per
  // project) and are matched to the launch the click started, by launch id. Kept across reconnects:
  // the replay brings the launch back, not what it was asked to run.
  const runBar = new Map();
  const pending = new Map();
  // The project this page last asked to run, and the one whose launch it still has to announce. Every
  // page hears every launch and refusal; only the page that clicked says anything about them.
  let lastAsked = null;
  let pendingToast = null;
  // A toast's "Open live run" clicked before the run connected: it waits for the link rather than
  // open an empty view. At most one: a later early click takes the slot and closes the toast before it.
  let openWhenLinked = null;
  // Projects whose listing the dashboard has answered since this connection opened, listed or not.
  const answered = new Set();
  // Launches the reader asked to stop, so their Stop stays busy until the launch says it ended.
  const stopping = new Set();
  // When each project's listing started, for the first-open screen's clock. A reconnect restarts it.
  const busySince = new Map();
  // Refresh pressed and the listing not yet under way: the button answers the click at once.
  const refreshing = new Set();
  // Launches that have been running for a while without a run connecting back.
  const unlinked = new Set();
  const noRunIdAfterMs = 10000;
  // Projects the page has been told about, and when each one that arrived after the replay did: those are
  // new to the reader and fade in. The time, not a flag, because the grid is rebuilt on every message and a
  // rebuilt card has to carry on its animation from where it was rather than start it again.
  const seen = new Set();
  const arrived = new Map();
  const settling = new Set();
  const newCardMs = 2000;

  function changed(id) { changes.set(id, (changes.get(id) ?? 0) + 1); }

  function send(command) {
    if (socket?.readyState !== WebSocket.OPEN) return false;
    socket.send(JSON.stringify(command));
    return true;
  }

  // Taking a project off the list loses its last run and its place on the page, so it asks first.
  function confirmRemove(p, name) {
    const key = `remove:${p.id}`;
    const confirm = ui.dialog({
      title: "Remove this project?",
      body: el("p", { class: "confirm-text", title: p.path }, `Remove ${name} from the list? Add its folder again to bring it back.`),
      actions: [
        { label: "Cancel", dismiss: true, onClick: () => confirm.close() },
        { label: "Remove", kind: "danger", onClick: () => {
          confirm.close();
          if (send({ kind: "removeProject", id: p.id })) ui.toast({ text: `${name} removed from the list`, kind: "success" });
        } },
      ],
      // The bin button that opened it is rebuilt by any render meanwhile, so a cancelled confirm finds its successor.
      onClose: () => {
        const more = [...document.querySelectorAll(".card-wrap .more[data-key]")].find(b => b.dataset.key === key);
        if (more && document.activeElement !== more && !document.querySelector(".dialog-backdrop")) more.focus({ preventScroll: true });
      },
    });
  }

  function onMessage(m) {
    switch (m.kind) {
      case "project":
        state.projects.set(m.project.id, m.project);
        if (!seen.has(m.project.id)) {
          seen.add(m.project.id);
          if (replayed) arrived.set(m.project.id, performance.now());
        }
        changed(m.project.id);
        break;
      case "projectRemoved":
        state.projects.delete(m.id);
        seen.delete(m.id);
        arrived.delete(m.id);
        changed(m.id);
        // Added back under the same id, it is a project the dashboard has not been asked to list.
        if (requested === m.id) requested = null;
        break;
      case "folders":
        state.folderViews = m.folders || [];
        state.note = m.note ?? null;
        break;
      case "catalogProblem":
        // The load and the save can each report one; the same text twice says nothing new.
        if (!state.problems.includes(m.message)) state.problems.push(m.message);
        break;
      case "tests":
        onTests(m);
        break;
      case "output":
        onOutput(m);
        break;
      case "launch":
        onLaunch(m);
        break;
      case "launchRefused":
        state.refused.set(m.id, m.reason);
        if (lastAsked === m.id && pending.has(m.id)) {
          ui.toast({ text: `The run was not started. ${m.reason}`, kind: "error" });
          if (pendingToast === m.id) pendingToast = null;
        }
        pending.delete(m.id);
        changed(m.id);
        break;
    }
  }

  function onTests(m) {
    // Only a listing that a build just produced opens the output by itself; one replayed after a
    // reconnect would reopen a panel the reader had closed.
    const fromBuild = state.busy.has(m.id);
    refreshing.delete(m.id);
    if (!m.busy) {
      answered.add(m.id);
      busySince.delete(m.id);
    }
    if (m.busy) {
      // Kept if the page started the clock when it asked, so the busy reply does not set it back to 0:00.
      if (!fromBuild && !busySince.has(m.id)) busySince.set(m.id, Date.now());
      // The previous listing stays on screen until the new one replaces it.
      state.busy.add(m.id);
    } else {
      state.busy.delete(m.id);
      if (m.listing) state.listings.set(m.id, m.listing);
      else state.listings.delete(m.id);
      if (fromBuild && m.listing && needsOutput(m.listing)) openOutput.add(m.id);
    }
    changed(m.id);
  }

  // The build failed or listed nothing: the reason is in the output, not in the panes.
  function needsOutput(listing) {
    return listing.fromLastGoodBuild || (listing.tests.length === 0 && !!listing.note);
  }

  function onOutput(m) {
    let lines = state.output.get(m.id);
    if (m.reset || !lines) {
      lines = [];
      state.output.set(m.id, lines);
      outputGeneration.set(m.id, (outputGeneration.get(m.id) ?? 0) + 1);
    }
    lines.push(...(m.lines || []));
    if (lines.length >= maxOutputLines + outputSlack) {
      lines.splice(0, lines.length - maxOutputLines);
      outputGeneration.set(m.id, (outputGeneration.get(m.id) ?? 0) + 1);
    }
  }

  function isActive(launch) { return launch?.state === "building" || launch?.state === "running"; }

  function onLaunch(m) {
    const previous = state.launches.get(m.id);
    const launch = m.launch;
    state.launches.set(m.id, launch);
    if (previous?.id !== launch.id) {
      // A new launch: the previous one's statuses and refusal give way to it. A replay after a reconnect
      // is not new to the run bar, which keeps what it was asked to run and whether it was closed.
      state.refused.delete(m.id);
      if (runBar.get(m.id)?.launchId !== launch.id) {
        const asked = pending.get(m.id);
        runBar.set(m.id, { launchId: launch.id, scope: asked?.scope ?? null, total: asked?.total ?? null, dismissed: false, endedAt: null });
      }
      pending.delete(m.id);
      if (pendingToast === m.id) {
        pendingToast = null;
        launchToast(m.id, launch);
      }
    }
    if (previous?.id === launch.id && isActive(previous) && !isActive(launch)) {
      const bar = runBar.get(m.id);
      if (bar?.launchId === launch.id) bar.endedAt = Date.now();
    }
    if (!isActive(launch)) stopping.delete(launch.id);
    if (openWhenLinked?.launchId === launch.id) followLink(launch);
    // Another launch took the project's place: the one the toast was waiting on will never link now.
    else if (openWhenLinked?.projectId === m.id) stopWaiting();
    if (launch.state === "running" && !launch.runId) {
      setTimeout(() => {
        const current = state.launches.get(m.id);
        if (current?.id !== launch.id || current.state !== "running" || current.runId) return;
        unlinked.add(launch.id);
        changed(m.id);
        queueRender();
      }, noRunIdAfterMs);
    }
    // An app that ran and ended without a run linking to it never will; waiting out the timer above
    // would leave the tests showing idle dots with no reason. A build that failed or was stopped ran
    // no app, so it has nothing to explain.
    // A stop is the reader's own doing, so it gets no "older Precept" explanation either.
    const ranApp = launch.state === "finished" || (launch.state !== "stopped" && previous?.id === launch.id && previous.state === "running");
    if (!isActive(launch) && !launch.runId && ranApp) unlinked.add(launch.id);
    // Only a launch this page saw end opens the output: one replayed after a reconnect would reopen a
    // panel the reader had closed.
    if (previous?.id === launch.id && isActive(previous) && !isActive(launch) && launchNeedsOutput(launch)) openOutput.add(m.id);
    changed(m.id);
  }

  // A failed test explains a non-zero exit by itself; without one, the reason is in the output.
  function launchNeedsOutput(launch) {
    if (launch.state === "failed") return true;
    if (launch.state !== "finished" || !launch.exitCode) return false;
    for (const t of linkedRun(launch)?.tests.values() ?? []) if (t.outcome === "failed") return false;
    return true;
  }

  function linkedRun(launch) { return launch?.runId ? live.sessions.get(launch.runId) : undefined; }

  function openLiveRun(runId) {
    live.selectedSession = runId;
    live.selectedTest = null;
    live.selectedBrowser = null;
    navigate("#/live");
  }

  // This page's own label first, from the click; else the dashboard's, for a launch another page started
  // or one replayed to a page that has just opened.
  function scopeOf(bar, launch) { return bar?.scope ?? launch?.scope ?? "Tests"; }

  function launchToast(id, launch) {
    const bar = runBar.get(id);
    const total = bar?.total;
    const counted = total != null ? ` · ${total} test${total === 1 ? "" : "s"}` : "";
    const toast = ui.toast({
      text: `▶ ${scopeOf(bar, launch)} launched${counted}`,
      // Let go of by the reader, the toast no longer wants the live view opened when the run links.
      onClose: () => { if (openWhenLinked?.toast === toast) openWhenLinked = null; },
      action: {
        label: "Open live run →",
        onClick: () => {
          const current = state.launches.get(id);
          if (current?.id === launch.id && current.runId) { openLiveRun(current.runId); return true; }
          if (current?.id === launch.id && isActive(current)) {
            if (openWhenLinked?.toast !== toast) stopWaiting();
            toast.keep();
            ui.busy(toast.action, true);
            openWhenLinked = { projectId: id, launchId: launch.id, toast };
            return false;
          }
          noLiveRun(current?.id === launch.id ? current : launch);
          return true;
        },
      },
    });
  }

  // Called on every change to the launch a toast is waiting on.
  function followLink(launch) {
    if (launch.runId) {
      stopWaiting();
      openLiveRun(launch.runId);
    } else if (!isActive(launch)) {
      stopWaiting();
      noLiveRun(launch);
    }
  }

  // The slot is emptied before the toast closes, so its onClose finds nothing left to cancel.
  function stopWaiting() {
    const waiting = openWhenLinked;
    openWhenLinked = null;
    waiting?.toast.close();
  }

  function noLiveRun(launch) {
    const why = launch?.state === "failed" ? launch.reason ?? "The build failed."
      : launch?.state === "stopped" ? "The run was stopped."
      : "The run never connected to the dashboard. Output shows everything.";
    ui.toast({ text: `There is no live run to open. ${why}` });
  }

  function stop(id, launch) {
    stopping.add(launch.id);
    send({ kind: "stop", id });
    queueRender();
  }

  function onRowSelect(projectId, testId) { window.detail?.open(projectId, testId); }

  // The runs of this project, newest first: the linked run of its latest launch, and every run of the same
  // project file, such as one started from a terminal or an IDE. Only the same file: two checkouts of one
  // project share every test id, and one's failure is not the other's last run. A run that did not say
  // where it was built from matches nothing but its launch.
  function projectRuns(projectId) {
    const linkedId = state.launches.get(projectId)?.runId;
    const path = state.projects.get(projectId)?.path;
    const runs = [];
    for (const [runId, s] of live.sessions) {
      if (runId === linkedId || (path && s.view?.projectPath === path)) runs.push({ runId, s });
    }
    return runs.reverse();
  }

  // The test's latest run in this project, whoever started it; a run of a few tags leaves the others alone.
  function latestRun(projectId, testId) {
    for (const { runId, s } of projectRuns(projectId)) {
      const t = s.tests.get(testId);
      if (t) return { runId, s, t };
    }
    return null;
  }

  function statusOf(projectId, testId) {
    const found = latestRun(projectId, testId);
    if (!found) return "idle";
    const { runId, s, t } = found;
    // A process that is gone runs nothing, whatever the run last said about the test. A launch says so
    // as soon as it is stopped; any other run once its connection closes.
    if (t.state === "running") {
      const launch = state.launches.get(projectId);
      const alive = s.view?.status === "running" && (launch?.runId !== runId || isActive(launch));
      return alive ? "running" : "stopped";
    }
    return t.outcome === "passed" || t.outcome === "failed" ? t.outcome : "skipped";
  }

  function dot(status) {
    return el("span", status === "idle" ? { class: "dot" } : { class: `dot ${status}`, title: status });
  }

  const severity = ["idle", "passed", "skipped", "stopped", "running", "failed"];

  function worst(statuses) {
    let result = "idle";
    for (const s of statuses) if (severity.indexOf(s) > severity.indexOf(result)) result = s;
    return result;
  }

  // What the panes show of the project's runs, and nothing else: a log line changes none of it, and a
  // rebuild on every one would take the buttons away from under the reader's click for the whole run.
  function runSignature(projectId) {
    let signature = "";
    for (const { runId, s } of projectRuns(projectId)) {
      signature += `${runId}|${s.view?.status}\n`;
      for (const t of s.tests.values()) signature += `${t.id}|${t.state}|${t.outcome}|${t.durationMs}\n`;
    }
    return signature;
  }

  // "Running n / m": n finished in the linked run, m the tests the launch was asked to run.
  function launchProgress(launch) {
    const run = linkedRun(launch);
    let finished = 0;
    for (const t of run?.tests.values() ?? []) if (t.state === "finished") finished++;
    const bar = runBar.get(launch.projectId);
    const selected = (bar?.launchId === launch.id ? bar.total : null) ?? run?.view?.testCount;
    return selected
      ? { text: `Running ${finished} / ${selected}`, fraction: finished / selected }
      : { text: `Running ${finished}`, fraction: null };
  }

  // The dashboard replays the whole catalog on connect, so anything held from before is stale.
  function reset() {
    state.projects.clear();
    state.folderViews = [];
    state.note = null;
    state.problems = [];
    state.listings.clear();
    state.busy.clear();
    state.output.clear();
    state.launches.clear();
    state.refused.clear();
    // A click whose launch the old connection never announced has nothing left to match.
    pending.clear();
    pendingToast = null;
    // The launch it waited on may not come back in the replay, and a busy button must not outlive it.
    stopWaiting();
    answered.clear();
    lastAsked = null;
    refreshing.clear();
    busySince.clear();
    openOutput.clear();
    for (const id of [...changes.keys()]) changed(id);
    for (const id of [...outputGeneration.keys()]) outputGeneration.set(id, outputGeneration.get(id) + 1);
    // The new connection has not been asked for this project's tests yet.
    requested = null;
  }

  function segments(path) { return path.split(/[\\/]/).filter(Boolean); }

  function nameOf(p) {
    if (p.facts?.name) return p.facts.name;
    const file = segments(p.path).pop() ?? p.path;
    return file.replace(/\.[^.]+proj$/i, "");
  }

  // The folder and its parent, not the file: two projects of the same name differ in where they live,
  // and their file name is the same as their name.
  function shortPath(path) {
    const folders = segments(path).slice(0, -1);
    return folders.length <= 2 ? path : "…/" + folders.slice(-2).join("/");
  }

  function ago(iso) {
    const seconds = Math.max(0, (Date.now() - new Date(iso).getTime()) / 1000);
    if (!Number.isFinite(seconds)) return "";
    if (seconds < 60) return "just now";
    if (seconds < 3600) return `${Math.floor(seconds / 60)} min ago`;
    if (seconds < 86400) return `${Math.floor(seconds / 3600)} h ago`;
    return `${Math.floor(seconds / 86400)} d ago`;
  }

  function svg(tag, attrs, ...children) {
    const node = document.createElementNS("http://www.w3.org/2000/svg", tag);
    for (const [key, value] of Object.entries(attrs)) node.setAttribute(key, value);
    node.append(...children);
    return node;
  }

  function trashIcon() {
    return svg("svg", { viewBox: "0 0 20 20", class: "icon", "aria-hidden": "true" },
      svg("path", { d: "M3.5 5.5h13M8 5.5V4a1 1 0 011-1h2a1 1 0 011 1v1.5M5 5.5l.8 10.6a1 1 0 001 .9h6.4a1 1 0 001-.9L15 5.5M8.5 9v5M11.5 9v5" }));
  }

  // A share that is not nothing never reads 0%, and one that is not everything never reads 100%.
  function percent(part, whole) {
    if (whole <= 0) return 0;
    const pct = Math.round((part / whole) * 100);
    return part > 0 && part < whole ? Math.min(99, Math.max(1, pct)) : pct;
  }

  // The latest run's pass rate: passed out of every result the run reported.
  function ring(r) {
    const total = r.passed + r.failed + r.skipped;
    if (total === 0) return null;
    const pct = percent(r.passed, total);
    const tone = r.failed > 0 ? "fail" : "pass";
    return el("span", { class: `card-ring ${tone}`, role: "img", "aria-label": `${pct}% passed in the latest run` },
      svg("svg", { viewBox: "0 0 56 56", "aria-hidden": "true" },
        svg("circle", { class: "ring-track", cx: "28", cy: "28", r: "24", pathLength: "100" }),
        svg("circle", { class: "ring-fill", cx: "28", cy: "28", r: "24", pathLength: "100", "stroke-dasharray": `${pct} 100` })),
      el("span", { class: "ring-text", "aria-hidden": "true" }, `${pct}%`));
  }

  function breakdown(r) {
    const total = r.passed + r.failed + r.skipped;
    return el("span", { class: "card-rows" }, [["Passed", r.passed, "pass"], ["Failed", r.failed, "fail"], ["Skipped", r.skipped, "skip"]].map(([label, count, tone]) => {
      const fill = el("span", { class: "row-fill" });
      // Through the style object: the policy allows no style attributes.
      fill.style.width = `${total > 0 ? (count / total) * 100 : 0}%`;
      return el("span", { class: `card-row ${tone}` },
        el("span", { class: "row-label" }, el("span", { class: "row-dot", "aria-hidden": "true" }), label),
        el("span", { class: "row-bar", "aria-hidden": "true" }, fill),
        el("span", { class: "row-count" }, String(count)),
        el("span", { class: "row-pct" }, `${percent(count, total)}%`));
    }));
  }

  function latest(p) {
    const r = p.lastRun;
    if (!r) return el("span", { class: "card-latest" }, el("span", { class: "card-latest-title faint" }, "Not run yet"));
    const ran = r.passed + r.failed + r.skipped;
    const facts = [r.environment ? `Latest on ${r.environment}` : "Latest", ago(r.at)];
    const took = r.startedAt ? new Date(r.at).getTime() - new Date(r.startedAt).getTime() : NaN;
    if (Number.isFinite(took)) facts.push(duration(took));
    if (p.testCount != null && ran < p.testCount) facts.push(`${ran} of ${p.testCount} run`);
    return el("span", { class: "card-latest" }, el("span", { class: "card-latest-title" }, facts.join(" · ")), breakdown(r));
  }

  function card(p) {
    const name = nameOf(p);
    const meta = [];
    if (p.facts?.preceptVersion) meta.push(`Precept ${p.facts.preceptVersion}`);
    if (p.source === "run") meta.push("learned from a run");

    // Building, running, reading and errors take the latest run's place, so the card keeps its height.
    let body;
    const launch = state.launches.get(p.id);
    if (isActive(launch)) {
      const progress = launch.state === "building" ? { text: "Building…", fraction: null } : launchProgress(launch);
      body = el("span", { class: "card-running" }, el("span", {}, el("span", { class: "dot running" }), progress.text), ui.progress(progress.fraction));
    } else if (p.state === "inspecting") {
      body = el("span", { class: "card-reading" }, ui.spinner(), "Reading project…");
    } else if (p.state === "error") {
      // The whole message can be an MSBuild log; the card has room for its first line only.
      const text = p.error ?? "";
      body = el("span", { class: "card-error", title: text }, `Error: ${text.split(/\r?\n/)[0]}`);
    } else {
      body = latest(p);
    }

    const count = p.testCount == null
      ? el("span", { class: "card-count unknown" }, el("span", { class: "count-number" }, "—"), el("span", { class: "count-label" }, "tests · open to count"))
      : el("span", { class: "card-count" }, el("span", { class: "count-number" }, p.testCount.toLocaleString()), el("span", { class: "count-label" }, p.testCount === 1 ? "test" : "tests"));

    const button = el("button", { type: "button", class: "card", "data-key": `project:${p.id}`, title: p.path,
        onclick: () => navigate("#/projects/" + encodeURIComponent(p.id)) },
        el("span", { class: "card-head" },
          el("span", { class: "card-name" }, name),
          el("span", { class: "card-path" }, shortPath(p.path)),
          meta.length ? el("span", { class: "card-meta" }, meta.join(" · ")) : null),
        el("span", { class: "card-hero" }, count, p.lastRun ? ring(p.lastRun) : null),
        body);
    markNew(button, p.id);

    return el("div", { class: "card-wrap" },
      button,
      el("button", { type: "button", class: "icon-btn more", "data-key": `remove:${p.id}`, title: "Remove from the list",
          "aria-label": `Remove ${name} from the list`, "aria-haspopup": "dialog", onclick: () => confirmRemove(p, name) }, trashIcon()));
  }

  function markNew(button, id) {
    const at = arrived.get(id);
    if (at === undefined) return;
    const elapsed = performance.now() - at;
    if (elapsed >= newCardMs) { arrived.delete(id); return; }
    button.classList.add("new");
    button.style.animationDelay = `-${Math.round(elapsed)}ms`;
    // One render once it is over, so the class does not outlive the animation on a page with nothing new.
    if (!settling.has(id)) {
      settling.add(id);
      setTimeout(() => { settling.delete(id); queueRender(); }, newCardMs - elapsed + 20);
    }
  }

  function renderGrid(host) {
    const nodes = [];
    if (state.note) nodes.push(el("div", { class: "notice" }, state.note));
    for (const problem of state.problems) nodes.push(el("div", { class: "notice bad" }, problem));

    const all = [...state.projects.values()].sort((a, b) => nameOf(a).localeCompare(nameOf(b), undefined, { sensitivity: "base" }));
    if (!all.length) {
      const addButton = el("button", { type: "button", class: "btn primary", "data-key": "empty-add-folder", onclick: () => window.folders.openAdd() }, "+ Add folder");
      nodes.push(el("div", { class: "empty" },
        el("p", {}, "No projects yet. Add a folder that holds your test projects. Projects you run while the dashboard is open also appear here."),
        addButton));
      host.replaceChildren(...nodes);
      return;
    }

    const search = state.search.trim().toLowerCase();
    const shown = search ? all.filter(p => nameOf(p).toLowerCase().includes(search) || p.path.toLowerCase().includes(search)) : all;
    nodes.push(el("div", { class: "group" }, search ? `${shown.length} of ${all.length} projects` : `${all.length} project${all.length === 1 ? "" : "s"}`));
    nodes.push(shown.length
      ? el("div", { class: "cards" }, shown.map(card))
      : el("p", { class: "faint" }, `No project matches "${state.search.trim()}".`));
    host.replaceChildren(...nodes);
  }

  function environmentOf(p) {
    const envs = p.facts?.environments ?? [];
    const chosen = state.environment.get(p.id);
    // A choice the project no longer offers would be refused by the dashboard at run time.
    return chosen !== undefined && envs.includes(chosen) ? chosen : (p.facts?.defaultEnvironment ?? envs[0] ?? "");
  }

  // The left list's rows: suites, or tags. A suite name can span classes, and running it runs them all.
  // A test with two tags is in both tag rows; the empty key is the row of tests with no tag.
  function groupsOf(listing, by) {
    const groups = new Map();
    const add = (key, make, t) => {
      let g = groups.get(key);
      if (!g) groups.set(key, g = make());
      g.tests.push(t);
      return g;
    };
    for (const t of listing?.tests ?? []) {
      if (by === "tag") {
        if (!t.tags?.length) add("", () => ({ key: "", name: "No tag", tag: "", tests: [] }), t);
        for (const tag of t.tags ?? []) add(tag, () => ({ key: tag, name: `@${tag.replace(/^@/, "")}`, tag, tests: [] }), t);
      } else {
        const name = t.suite || t.className || "Tests";
        const g = add(name, () => ({ key: name, name, className: t.className, classNames: [], tests: [] }), t);
        if (t.className && !g.classNames.includes(t.className)) g.classNames.push(t.className);
      }
    }
    const list = [...groups.values()];
    // Tags alphabetically, with the untagged last. Suites and tests in the order discovery found them,
    // which follows the source, unless the reader asked for A–Z.
    if (by === "tag") list.sort((a, b) => (a.tag === "") - (b.tag === "") || byName.compare(a.name, b.name));
    else if (sortAz) list.sort((a, b) => byName.compare(a.name, b.name));
    if (sortAz) for (const g of list) g.tests.sort((a, b) => byName.compare(a.name, b.name));
    return list;
  }

  // Numeric, so "Test 2" comes before "Test 10".
  const byName = new Intl.Collator(undefined, { numeric: true, sensitivity: "base" });
  const sortKey = "precept-dashboard-sort";
  let sortAz = false;
  try { sortAz = localStorage.getItem(sortKey) === "az"; } catch { }

  function setSortAz(on) {
    sortAz = on;
    try { localStorage.setItem(sortKey, on ? "az" : "source"); } catch { }
    queueRender();
  }

  function groupByOf(id) { return state.groupBy.get(id) ?? "suite"; }

  function pickedKeys(id, by) { return state.picked.get(id)?.[by] ?? []; }

  function setPicked(id, by, keys) {
    state.picked.set(id, { ...(state.picked.get(id) ?? {}), [by]: keys });
    queueRender();
  }

  function fileName(path) { return segments(path).pop() ?? path; }

  // The list beside the tests, resized by dragging its edge like the detail panel, and remembered in this browser.
  const sideKey = "precept-dashboard-side";
  const sideMin = 180, sideMax = 480, sideDefault = 300;

  function sideWidth() {
    let w = null;
    try { w = Number(localStorage.getItem(sideKey)); } catch { }
    return Number.isFinite(w) && w >= sideMin ? Math.min(w, sideMax) : sideDefault;
  }

  function applySide(body, w) {
    const clamped = Math.round(Math.min(Math.max(w, sideMin), sideMax));
    body.style.setProperty("--side-w", `${clamped}px`);
    return clamped;
  }

  function saveSide(w) { try { localStorage.setItem(sideKey, String(w)); } catch { } }

  function sideHandle(body, side) {
    const handle = el("div", { class: "pv-side-handle", role: "separator", "aria-orientation": "vertical", "aria-label": "Resize the list", tabindex: "0" });
    handle.addEventListener("pointerdown", e => {
      e.preventDefault();
      handle.setPointerCapture(e.pointerId);
      let last = sideWidth();
      const move = ev => { last = applySide(body, ev.clientX - side.getBoundingClientRect().left); };
      // Capture can end without an up (the window losing focus); lostpointercapture says so every time.
      const up = () => {
        handle.removeEventListener("pointermove", move);
        handle.removeEventListener("lostpointercapture", up);
        saveSide(last);
      };
      handle.addEventListener("pointermove", move);
      handle.addEventListener("lostpointercapture", up);
    });
    handle.addEventListener("keydown", e => {
      const step = e.key === "ArrowRight" ? 16 : e.key === "ArrowLeft" ? -16 : 0;
      if (!step) return;
      e.preventDefault();
      saveSide(applySide(body, sideWidth() + step));
    });
    return handle;
  }

  function progress(label) {
    return el("div", { class: "notice pv-busy" }, label, el("span", { class: "inspecting", role: "progressbar", "aria-label": label }));
  }

  // Built once per visit. The header's filter input and the output panel live through every later
  // render: rebuilding the input would cost the caret, and rebuilding the panel its open state and
  // whatever text the reader was selecting.
  function buildView(host, id) {
    const filter = el("input", { type: "search", class: "pv-filter", placeholder: "Filter tests", "aria-label": "Filter tests",
      autocomplete: "off", "data-key": "filter" });
    filter.value = state.filter;
    filter.addEventListener("input", () => { state.filter = filter.value; queueRender(); });

    const v = {
      id,
      title: el("span", { class: "pv-title" }),
      environment: el("span", { class: "pv-env" }),
      filter,
      refresh: el("button", { type: "button", class: "btn", "data-key": "refresh-project", onclick: () => refresh(id) }, "Refresh"),
      runAll: el("button", { type: "button", class: "btn primary", "data-key": "run-all", onclick: () => runAll(id) }, "Run all"),
      bar: el("div", { class: "pv-runbar", hidden: "" }),
      status: el("div", { class: "pv-status" }),
      first: el("div", { class: "pv-first", hidden: "" }),
      firstLine: el("div", { class: "pv-first-line" }),
      firstClock: el("span", { class: "pv-clock" }),
      suites: el("nav", { class: "pv-suites", "aria-label": "Suites" }),
      tests: el("section", { class: "pv-tests", "aria-label": "Tests" }),
      summary: el("span", { class: "pv-last" }),
      pre: el("pre", { class: "pv-log" }),
      body: null, details: null, headKey: null, panesKey: null, barKey: null, barClock: null, outputGeneration: null, outputShown: 0,
    };
    v.groupButtons = [["suite", "Suites"], ["tag", "Tags"]].map(([by, label]) =>
      el("button", { type: "button", class: "seg-btn", "data-by": by, "data-key": `group-by:${by}`,
        onclick: () => { state.groupBy.set(id, by); queueRender(); } }, label));
    v.sortButton = el("button", { type: "button", class: "seg-btn", "data-key": "sort-az", title: "Sort suites and tests by name",
      onclick: () => setSortAz(!sortAz) }, "A–Z");
    v.side = el("div", { class: "pv-side" },
      el("div", { class: "pv-side-bar" },
        el("div", { class: "seg", role: "group", "aria-label": "Group tests by" }, v.groupButtons),
        el("div", { class: "seg" }, v.sortButton)),
      v.suites);
    v.body = el("div", { class: "pv-body" }, v.side, v.tests);
    v.side.append(sideHandle(v.body, v.side));
    applySide(v.body, sideWidth());
    // The panel outlives the view: it is moved into each new one rather than rebuilt, like its state.
    if (window.detail) v.body.append(window.detail.element);
    v.details = el("details", { class: "pv-output drawer" }, el("summary", {}, el("span", { class: "pv-output-label" }, "Output"), v.summary), v.pre);
    // One step, not a build step and a listing step: the SDK localizes its output, so the page cannot
    // tell from it where one ends and the other begins.
    v.first.append(el("div", { class: "pv-first-box" },
      el("div", { class: "pv-first-title" }, "Building and listing tests…"),
      labelled(ui.progress(null), "Building and listing tests"),
      el("div", { class: "pv-first-meta" }, v.firstClock, " · ",
        el("button", { type: "button", class: "link-btn", "data-key": "first-show-output", onclick: () => showOutput(v) }, "Show output")),
      v.firstLine));
    // A closed panel has no height to keep scrolled, so it opens at the top of the log; the end is what
    // the summary line promised.
    v.details.addEventListener("toggle", () => { if (v.details.open) v.pre.scrollTop = v.pre.scrollHeight; });

    host.replaceChildren(el("div", { class: "project-view" },
      el("header", { class: "pv-head" },
        el("button", { type: "button", class: "back", "data-key": "back", onclick: () => navigate("#/projects") }, "← Projects"),
        v.title,
        el("div", { class: "pv-actions" }, v.environment, filter, v.refresh, v.runAll)),
      v.bar,
      v.status,
      v.first,
      v.body,
      v.details));

    const listing = state.listings.get(id);
    if (listing && needsOutput(listing)) v.details.open = true;
    return v;
  }

  function renderHead(v, p) {
    const listing = state.listings.get(p.id);
    const envs = p.facts?.environments ?? [];
    const chosen = environmentOf(p);
    const count = listing?.tests.length ?? p.testCount;
    const active = isActive(state.launches.get(p.id));
    const listingNow = state.busy.has(p.id) || refreshing.has(p.id);
    const key = JSON.stringify([nameOf(p), p.facts?.preceptVersion ?? listing?.preceptVersion, envs, p.facts?.defaultEnvironment, chosen, count, listingNow, !!p.facts, active, canRun(p), pending.get(p.id)?.key ?? null]);
    if (key === v.headKey) return;
    v.headKey = key;

    v.title.replaceChildren(
      el("h2", { class: "project-title", title: p.path }, nameOf(p)),
      el("span", { class: "chip" }, `Precept ${p.facts?.preceptVersion ?? listing?.preceptVersion ?? "?"}`));

    if (envs.length) {
      const select = el("select", { "aria-label": "Environment", "data-key": "environment" },
        envs.map(env => el("option", { value: env }, env === p.facts.defaultEnvironment ? `${env} (default)` : env)));
      select.value = chosen;
      select.addEventListener("change", () => { state.environment.set(p.id, select.value); queueRender(); });
      v.environment.replaceChildren(select);
    } else {
      v.environment.replaceChildren();
    }

    // The dashboard skips a listing while the project's tests run, and a project it could not inspect
    // cannot be built. Out of busy first, so the reason it is disabled is decided afresh each time.
    ui.busy(v.refresh, false);
    v.refresh.disabled = !p.facts || active;
    ui.busy(v.refresh, listingNow);
    // Stop lives in the run bar while a launch is active, so this button only ever starts one.
    ui.busy(v.runAll, false);
    v.runAll.textContent = count != null ? `▶ Run all ${count}` : "▶ Run all";
    v.runAll.disabled = !canRun(p);
    pressed(p.id, v.runAll);
  }

  function refresh(id) {
    refreshing.add(id);
    if (view?.id === id) ui.busy(view.refresh, true);
    send({ kind: "refreshProject", id });
    // The dashboard answers a refresh it skips with nothing, so the click's own busy look cannot wait on it.
    setTimeout(() => { if (refreshing.delete(id)) queueRender(); }, 3000);
    queueRender();
  }

  function showOutput(v) {
    v.details.open = true;
    v.pre.scrollTop = v.pre.scrollHeight;
    v.details.scrollIntoView({ block: "nearest" });
  }

  // The dashboard refuses a run while the project is listed, not ready, or already running.
  function canRun(p) {
    return p.state === "ready" && !!p.facts && !state.busy.has(p.id) && !isActive(state.launches.get(p.id)) && !pending.has(p.id);
  }

  // The button this page pressed to start a run it has not heard back about yet shows busy until it does.
  function pressed(id, button) {
    if (pending.get(id)?.key === button.dataset.key) ui.busy(button, true);
    return button;
  }

  function run(id, command, asked, key) {
    const p = state.projects.get(id);
    if (!p || !canRun(p)) return;
    // Only the reader's own pick is sent: environmentOf falls back to the first environment for the
    // select's sake, and null lets the run resolve its environment the way a terminal run would.
    const picked = state.environment.get(id);
    const environment = picked !== undefined && picked === environmentOf(p) && picked !== p.facts.defaultEnvironment ? picked : null;
    state.refused.delete(id);
    pending.set(id, { ...asked, key });
    lastAsked = id;
    pendingToast = id;
    send({ kind: "run", id, environment, ...command });
    changed(id);
    queueRender();
  }

  function runAll(id) {
    const count = state.listings.get(id)?.tests.length ?? state.projects.get(id)?.testCount;
    run(id, { scope: "all" }, { scope: "All tests", total: count ?? null }, "run-all");
  }

  // Several rows run every test in any of them. Suites run by class and tags by tag, not by the listed
  // ids, so a test added since the listing runs too.
  function runGroups(id, by, groups, key) {
    const total = new Set(groups.flatMap(g => g.tests.map(t => t.id))).size;
    const command = by === "tag"
      ? { scope: "tag", tags: groups.map(g => g.tag) }
      : { scope: "suite", classNames: [...new Set(groups.flatMap(g => g.classNames))] };
    run(id, command, { scope: groupsLabel(by, groups), total }, key);
  }

  // A tag's share of one suite: the suite's classes, but only the tests carrying the tag.
  function runTagInSuite(id, tagGroup, suite, key) {
    const total = tagGroup.tests.filter(t => (t.suite || t.className || "Tests") === suite.name).length;
    run(id, { scope: "tag", tags: [tagGroup.tag], classNames: suite.classNames }, { scope: `${tagGroup.name} · ${suite.name}`, total }, key);
  }

  // The words the dashboard puts on the launch, so the run bar does not change its mind when it hears back.
  function groupsLabel(by, groups) {
    if (groups.length === 1) return groups[0].name;
    if (by === "tag") return groups.length <= 3 ? groups.map(g => g.name).join(", ") : `${groups.length} tags`;
    return `${groups.length} suites`;
  }

  function runTest(id, test, key = `run-test:${test.id}`) { run(id, { scope: "tests", testIds: [test.id] }, { scope: test.name, total: 1 }, key); }

  function testOf(projectId, testId) { return state.listings.get(projectId)?.tests.find(t => t.id === testId) ?? null; }

  function groupRunButton(p, by, groups, props, label) {
    const attributes = { type: "button", class: "btn ghost pv-run", onclick: () => runGroups(p.id, by, groups, props["data-key"]), ...props };
    if (!canRun(p) || (by === "suite" && !groups.some(g => g.classNames.length))) attributes.disabled = "";
    return pressed(p.id, el("button", attributes, label));
  }

  function renderStatus(v, p) {
    const listing = state.listings.get(p.id);
    const nodes = [];
    if (p.state === "error") {
      const text = p.error ?? "";
      nodes.push(el("div", { class: "notice bad", title: text }, `Error: ${text.split(/\r?\n/)[0]}`));
    } else if (p.state === "inspecting") {
      nodes.push(progress("Inspecting the project…"));
    }
    // The first listing has the first-open screen to itself; a later one runs over the list it replaces.
    if (state.busy.has(p.id) && listing) nodes.push(progress("Building and listing…"));
    if (listing?.note) nodes.push(el("div", { class: listing.fromLastGoodBuild ? "notice warn" : "notice" }, listing.note));
    const refused = state.refused.get(p.id);
    if (refused) nodes.push(el("div", { class: "notice bad" }, `The run was not started. ${refused}`));
    const launch = state.launches.get(p.id);
    if (launch && !launch.runId && unlinked.has(launch.id)) {
      nodes.push(el("div", { class: "notice" },
        "Live status is unavailable. The run may use an older Precept, or have ", el("code", {}, "Dashboard:Enabled"),
        " set to false. Output shows everything."));
    }
    v.status.replaceChildren(...nodes);
  }

  function labelled(node, label) { node.setAttribute("aria-label", label); return node; }

  // A duration that is over: "4.2 s", "38 s", "2 min 05 s".
  function duration(ms) {
    const s = Math.max(0, ms) / 1000;
    if (s < 10) return `${s.toFixed(1)} s`;
    if (s < 60) return `${Math.round(s)} s`;
    const m = Math.floor(s / 60);
    return m < 60 ? `${m} min ${String(Math.floor(s % 60)).padStart(2, "0")} s` : `${Math.floor(m / 60)} h ${String(m % 60).padStart(2, "0")} min`;
  }

  // A clock that is still going, in whole seconds so it ticks rather than flickers: "0:07", "12:40".
  function clock(ms) {
    const s = Math.floor(Math.max(0, ms) / 1000);
    const m = Math.floor(s / 60);
    const rest = `${String(s % 60).padStart(2, "0")}`;
    return m < 60 ? `${m}:${rest}` : `${Math.floor(m / 60)}:${String(m % 60).padStart(2, "0")}:${rest}`;
  }

  // The run's own time when it said it finished; else from the launch to when this page saw it end,
  // which a launch replayed after a reconnect does not have.
  function runTime(launch, bar, run) {
    if (run?.summary?.endTime && run.view?.startTime) return Date.parse(run.summary.endTime) - Date.parse(run.view.startTime);
    if (bar?.endedAt) return bar.endedAt - Date.parse(launch.startedAt);
    return null;
  }

  function countParts(c) {
    const parts = [];
    if (c.passed) parts.push(el("span", { class: "passed-text" }, `${c.passed} passed`));
    if (c.failed) parts.push(el("span", { class: "failed-text" }, `${c.failed} failed`));
    if (c.skipped) parts.push(el("span", { class: "skipped-text" }, `${c.skipped} skipped`));
    return parts;
  }

  // Its own key, apart from the panes': the bar changes with the launch and the counts, and the clock
  // ticks without a render at all, so neither a log line nor a second going by rebuilds it.
  function renderRunBar(v, p) {
    const launch = state.launches.get(p.id);
    const stored = runBar.get(p.id);
    const bar = launch && stored?.launchId === launch.id ? stored : null;
    const run = linkedRun(launch);
    const c = run ? counts(run) : null;
    const key = launch ? JSON.stringify([launch.id, launch.state, launch.runId ?? null, launch.reason ?? null, launch.exitCode ?? null,
      bar?.scope ?? null, bar?.total ?? null, bar?.dismissed ?? false, bar?.endedAt ?? null, unlinked.has(launch.id), stopping.has(launch.id),
      c && [c.passed, c.failed, c.skipped, c.running], run?.view?.testCount ?? null, run?.summary?.endTime ?? null]) : null;
    if (key === v.barKey) return;
    v.barKey = key;
    v.barClock = null;
    if (!launch || bar?.dismissed) {
      v.bar.hidden = true;
      v.bar.replaceChildren();
      return;
    }

    const scope = el("span", { class: "rb-scope" }, scopeOf(bar, launch));
    const openRun = () => el("button", { type: "button", class: "btn ghost", "data-key": "bar-open-run", onclick: () => openLiveRun(launch.runId) }, "Open live run →");
    const close = () => el("button", { type: "button", class: "icon-btn keep-online", "data-key": "bar-close", "aria-label": "Close the run bar",
      onclick: () => {
        runBar.set(p.id, { ...(bar ?? { launchId: launch.id, scope: null, total: null, endedAt: null }), dismissed: true });
        queueRender();
      } }, "✕");
    let tone = "active";
    const nodes = [];

    if (isActive(launch)) {
      const stopButton = el("button", { type: "button", class: "btn ghost", "data-key": "bar-stop", onclick: () => { ui.busy(stopButton, true); stop(p.id, launch); } }, "■ Stop");
      if (stopping.has(launch.id)) ui.busy(stopButton, true);
      v.barClock = el("span", { class: "rb-clock", title: "Elapsed" });
      let phase, fraction = null;
      if (launch.state === "building") phase = "Building…";
      else if (!run) phase = unlinked.has(launch.id) ? "Running" : "Starting…";
      else ({ text: phase, fraction } = launchProgress(launch));
      nodes.push(el("span", { class: "dot running" }), scope, el("span", { class: "rb-phase" }, phase), labelled(ui.progress(fraction), "Run progress"));
      if (c) nodes.push(el("span", { class: "rb-counts" }, countParts(c)));
      nodes.push(v.barClock, el("span", { class: "rb-actions" }, stopButton, run ? openRun() : null));
    } else if (launch.state === "finished") {
      const failedExit = !run && !!launch.exitCode;
      // A test the run never finished is not a pass: the process that ran it is gone.
      tone = c?.failed || failedExit ? "failed" : c?.running ? "stopped" : c?.skipped ? "skipped" : c?.passed ? "passed" : "neutral";
      const summary = [el("span", { class: "rb-verdict" }, "Finished")];
      if (c) for (const part of countParts(c)) summary.push(" · ", part);
      if (c?.running) summary.push(" · ", el("span", { class: "faint" }, `${c.running} stopped`));
      if (failedExit) summary.push(" · ", el("span", { class: "failed-text" }, `exit code ${launch.exitCode}`));
      const took = runTime(launch, bar, run);
      if (took != null) summary.push(" · ", el("span", { class: "rb-time" }, duration(took)));
      nodes.push(el("span", { class: `dot ${tone === "neutral" ? "idle" : tone}` }), scope, el("span", { class: "rb-summary" }, summary),
        el("span", { class: "rb-actions" }, launch.runId ? openRun() : null, close()));
    } else if (launch.state === "failed") {
      tone = "failed";
      nodes.push(el("span", { class: "dot failed" }), scope, el("span", { class: "rb-reason" }, launch.reason ?? "The run could not be started."),
        el("span", { class: "rb-actions" },
          el("button", { type: "button", class: "btn ghost keep-online", "data-key": "bar-show-output", onclick: () => showOutput(v) }, "Show output"),
          close()));
    } else {
      tone = "neutral";
      nodes.push(el("span", { class: "dot stopped" }), scope, el("span", { class: "rb-phase" }, "Stopped"),
        el("span", { class: "rb-actions" }, close()));
    }

    v.bar.className = `pv-runbar ${tone}`;
    v.bar.replaceChildren(...nodes);
    v.bar.hidden = false;
    tick(v);
  }

  // Once a second, only the clocks' text: nothing else about the view changes with time.
  function tick(v) {
    const launch = state.launches.get(v.id);
    if (v.barClock && launch) v.barClock.textContent = clock(Date.now() - Date.parse(launch.startedAt));
    if (!v.first.hidden) v.firstClock.textContent = clock(Date.now() - (busySince.get(v.id) ?? Date.now()));
  }

  function renderPanes(v, p) {
    const listing = state.listings.get(p.id);
    const filter = state.filter.trim().toLowerCase();
    const launch = state.launches.get(p.id);
    const key = JSON.stringify([changes.get(p.id) ?? 0, filter, groupByOf(p.id), sortAz, state.picked.get(p.id) ?? null, canRun(p),
      runSignature(p.id), window.detail?.selectedFor(p.id) ?? null]);
    if (key === v.panesKey) return;
    v.panesKey = key;
    renderStatus(v, p);
    // From the moment this page asked, not from the dashboard's busy reply: the gap would read "Not listed yet."
    // The dashboard lists nothing while the project's tests run, so then there is no reply to wait for.
    const first = !listing && (state.busy.has(p.id) || (requested === p.id && !answered.has(p.id) && !isActive(launch)));
    v.first.hidden = !first;
    v.body.hidden = first;

    const by = groupByOf(p.id);
    for (const b of v.groupButtons) b.setAttribute("aria-pressed", b.dataset.by === by ? "true" : "false");
    v.suites.setAttribute("aria-label", by === "tag" ? "Tags" : "Suites");
    v.sortButton.setAttribute("aria-pressed", sortAz ? "true" : "false");
    const all = groupsOf(listing, by);
    const groups = filter
      ? all.map(g => ({ ...g, tests: g.tests.filter(t => t.name.toLowerCase().includes(filter)) })).filter(g => g.tests.length)
      : all;
    const keys = pickedKeys(p.id, by);
    let selected = groups.filter(g => keys.includes(g.key));
    if (!selected.length && groups.length) selected = [groups[0]];
    const pick = key => { v.sub = null; setPicked(p.id, by, [key]); };
    const toggle = key => {
      v.sub = null;
      const now = selected.map(g => g.key);
      setPicked(p.id, by, now.includes(key) ? now.filter(k => k !== key) : [...now, key]);
    };

    // A row's status and its run are its whole group's, whatever the filter hides.
    const groupStatus = new Map(all.map(g => [g.key, worst(g.tests.map(t => statusOf(p.id, t.id)))]));
    const complete = new Map(all.map(g => [g.key, g]));
    const noun = by === "tag" ? "tag" : "suite";

    if (by === "tag" && listing?.namesOnly) {
      v.suites.replaceChildren(el("p", { class: "faint small pv-side-note" }, "Update Precept to see tags."));
    } else {
      v.suites.replaceChildren(...groups.flatMap(g => {
        const on = selected.includes(g);
        const props = { type: "button", class: "pv-suite" + (on ? " selected" : ""), "aria-pressed": on ? "true" : "false",
          "data-key": `group:${by}:${g.key}`, onclick: () => pick(g.key) };
        if (g.className && g.className !== g.name) props.title = g.className;
        const box = el("input", { type: "checkbox", class: "pv-check", "aria-label": `Select ${g.name}`, "data-key": `check:${by}:${g.key}` });
        box.checked = on;
        box.addEventListener("change", () => toggle(g.key));
        const row = el("div", { class: "pv-suite-row" }, box,
          el("button", props, dot(groupStatus.get(g.key)), el("span", { class: "pv-suite-name" }, g.name),
            el("span", { class: "n" }, String(g.tests.length))),
          groupRunButton(p, by, [complete.get(g.key)], { "data-key": `run-group:${by}:${g.key}`, "aria-label": `Run ${g.name}` }, "▶"));
        // A selected tag lists its suites beneath it: a click finds that suite among the tests on the right.
        if (by !== "tag" || !on) return [row];
        return [row, el("div", { class: "pv-children", role: "group", "aria-label": `Suites with ${g.name}` }, groupsOf({ tests: g.tests }, "suite").map(sg => {
          const sub = JSON.stringify([g.key, sg.name]);
          const props = { type: "button", class: "pv-suite" + (v.sub === sub ? " selected" : ""), "data-key": `sub:${g.key}:${sg.name}`,
            "data-sub": sub, onclick: () => showSub(v, sub) };
          if (v.sub === sub) props["aria-current"] = "true";
          if (sg.className && sg.className !== sg.name) props.title = sg.className;
          const runProps = { type: "button", class: "btn ghost pv-run", "data-key": `run-sub:${g.key}:${sg.name}`, "aria-label": `Run ${g.name} in ${sg.name}`,
            onclick: () => runTagInSuite(p.id, complete.get(g.key), sg, `run-sub:${g.key}:${sg.name}`) };
          if (!canRun(p) || !sg.classNames.length) runProps.disabled = "";
          return el("div", { class: "pv-suite-row pv-child" },
            el("button", props, dot(worst(sg.tests.map(t => statusOf(p.id, t.id)))), el("span", { class: "pv-suite-name" }, sg.name),
              el("span", { class: "n" }, String(sg.tests.length))),
            pressed(p.id, el("button", runProps, "▶")));
        }))];
      }));
    }

    if (!listing) {
      v.tests.replaceChildren(el("p", { class: "faint" }, state.busy.has(p.id) || !p.facts ? "" : "Not listed yet."));
      return;
    }
    if (!all.length) {
      v.tests.replaceChildren(el("p", { class: "faint" }, "No tests found."));
      return;
    }
    if (!selected.length) {
      v.tests.replaceChildren(el("p", { class: "faint" }, `No test matches "${state.filter.trim()}".`));
      return;
    }

    // Narrow screens show this instead of the list beside it; the stylesheet decides which one is visible.
    const select = el("select", { class: "pv-suite-select", "aria-label": by === "tag" ? "Tag" : "Suite", "data-key": "suite-select" },
      groups.map(g => el("option", { value: g.key }, `${g.name} (${g.tests.length})`)));
    select.value = selected[0].key;
    select.addEventListener("change", () => pick(select.value));

    const blocks = [];
    if (selected.length > 1) {
      const whole = selected.map(g => complete.get(g.key));
      const total = new Set(whole.flatMap(g => g.tests.map(t => t.id))).size;
      blocks.push(el("div", { class: "pv-selection" },
        el("span", { class: "pv-selection-text" }, `${selected.length} ${noun}s · ${total} test${total === 1 ? "" : "s"}`),
        el("button", { type: "button", class: "link-btn", "data-key": "clear-selection", onclick: () => pick(selected[0].key) }, "Clear"),
        groupRunButton(p, by, whole, { class: "btn primary", "data-key": "run-selection" }, `▶ Run ${selected.length} ${noun}s`)));
    }
    for (const g of selected) {
      blocks.push(el("div", { class: "pv-suite-head" },
        el("h3", {}, g.name),
        g.className && g.className !== g.name ? el("span", { class: "faint pv-class" }, g.className) : null,
        groupRunButton(p, by, [complete.get(g.key)], { "data-key": `run-group-head:${by}:${g.key}` }, `▶ Run ${noun}`)));
      if (by !== "tag") {
        blocks.push(el("ol", { class: "list" }, g.tests.map(t => testRow(p, t))));
        continue;
      }
      // Under a tag, by suite, in the order the list beside shows them.
      for (const sg of groupsOf({ tests: g.tests }, "suite")) {
        const sub = JSON.stringify([g.key, sg.name]);
        blocks.push(el("section", { class: "pv-sub" + (v.sub === sub ? " focused" : ""), "data-sub": sub },
          el("div", { class: "pv-sub-head" }, sg.name, el("span", { class: "n" }, String(sg.tests.length))),
          el("ol", { class: "list" }, sg.tests.map(t => testRow(p, t)))));
      }
    }
    v.tests.replaceChildren(select, ...blocks);
  }

  // Marks the suite on both sides, so it can still be told apart when it is too near the end to scroll to the top.
  // Kept on the view rather than only in the DOM, because a run's progress re-renders both lists.
  function showSub(v, key) {
    v.sub = key;
    for (const b of v.suites.querySelectorAll(".pv-child .pv-suite")) {
      const on = b.dataset.sub === key;
      b.classList.toggle("selected", on);
      if (on) b.setAttribute("aria-current", "true"); else b.removeAttribute("aria-current");
    }
    const reduce = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    for (const section of v.tests.querySelectorAll(".pv-sub")) {
      const on = section.dataset.sub === key;
      section.classList.toggle("focused", on);
      section.classList.remove("flash");
      if (!on) continue;
      void section.offsetWidth; // restarts the flash when the same suite is picked twice
      section.classList.add("flash");
      section.scrollIntoView({ block: "start", behavior: reduce ? "auto" : "smooth" });
    }
  }

  function testRow(p, t) {
    const facts = [];
    for (const tag of t.tags ?? []) facts.push(el("span", { class: "tag" }, tag));
    if (t.maxAttempts > 1) facts.push(el("span", { class: "tag" }, `retries ${t.maxAttempts - 1}`));
    const where = t.file ? el("span", { class: "pv-where", title: t.file }, t.line != null ? `${fileName(t.file)}:${t.line}` : fileName(t.file)) : null;
    const status = statusOf(p.id, t.id);
    const found = latestRun(p.id, t.id);
    const ran = found?.t;
    const outcome = [];
    if (status === "stopped") outcome.push(el("span", { class: "faint" }, "stopped"));
    else if (ran?.state === "finished") outcome.push(el("span", { class: "faint" }, `${ran.durationMs} ms`));
    if (ran) {
      outcome.push(el("a", { href: "#/live", class: "pv-log-link", "data-key": `log:${t.id}`,
        onclick: () => { live.selectedSession = found.runId; live.selectedTest = t.id; live.selectedBrowser = null; } }, "Log →"));
    }
    const props = { type: "button", class: "btn ghost pv-run", "data-key": `run-test:${t.id}`, "aria-label": `Run ${t.name}`, onclick: () => runTest(p.id, t) };
    if (!canRun(p)) props.disabled = "";
    const selected = window.detail?.selectedFor(p.id) === t.id;
    const rowProps = { class: "pv-row" + (selected ? " selected" : ""), tabindex: "0", "data-key": `row:${t.id}` };
    // aria-current, not aria-selected: a plain list item has no selection state to report.
    if (selected) rowProps["aria-current"] = "true";
    const row = el("li", rowProps,
      dot(status),
      el("span", { class: "pv-main" }, el("span", { class: "pv-name" }, t.name), facts, where),
      el("span", { class: "pv-ran" }, outcome),
      pressed(p.id, el("button", props, "▶")));
    row.addEventListener("click", e => { if (!e.target.closest("button, a")) onRowSelect(p.id, t.id); });
    row.addEventListener("keydown", e => {
      if (e.target !== row) return;
      if (e.key === "Enter") { e.preventDefault(); onRowSelect(p.id, t.id); return; }
      if (e.key !== "ArrowDown" && e.key !== "ArrowUp") return;
      e.preventDefault();
      const next = e.key === "ArrowDown" ? row.nextElementSibling : row.previousElementSibling;
      if (!next) return;
      next.focus();
      // The panel follows the keyboard once it is open; with it closed, the arrows only move focus.
      if (window.detail?.selectedFor(p.id) != null) onRowSelect(p.id, next.dataset.key.slice("row:".length));
    });
    return row;
  }

  // Appended rather than rewritten, like the live log, so a growing build log keeps its scroll and selection.
  function renderOutput(v, id) {
    const lines = state.output.get(id) ?? [];
    const generation = outputGeneration.get(id);
    const pre = v.pre;
    const atBottom = pre.scrollTop + pre.clientHeight >= pre.scrollHeight - 4;
    if (generation !== v.outputGeneration || v.outputShown === 0 || lines.length < v.outputShown) {
      pre.textContent = lines.length ? lines.join("\n") : "No output yet.";
    } else if (lines.length > v.outputShown) {
      pre.append(document.createTextNode("\n" + lines.slice(v.outputShown).join("\n")));
    }
    v.outputGeneration = generation;
    v.outputShown = lines.length;
    v.summary.textContent = lines.length ? lines[lines.length - 1] : "No output yet";
    v.firstLine.textContent = lines.length ? lines[lines.length - 1] : "";
    if (atBottom) pre.scrollTop = pre.scrollHeight;

    if (openOutput.delete(id)) v.details.open = true;
  }

  function renderProject(host, id) {
    const p = state.projects.get(id);
    if (!p) {
      // The catalog is on its way again after a reconnect: keep what the reader has until it arrives.
      if (!replayed && view?.id === id && host.contains(view.details)) return;
      view = null;
      host.replaceChildren(
        el("button", { type: "button", class: "back", "data-key": "back", onclick: () => navigate("#/projects") }, "← Projects"),
        el("p", { class: "faint" }, replayed ? "This project is not in the list." : "Loading…"));
      return;
    }
    if (view?.id !== id || !host.contains(view.details)) view = buildView(host, id);

    // Sent once per visit, and again once the project can be built: the dashboard ignores it before then.
    if (requested !== id && p.facts && socket?.readyState === WebSocket.OPEN) {
      send({ kind: "openProject", id });
      requested = id;
      if (!state.listings.has(id) && !state.busy.has(id)) busySince.set(id, Date.now());
      changed(id);
    }

    renderHead(view, p);
    renderRunBar(view, p);
    renderPanes(view, p);
    renderOutput(view, id);
    tick(view);
    window.detail?.render();
  }

  function render() {
    const host = document.getElementById("projects");
    const { projectId } = route();
    // The toolbar is static markup rather than rebuilt here, so typing in it never loses focus or the caret.
    document.getElementById("projects-toolbar").hidden = projectId !== undefined;
    document.getElementById("view-projects").classList.toggle("project-mode", projectId !== undefined);
    const manage = document.getElementById("manage-folders");
    const label = `Manage folders · ${state.folderViews.length}`;
    if (manage.textContent !== label) manage.textContent = label;
    if (projectId !== undefined) {
      renderProject(host, projectId);
    } else {
      view = null;
      requested = null;
      window.detail?.render();
      renderGrid(host);
    }
  }

  document.getElementById("project-search").addEventListener("input", e => {
    state.search = e.target.value;
    queueRender();
  });

  document.getElementById("manage-folders").addEventListener("click", () => window.folders.openManage());
  document.getElementById("open-add-folder").addEventListener("click", () => window.folders.openAdd());

  // "2 h ago" has to move on while the page sits open.
  setInterval(() => { if (route().tab === "projects") queueRender(); }, 60000);
  setInterval(() => { if (view && route().projectId === view.id) tick(view); }, 1000);

  // "/" is the filter's shortcut, as in most lists on the web; typed into a field, it is only a slash.
  document.addEventListener("keydown", e => {
    if (e.key !== "/" || e.ctrlKey || e.metaKey || e.altKey || e.defaultPrevented) return;
    if (!view || route().projectId !== view.id || !view.filter.isConnected) return;
    const active = document.activeElement;
    if (active?.closest("input, textarea, select, [contenteditable=''], [contenteditable='true']")) return;
    if (document.querySelector(".dialog-backdrop")) return;
    e.preventDefault();
    view.filter.focus();
    view.filter.select();
  });

  // Read-only views for the detail panel, which shows one test of the open project.
  window.projects = {
    onMessage, render, reset, launches: state.launches, statusOf, latestRun, ago, linkedRun, testOf,
    pathOf: id => state.projects.get(id)?.path ?? null,
    canRun: id => { const p = state.projects.get(id); return !!p && canRun(p); },
    isPending: (id, key) => pending.get(id)?.key === key,
    runTest: (id, testId, key) => { const t = testOf(id, testId); if (t) runTest(id, t, key); },
  };
})(state);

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
    selectedSuite: new Map(), environment: new Map(), filter: "",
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
  // How many tests a launch was asked to run, by launch id. A launch message does not say, so the count
  // is remembered from the click (pending, per project) and matched to the launch the click started.
  // Kept across reconnects: the replay brings the launch back, not what it was asked to run.
  const selections = new Map();
  const pending = new Map();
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
    if (socket?.readyState === WebSocket.OPEN) socket.send(JSON.stringify(command));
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
        pending.delete(m.id);
        changed(m.id);
        break;
    }
  }

  function onTests(m) {
    // Only a listing that a build just produced opens the output by itself; one replayed after a
    // reconnect would reopen a panel the reader had closed.
    const fromBuild = state.busy.has(m.id);
    if (m.busy) {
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
      // A new launch: the previous one's statuses and refusal give way to it.
      state.refused.delete(m.id);
      if (previous) selections.delete(previous.id);
      if (pending.has(m.id)) {
        selections.set(launch.id, pending.get(m.id));
        pending.delete(m.id);
      }
    }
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

  function liveTest(projectId, testId) { return linkedRun(state.launches.get(projectId))?.tests.get(testId); }

  function statusOf(projectId, testId) {
    const launch = state.launches.get(projectId);
    const t = linkedRun(launch)?.tests.get(testId);
    if (!t) return "idle";
    // A process that is gone runs nothing, whatever the run last said about the test.
    if (t.state === "running") return isActive(launch) ? "running" : "stopped";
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

  // What the panes show of the linked run, and nothing else: a log line changes none of it, and a
  // rebuild on every one would take the buttons away from under the reader's click for the whole run.
  function runSignature(launch) {
    const run = linkedRun(launch);
    if (!run) return null;
    let signature = "";
    for (const t of run.tests.values()) signature += `${t.id}|${t.state}|${t.outcome}|${t.durationMs}\n`;
    return signature;
  }

  // "Running n / m": n finished in the linked run, m the tests the launch was asked to run.
  function launchProgress(launch) {
    const run = linkedRun(launch);
    let finished = 0;
    for (const t of run?.tests.values() ?? []) if (t.state === "finished") finished++;
    const selected = selections.get(launch.id) ?? run?.view?.testCount;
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

  function lastRun(p) {
    const r = p.lastRun;
    if (!r) return el("span", { class: "card-run faint" }, "Not run yet");
    const passed = el("span", { class: "run-bar-passed" });
    const failed = el("span", { class: "run-bar-failed" });
    const total = r.passed + r.failed + r.skipped;
    // Through the style object: the policy allows no style attributes, and what is left is the skipped share.
    if (total > 0) {
      passed.style.width = `${(r.passed / total) * 100}%`;
      failed.style.width = `${(r.failed / total) * 100}%`;
    }
    const parts = [el("span", { class: "passed-text" }, `${r.passed} passed`), " · ", el("span", { class: "failed-text" }, `${r.failed} failed`)];
    if (r.skipped > 0) parts.push(" · ", el("span", { class: "skipped-text" }, `${r.skipped} skipped`));
    parts.push(" · ", el("span", { class: "faint" }, ago(r.at)));
    return el("span", { class: "card-last" }, el("span", { class: "run-bar", "aria-hidden": "true" }, passed, failed),
      el("span", { class: "card-run" }, parts));
  }

  function card(p) {
    const name = nameOf(p);
    const chips = [el("span", { class: "chip" }, `Precept ${p.facts?.preceptVersion ?? "?"}`)];
    if (p.facts?.defaultEnvironment) chips.push(el("span", { class: "chip env" }, p.facts.defaultEnvironment));

    let status = null;
    if (p.state === "inspecting") {
      status = el("span", { class: "card-reading" }, ui.spinner(), "Reading project…");
    } else if (p.state === "error") {
      // The whole message can be an MSBuild log; the card has room for its first line only.
      const text = p.error ?? "";
      status = el("span", { class: "card-error", title: text }, `Error: ${text.split(/\r?\n/)[0]}`);
    }

    const launch = state.launches.get(p.id);
    let running = null;
    if (isActive(launch)) {
      const progress = launch.state === "building" ? { text: "Building…", fraction: null } : launchProgress(launch);
      running = el("span", { class: "card-running" }, el("span", {}, el("span", { class: "dot running" }), progress.text), ui.progress(progress.fraction));
    }

    const button = el("button", { type: "button", class: "card", "data-key": `project:${p.id}`, title: p.path,
        onclick: () => navigate("#/projects/" + encodeURIComponent(p.id)) },
        el("span", { class: "card-name" }, name),
        el("span", { class: "card-path" }, shortPath(p.path)),
        el("span", { class: "chips" }, chips),
        lastRun(p),
        running,
        status,
        p.source === "run" ? el("span", { class: "card-note faint" }, "learned from a run") : null);
    markNew(button, p.id);

    return el("div", { class: "card-wrap" },
      button,
      el("button", { type: "button", class: "icon-btn more", "data-key": `remove:${p.id}`, title: "Remove from the list",
          "aria-label": `Remove ${name} from the list`, onclick: () => send({ kind: "removeProject", id: p.id }) }, "⋯"));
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

  function suitesOf(listing) {
    const suites = new Map();
    for (const t of listing?.tests ?? []) {
      const name = t.suite || t.className || "Tests";
      let suite = suites.get(name);
      if (!suite) suites.set(name, suite = { name, className: t.className, classNames: [], tests: [] });
      // A suite name can span classes; a run names one class.
      if (t.className && !suite.classNames.includes(t.className)) suite.classNames.push(t.className);
      suite.tests.push(t);
    }
    return [...suites.values()];
  }

  function fileName(path) { return segments(path).pop() ?? path; }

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
      refresh: el("button", { type: "button", class: "btn", "data-key": "refresh-project", onclick: () => send({ kind: "refreshProject", id }) }, "Refresh"),
      runAll: el("button", { type: "button", class: "btn primary", "data-key": "run-all",
        onclick: () => isActive(state.launches.get(id)) ? send({ kind: "stop", id }) : runAll(id) }, "Run all"),
      status: el("div", { class: "pv-status" }),
      suites: el("nav", { class: "pv-suites", "aria-label": "Suites" }),
      tests: el("section", { class: "pv-tests", "aria-label": "Tests" }),
      summary: el("span", { class: "pv-last" }),
      pre: el("pre", { class: "pv-log" }),
      details: null, headKey: null, panesKey: null, outputGeneration: null, outputShown: 0,
    };
    v.details = el("details", { class: "pv-output" }, el("summary", {}, el("span", { class: "pv-output-label" }, "Output"), v.summary), v.pre);
    // A closed panel has no height to keep scrolled, so it opens at the top of the log; the end is what
    // the summary line promised.
    v.details.addEventListener("toggle", () => { if (v.details.open) v.pre.scrollTop = v.pre.scrollHeight; });

    host.replaceChildren(el("div", { class: "project-view" },
      el("header", { class: "pv-head" },
        el("button", { type: "button", class: "back", "data-key": "back", onclick: () => navigate("#/projects") }, "← Projects"),
        v.title,
        el("div", { class: "pv-actions" }, v.environment, filter, v.refresh, v.runAll)),
      v.status,
      el("div", { class: "pv-body" }, v.suites, v.tests),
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
    const key = JSON.stringify([nameOf(p), p.facts?.preceptVersion ?? listing?.preceptVersion, envs, p.facts?.defaultEnvironment, chosen, count, state.busy.has(p.id), !!p.facts, active, canRun(p)]);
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

    // The dashboard drops a second listing while one runs, skips one while the project's tests run, and
    // a project it could not inspect cannot be built.
    if (state.busy.has(p.id) || !p.facts || active) v.refresh.setAttribute("disabled", "");
    else v.refresh.removeAttribute("disabled");
    if (active) {
      v.runAll.textContent = "■ Stop";
      v.runAll.removeAttribute("disabled");
    } else {
      v.runAll.textContent = count != null ? `▶ Run all ${count}` : "▶ Run all";
      if (canRun(p)) v.runAll.removeAttribute("disabled");
      else v.runAll.setAttribute("disabled", "");
    }
  }

  // The dashboard refuses a run while the project is listed, not ready, or already running.
  function canRun(p) {
    return p.state === "ready" && !!p.facts && !state.busy.has(p.id) && !isActive(state.launches.get(p.id));
  }

  function run(id, command, selected) {
    const p = state.projects.get(id);
    if (!p || !canRun(p)) return;
    // Only the reader's own pick is sent: environmentOf falls back to the first environment for the
    // select's sake, and null lets the run resolve its environment the way a terminal run would.
    const picked = state.environment.get(id);
    const environment = picked !== undefined && picked === environmentOf(p) && picked !== p.facts.defaultEnvironment ? picked : null;
    state.refused.delete(id);
    pending.set(id, selected);
    send({ kind: "run", id, environment, ...command });
    changed(id);
    queueRender();
  }

  function runAll(id) {
    const count = state.listings.get(id)?.tests.length ?? state.projects.get(id)?.testCount;
    run(id, { scope: "all" }, count);
  }

  function runSuite(id, suite) {
    const className = suite.classNames[0];
    const count = (state.listings.get(id)?.tests ?? []).filter(t => t.className === className).length;
    run(id, { scope: "suite", className }, count);
  }

  function runTest(id, test) { run(id, { scope: "tests", testIds: [test.id] }, 1); }

  function suiteRunButton(p, suite, props, label) {
    const several = suite.classNames.length > 1;
    const attributes = { type: "button", class: "btn ghost pv-run", onclick: () => runSuite(p.id, suite), ...props };
    if (several) attributes.title = `Runs ${suite.classNames[0]}`;
    if (!canRun(p) || !suite.classNames.length) attributes.disabled = "";
    return el("button", attributes, label);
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
    if (state.busy.has(p.id)) nodes.push(progress("Building and listing…"));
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

  function renderPanes(v, p) {
    const listing = state.listings.get(p.id);
    const filter = state.filter.trim().toLowerCase();
    const launch = state.launches.get(p.id);
    const key = JSON.stringify([changes.get(p.id) ?? 0, filter, state.selectedSuite.get(p.id) ?? null, canRun(p),
      runSignature(launch)]);
    if (key === v.panesKey) return;
    v.panesKey = key;
    renderStatus(v, p);

    const all = suitesOf(listing);
    const suites = filter
      ? all.map(s => ({ ...s, tests: s.tests.filter(t => t.name.toLowerCase().includes(filter)) })).filter(s => s.tests.length)
      : all;
    const stored = state.selectedSuite.get(p.id);
    const selected = suites.find(s => s.name === stored) ?? suites[0];
    const pick = name => { state.selectedSuite.set(p.id, name); queueRender(); };

    // A suite's status is its whole class's, whatever the filter hides.
    const suiteStatus = new Map(all.map(s => [s.name, worst(s.tests.map(t => statusOf(p.id, t.id)))]));
    const complete = new Map(all.map(s => [s.name, s]));

    v.suites.replaceChildren(...suites.map(s => {
      const on = s === selected;
      const props = { type: "button", class: "pv-suite" + (on ? " selected" : ""), "aria-pressed": on ? "true" : "false",
        "data-key": `suite:${s.name}`, onclick: () => pick(s.name) };
      if (s.className && s.className !== s.name) props.title = s.className;
      return el("div", { class: "pv-suite-row" },
        el("button", props, dot(suiteStatus.get(s.name)), el("span", { class: "pv-suite-name" }, s.name),
          el("span", { class: "n" }, String(s.tests.length))),
        suiteRunButton(p, complete.get(s.name), { "data-key": `run-suite:${s.name}`, "aria-label": `Run ${s.name}` }, "▶"));
    }));

    if (!listing) {
      v.tests.replaceChildren(el("p", { class: "faint" }, state.busy.has(p.id) || !p.facts ? "" : "Not listed yet."));
      return;
    }
    if (!all.length) {
      v.tests.replaceChildren(el("p", { class: "faint" }, "No tests found."));
      return;
    }
    if (!selected) {
      v.tests.replaceChildren(el("p", { class: "faint" }, `No test matches "${state.filter.trim()}".`));
      return;
    }

    // Narrow screens show this instead of the suite list; the stylesheet decides which one is visible.
    const select = el("select", { class: "pv-suite-select", "aria-label": "Suite", "data-key": "suite-select" },
      suites.map(s => el("option", { value: s.name }, `${s.name} (${s.tests.length})`)));
    select.value = selected.name;
    select.addEventListener("change", () => pick(select.value));

    const heading = el("div", { class: "pv-suite-head" },
      el("h3", {}, selected.name),
      selected.className && selected.className !== selected.name ? el("span", { class: "faint pv-class" }, selected.className) : null,
      suiteRunButton(p, complete.get(selected.name), { "data-key": `run-suite-head:${selected.name}` }, "▶ Run suite"));

    v.tests.replaceChildren(select, heading, el("ol", { class: "list" }, selected.tests.map(t => testRow(p, launch, t))));
  }

  function testRow(p, launch, t) {
    const facts = [];
    for (const tag of t.tags ?? []) facts.push(el("span", { class: "tag" }, tag));
    if (t.maxAttempts > 1) facts.push(el("span", { class: "tag" }, `retries ${t.maxAttempts - 1}`));
    const where = t.file ? el("span", { class: "pv-where", title: t.file }, t.line != null ? `${fileName(t.file)}:${t.line}` : fileName(t.file)) : null;
    const status = statusOf(p.id, t.id);
    const ran = liveTest(p.id, t.id);
    const outcome = [];
    if (status === "stopped") outcome.push(el("span", { class: "faint" }, "stopped"));
    else if (ran?.state === "finished") outcome.push(el("span", { class: "faint" }, `${ran.durationMs} ms`));
    if (ran) {
      outcome.push(el("a", { href: "#/live", class: "pv-log-link", "data-key": `log:${t.id}`,
        onclick: () => { live.selectedSession = launch.runId; live.selectedTest = t.id; live.selectedBrowser = null; } }, "Log →"));
    }
    const props = { type: "button", class: "btn ghost pv-run", "data-key": `run-test:${t.id}`, "aria-label": `Run ${t.name}`, onclick: () => runTest(p.id, t) };
    if (!canRun(p)) props.disabled = "";
    return el("li", { class: "pv-row" },
      dot(status),
      el("span", { class: "pv-main" }, el("span", { class: "pv-name" }, t.name), facts, where),
      el("span", { class: "pv-ran" }, outcome),
      el("button", props, "▶"));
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
    }

    renderHead(view, p);
    renderPanes(view, p);
    renderOutput(view, id);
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

  window.projects = { onMessage, render, reset, count: () => state.projects.size, launches: state.launches, statusOf, ago };
})(state);

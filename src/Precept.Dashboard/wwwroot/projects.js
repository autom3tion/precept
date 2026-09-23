// The Projects tab. Paths, names, versions and errors come from the user's projects and MSBuild, so
// like everything else on this page they are written with textContent through app.js's el().
"use strict";

// Wrapped because classic scripts share one global scope: app.js already declares a top-level `state`.
(() => {
  const state = {
    projects: new Map(), folders: [], note: null, problems: [], search: "",
    listings: new Map(), busy: new Set(), output: new Map(),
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

  function changed(id) { changes.set(id, (changes.get(id) ?? 0) + 1); }

  function send(command) {
    if (socket?.readyState === WebSocket.OPEN) socket.send(JSON.stringify(command));
  }

  function onMessage(m) {
    switch (m.kind) {
      case "project":
        state.projects.set(m.project.id, m.project);
        changed(m.project.id);
        break;
      case "projectRemoved":
        state.projects.delete(m.id);
        changed(m.id);
        // Added back under the same id, it is a project the dashboard has not been asked to list.
        if (requested === m.id) requested = null;
        break;
      case "folders":
        state.folders = m.folders || [];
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
      // launch belongs to the runner, which does not exist yet.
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

  // The dashboard replays the whole catalog on connect, so anything held from before is stale.
  function reset() {
    state.projects.clear();
    state.folders = [];
    state.note = null;
    state.problems = [];
    state.listings.clear();
    state.busy.clear();
    state.output.clear();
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
    if (!r) return el("span", { class: "card-run faint" }, "never run here");
    const parts = [el("span", { class: "passed-text" }, `${r.passed} passed`), " · ", el("span", { class: "failed-text" }, `${r.failed} failed`)];
    if (r.skipped > 0) parts.push(" · ", el("span", { class: "skipped-text" }, `${r.skipped} skipped`));
    parts.push(" · ", el("span", { class: "faint" }, ago(r.at)));
    return el("span", { class: "card-run" }, parts);
  }

  function card(p) {
    const name = nameOf(p);
    const chips = [el("span", { class: "chip" }, `Precept ${p.facts?.preceptVersion ?? "?"}`)];
    if (p.facts?.defaultEnvironment) chips.push(el("span", { class: "chip env" }, p.facts.defaultEnvironment));

    let status = null;
    if (p.state === "inspecting") {
      status = el("span", { class: "inspecting", role: "progressbar", "aria-label": "Inspecting" });
    } else if (p.state === "error") {
      // The whole message can be an MSBuild log; the card has room for its first line only.
      const text = p.error ?? "";
      status = el("span", { class: "card-error", title: text }, `Error: ${text.split(/\r?\n/)[0]}`);
    }

    return el("div", { class: "card-wrap" },
      el("button", { type: "button", class: "card", "data-key": `project:${p.id}`, title: p.path,
          onclick: () => navigate("#/projects/" + encodeURIComponent(p.id)) },
        el("span", { class: "card-name" }, name),
        el("span", { class: "card-path" }, shortPath(p.path)),
        el("span", { class: "chips" }, chips),
        lastRun(p),
        status,
        p.source === "run" ? el("span", { class: "card-note faint" }, "learned from a run") : null),
      el("button", { type: "button", class: "more", "data-key": `remove:${p.id}`, title: "Remove from the list",
          "aria-label": `Remove ${name} from the list`, onclick: () => send({ kind: "removeProject", id: p.id }) }, "⋯"));
  }

  function renderGrid(host) {
    const nodes = [];
    if (state.folders.length) {
      nodes.push(el("div", { class: "folders" }, state.folders.map(folder =>
        el("span", { class: "chip folder" }, folder,
          el("button", { type: "button", class: "chip-x", "data-key": `folder:${folder}`, title: "Stop watching this folder",
              "aria-label": `Remove folder ${folder}`, onclick: () => send({ kind: "removeFolder", path: folder }) }, "×")))));
    }
    if (state.note) nodes.push(el("div", { class: "notice" }, state.note));
    for (const problem of state.problems) nodes.push(el("div", { class: "notice bad" }, problem));

    const all = [...state.projects.values()].sort((a, b) => nameOf(a).localeCompare(nameOf(b), undefined, { sensitivity: "base" }));
    if (!all.length) {
      nodes.push(el("p", { class: "empty faint" },
        "No projects yet. Add a folder that holds your test projects. Projects you run while the dashboard is open appear here by themselves."));
      host.replaceChildren(...nodes);
      return;
    }

    const search = state.search.trim().toLowerCase();
    const shown = search ? all.filter(p => nameOf(p).toLowerCase().includes(search) || p.path.toLowerCase().includes(search)) : all;
    nodes.push(el("div", { class: "group" }, search ? `${shown.length} of ${all.length} projects` : `${all.length} project${all.length === 1 ? "" : "s"}`));
    nodes.push(shown.length
      ? el("div", { class: "grid" }, shown.map(card))
      : el("p", { class: "faint" }, `No project matches "${state.search.trim()}".`));
    host.replaceChildren(...nodes);
  }

  // Run and Stop arrive with the runner; until then they are shown, so the layout does not move later.
  const notYet = "Arrives with running";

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
      if (!suite) suites.set(name, suite = { name, className: t.className, tests: [] });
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
      refresh: el("button", { type: "button", "data-key": "refresh-project", onclick: () => send({ kind: "refreshProject", id }) }, "Refresh"),
      runAll: el("button", { type: "button", class: "primary", disabled: "", title: notYet }, "Run all"),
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
    const key = JSON.stringify([nameOf(p), p.facts?.preceptVersion ?? listing?.preceptVersion, envs, p.facts?.defaultEnvironment, chosen, count, state.busy.has(p.id), !!p.facts]);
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

    // The dashboard drops a second listing while one runs, and a project it could not inspect cannot be built.
    if (state.busy.has(p.id) || !p.facts) v.refresh.setAttribute("disabled", "");
    else v.refresh.removeAttribute("disabled");
    v.runAll.textContent = count != null ? `▶ Run all ${count}` : "▶ Run all";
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
    v.status.replaceChildren(...nodes);
  }

  function renderPanes(v, p) {
    const listing = state.listings.get(p.id);
    const filter = state.filter.trim().toLowerCase();
    const key = JSON.stringify([changes.get(p.id) ?? 0, filter, state.selectedSuite.get(p.id) ?? null]);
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

    v.suites.replaceChildren(...suites.map(s => {
      const on = s === selected;
      const props = { type: "button", class: "pv-suite" + (on ? " selected" : ""), "aria-pressed": on ? "true" : "false",
        "data-key": `suite:${s.name}`, onclick: () => pick(s.name) };
      if (s.className && s.className !== s.name) props.title = s.className;
      return el("button", props, el("span", { class: "pv-suite-name" }, s.name), el("span", { class: "n" }, String(s.tests.length)));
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
      el("button", { type: "button", class: "pv-run", disabled: "", title: notYet }, "▶ Run suite"));

    v.tests.replaceChildren(select, heading, el("ol", { class: "list" }, selected.tests.map(testRow)));
  }

  function testRow(t) {
    const facts = [];
    for (const tag of t.tags ?? []) facts.push(el("span", { class: "tag" }, tag));
    if (t.maxAttempts > 1) facts.push(el("span", { class: "tag" }, `retries ${t.maxAttempts - 1}`));
    const where = t.file ? el("span", { class: "pv-where", title: t.file }, t.line != null ? `${fileName(t.file)}:${t.line}` : fileName(t.file)) : null;
    return el("li", { class: "pv-row" },
      el("span", { class: "dot" }),
      el("span", { class: "pv-main" }, el("span", { class: "pv-name" }, t.name), facts, where),
      el("button", { type: "button", class: "pv-run", disabled: "", title: notYet, "aria-label": `Run ${t.name}` }, "▶"));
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

  document.getElementById("add-folder").addEventListener("submit", e => {
    e.preventDefault();
    const input = document.getElementById("folder-path");
    const path = input.value.trim();
    if (!path || socket?.readyState !== WebSocket.OPEN) return;
    send({ kind: "addFolder", path });
    input.value = "";
  });

  document.getElementById("refresh-projects").addEventListener("click", () => send({ kind: "refresh" }));

  // "2 h ago" has to move on while the page sits open.
  setInterval(() => { if (route().tab === "projects") queueRender(); }, 60000);

  window.projects = { onMessage, render, reset, count: () => state.projects.size };
})();

// The Projects tab. Paths, names, versions and errors come from the user's projects and MSBuild, so
// like everything else on this page they are written with textContent through app.js's el().
"use strict";

// Wrapped because classic scripts share one global scope: app.js already declares a top-level `state`.
(() => {
  const state = { projects: new Map(), folders: [], note: null, problems: [], search: "" };

  function send(command) {
    if (socket?.readyState === WebSocket.OPEN) socket.send(JSON.stringify(command));
  }

  function onMessage(m) {
    switch (m.kind) {
      case "project":
        state.projects.set(m.project.id, m.project);
        break;
      case "projectRemoved":
        state.projects.delete(m.id);
        break;
      case "folders":
        state.folders = m.folders || [];
        state.note = m.note ?? null;
        break;
      case "catalogProblem":
        // The load and the save can each report one; the same text twice says nothing new.
        if (!state.problems.includes(m.message)) state.problems.push(m.message);
        break;
      // tests, output and launch belong to the project view and the runner, which do not exist yet.
    }
  }

  // The dashboard replays the whole catalog on connect, so anything held from before is stale.
  function reset() {
    state.projects.clear();
    state.folders = [];
    state.note = null;
    state.problems = [];
  }

  function segments(path) { return path.split(/[\\/]/).filter(Boolean); }

  function nameOf(p) {
    if (p.facts?.name) return p.facts.name;
    const file = segments(p.path).pop() ?? p.path;
    return file.replace(/\.[^.]+proj$/i, "");
  }

  function shortPath(path) {
    const parts = segments(path);
    return parts.length <= 2 ? path : "…/" + parts.slice(-2).join("/");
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

  // A placeholder until the project view exists; it still has to lead back, or a clicked card is a dead end.
  function renderProject(host, id) {
    const p = state.projects.get(id);
    host.replaceChildren(
      el("a", { class: "back", href: "#/projects", "data-key": "back" }, "← Projects"),
      p ? el("h2", { class: "project-title" }, nameOf(p)) : null,
      p ? el("div", { class: "faint" }, p.path) : null,
      el("p", { class: "faint" }, p ? "The project view is not built yet." : "This project is not in the list."));
  }

  function render() {
    const host = document.getElementById("projects");
    const { projectId } = route();
    // The toolbar is static markup rather than rebuilt here, so typing in it never loses focus or the caret.
    document.getElementById("projects-toolbar").hidden = projectId !== undefined;
    if (projectId !== undefined) renderProject(host, projectId);
    else renderGrid(host);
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

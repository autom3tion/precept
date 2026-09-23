// The Add folder and Manage folders dialogs. Folder and project names come from the user's disk and can
// hold markup, so every one of them is written with textContent through app.js's el().
"use strict";

window.folders = (() => {
  // The latest `folders` message. The Projects page keeps its own copy; these dialogs need the full views.
  let views = [];
  let note = null;
  // The folder "~" stands for on the dashboard's machine, for display only.
  let home = null;
  let add = null;
  let manage = null;
  // Bumped for every preview sent, and for every keystroke: a result for any id but the newest is for a
  // path the field no longer holds, and would show one folder's projects under another's name.
  let previewSeq = 0;
  let uid = 0;
  // Folders just added, by resolved path, with the text the reader typed: the toast waits for the
  // folder's first search to end, so its count is what was found rather than what was promised.
  const addedWaiting = new Map();

  function send(command) {
    if (socket?.readyState !== WebSocket.OPEN) return false;
    socket.send(JSON.stringify(command));
    return true;
  }

  const plural = (n, word) => `${n} ${word}${n === 1 ? "" : "s"}`;
  const viewOf = path => views.find(v => v.path === path);
  // Up to and including the last separator: what a suggestion keeps, and what its names are relative to.
  const headOf = path => path.slice(0, Math.max(path.lastIndexOf("/"), path.lastIndexOf("\\")) + 1);
  // "~/work/acme" for a folder under home; anything else as it is. Where it shows, the full path is the title.
  function short(path) {
    if (!home || !path.startsWith(home)) return path;
    const rest = path.slice(home.length);
    return rest === "" ? "~" : rest[0] === "/" || rest[0] === "\\" ? "~" + rest : path;
  }

  function onMessage(m) {
    switch (m.kind) {
      case "folderSuggestions": add?.onSuggestions(m); break;
      case "folderPreview": add?.onPreview(m); break;
      case "folders":
        views = m.folders || [];
        // Absent, not null, when there is none: the dashboard omits null fields.
        note = m.note ?? null;
        home = m.home ?? null;
        announceAdded();
        add?.onFolders();
        manage?.onFolders();
        break;
    }
  }

  function announceAdded() {
    for (const [path, label] of addedWaiting) {
      const v = viewOf(path);
      if (!v) { addedWaiting.delete(path); continue; }
      // A folder just put on the list shows up once before its search starts, idle and never searched.
      if (v.searching || !v.searchedAt) continue;
      addedWaiting.delete(path);
      ui.toast({ text: `${label}: ${plural(v.projectCount, "project")} added`, kind: "success" });
    }
  }

  // The connection dropped: the dashboard cancelled any preview this page had running, and whatever an
  // open dialog was waiting for may never come. The replay's `folders` message picks each one up again.
  function reset() {
    add?.onReconnect();
    manage?.onReconnect();
  }

  function opened() {
    add?.onOpen();
  }

  function openAdd() {
    if (add) { add.focus(); return; }
    add = addDialog();
  }

  function addDialog() {
    const listId = `folder-suggestions-${++uid}`;
    const input = el("input", { type: "text", class: "folder-input", role: "combobox", "aria-autocomplete": "list",
      "aria-expanded": "false", "aria-controls": listId, "aria-label": "Folder path", placeholder: "~/work/acme",
      autocomplete: "off", autocapitalize: "off", spellcheck: "false" });
    const list = el("ul", { class: "suggestions", role: "listbox", id: listId, "aria-label": "Folders", hidden: "" });
    const problem = el("p", { class: "field-problem", role: "alert" });
    const status = el("div", { class: "preview-status", role: "status" });
    const found = el("ul", { class: "preview-list" });
    const body = el("div", { class: "add-folder" }, el("div", { class: "combo" }, input, list), problem, status, found);

    const s = {
      names: [], head: "", active: -1, dismissed: false, suggestProblem: null, suggesting: false,
      suggestTimer: 0, previewTimer: 0,
      // A request made before the page's first connection opened is dropped by send(), and would leave
      // the field waiting for an answer that never comes; these say which ones to send once it opens.
      suggestUnsent: false,
      // { id, path, rows, done, count, truncated, problem, folder }
      preview: null,
      // { folder, label, note } while an addFolder is on its way.
      pending: null, addError: null, reconnected: false,
    };

    const dialog = ui.dialog({
      title: "Add a folder with test projects",
      subtitle: "The dashboard asks MSBuild about each project it finds. Add only folders you trust.",
      body,
      actions: [
        { label: "Cancel", dismiss: true, onClick: () => dialog.close() },
        { label: "Add folder", kind: "primary", disabled: true, onClick: onAdd },
      ],
      onClose,
    });
    const addButton = dialog.el.querySelector(".dialog-foot .btn.primary");

    function onClose() {
      clearTimeout(s.suggestTimer);
      clearTimeout(s.previewTimer);
      send({ kind: "previewFolder", previewId: String(++previewSeq), path: null });
      add = null;
    }

    // Suggestions: the names the dashboard found for the text after the last separator. Kept while the
    // reader keeps typing in the same folder, narrowed on the page until the next answer arrives.
    function matches() {
      if (headOf(input.value) !== s.head) return [];
      const tail = input.value.slice(s.head.length).toLowerCase();
      return s.names.filter(n => n.toLowerCase().startsWith(tail));
    }

    const shown = () => s.dismissed ? [] : matches();

    function renderSuggestions() {
      const names = shown();
      if (s.active >= names.length) s.active = names.length - 1;
      // Not tied to the field's focus: closing on blur moved the footer up between a click's mousedown and
      // its mouseup, and the click landed on whatever took the button's place.
      const open = names.length > 0;
      list.replaceChildren(...names.map((name, i) => {
        const option = el("li", { role: "option", id: `${listId}-${i}`, class: i === s.active ? "active" : "",
          "aria-selected": i === s.active ? "true" : "false" }, name);
        // Taken on mousedown, with the default cancelled, so the field keeps focus and the reader can type on.
        option.addEventListener("mousedown", e => { e.preventDefault(); accept(name); });
        return option;
      }));
      list.hidden = !open;
      input.setAttribute("aria-expanded", open ? "true" : "false");
      if (open && s.active >= 0) {
        input.setAttribute("aria-activedescendant", `${listId}-${s.active}`);
        list.children[s.active].scrollIntoView({ block: "nearest" });
      } else {
        input.removeAttribute("aria-activedescendant");
      }
    }

    function suggest() {
      const path = input.value;
      // Without a separator there is no folder to list yet; "~" alone would suggest the home folder's
      // siblings, and taking one would replace the "~" with a relative name.
      if (!/[\\/]/.test(path)) { s.names = []; s.suggesting = false; renderSuggestions(); render(); return; }
      s.suggesting = true;
      s.suggestUnsent = !send({ kind: "suggestFolders", path });
    }

    function accept(name) {
      const head = headOf(input.value);
      const separator = head.endsWith("\\") ? "\\" : "/";
      input.value = head + name + separator;
      input.setSelectionRange(input.value.length, input.value.length);
      changed();
      clearTimeout(s.suggestTimer);
      suggest();
    }

    function changed() {
      s.dismissed = false;
      s.active = -1;
      s.addError = null;
      s.suggestProblem = null;
      clearTimeout(s.suggestTimer);
      // Counted as in flight from the keystroke, so the preview's "No folder here." waits for the answer.
      s.suggesting = true;
      s.suggestTimer = setTimeout(suggest, 150);
      clearTimeout(s.previewTimer);
      previewSeq++;
      s.preview = null;
      found.replaceChildren();
      s.previewTimer = setTimeout(startPreview, 400);
      renderSuggestions();
      render();
    }

    function startPreview() {
      const path = input.value.trim();
      if (!path) return;
      const id = String(++previewSeq);
      s.preview = { id, path, rows: 0, done: false, count: 0, truncated: false, problem: null, folder: null, unsent: false };
      found.replaceChildren();
      s.preview.unsent = !send({ kind: "previewFolder", previewId: id, path });
      render();
    }

    function onOpen() {
      if (s.suggestUnsent && s.suggesting) suggest();
      const p = s.preview;
      if (p?.unsent && !p.done && p.id === String(previewSeq)) p.unsent = !send({ kind: "previewFolder", previewId: p.id, path: p.path });
    }

    function onSuggestions(m) {
      if (m.path !== input.value) return;
      s.head = headOf(m.path);
      s.names = m.names || [];
      s.suggesting = false;
      s.active = -1;
      s.suggestProblem = m.problem ?? null;
      renderSuggestions();
      render();
    }

    function onPreview(m) {
      const p = s.preview;
      if (!p || m.previewId !== String(previewSeq) || m.previewId !== p.id) return;
      for (const project of m.found || []) {
        p.rows++;
        found.append(el("li", {},
          el("span", { class: "ok", "aria-hidden": "true" }, "✓"),
          el("span", { class: "preview-name" }, project.name),
          project.folder && project.folder !== "." ? el("span", { class: "muted preview-folder" }, project.folder) : null));
      }
      if (m.done) {
        p.done = true;
        p.count = m.count ?? p.rows;
        p.truncated = !!m.truncated;
        p.problem = m.problem ?? null;
        p.folder = m.folder ?? null;
        if (p.problem) found.replaceChildren();
      }
      render();
    }

    const listed = () => !!(s.preview?.done && s.preview.folder && viewOf(s.preview.folder));

    function onFolders() {
      const p = s.pending;
      if (p && viewOf(p.folder)) {
        addedWaiting.set(p.folder, p.label);
        announceAdded();
        dialog.close();
        return;
      }
      if (p && (s.reconnected || (note && note !== p.note))) {
        // A note that was already showing when Add was pressed belongs to an earlier command.
        s.addError = s.reconnected && !(note && note !== p.note) ? "The connection dropped before the folder was added. Try again." : note;
        s.pending = null;
        input.readOnly = false;
        ui.busy(addButton, false);
      }
      if (s.reconnected) {
        s.reconnected = false;
        clearTimeout(s.previewTimer);
        if (s.preview) startPreview();
      }
      render();
    }

    function onReconnect() { s.reconnected = true; }

    function onAdd() {
      const p = s.preview;
      if (s.pending || !p?.done || !p.folder) return;
      const label = short(p.folder);
      if (listed()) {
        send({ kind: "rescanFolder", path: p.folder });
        ui.toast({ text: `Searching ${label} again…` });
        dialog.close();
        return;
      }
      if (!(p.count > 0)) return;
      s.addError = null;
      // The path the preview resolved, so the folder that appears on the list is recognisably this one.
      s.pending = { folder: p.folder, label, note };
      input.readOnly = true;
      ui.busy(addButton, true);
      send({ kind: "addFolder", path: p.folder });
      render();
    }

    let statusKey = null;

    function render() {
      const p = s.preview;
      // A path still being typed is not yet a mistake: while it matches a suggestion, or one is on its
      // way, the preview's own complaint about it ("No folder here.") waits.
      const typing = s.suggesting || matches().length > 0;
      const text = s.addError ?? (p?.done && !typing ? p.problem : null) ?? s.suggestProblem ?? "";
      // Only on a change: the region is announced on every write, and render runs on every message.
      if (problem.textContent !== text) problem.textContent = text;
      problem.hidden = !text;

      const lines = [];
      if (!input.value.trim()) {
        lines.push(el("p", { class: "muted" }, "Type a folder's full path, like ~/work. Suggestions appear as you type."));
      } else if (p && !p.done) {
        lines.push(el("p", { class: "muted searching" }, ui.spinner(), `Searching… ${p.rows} found`));
      } else if (p?.done && !p.problem) {
        lines.push(el("p", { class: p.count > 0 ? "found-count" : "muted" },
          p.count > 0 ? `${plural(p.count, "test project")} found` : "No test projects here"));
        if (p.truncated) lines.push(el("p", { class: "warn-text" }, "Stopped after 500. Add a smaller folder."));
        if (listed()) lines.push(el("p", { class: "muted" }, "This folder is already on the list."));
      }
      const key = JSON.stringify(lines.map(l => [l.className, l.textContent]));
      if (key !== statusKey) {
        statusKey = key;
        status.replaceChildren(...lines);
      }

      // While an add is on its way the button keeps its label and its spinner.
      if (s.pending) return;
      if (listed()) {
        addButton.textContent = "Search again";
        addButton.disabled = false;
      } else if (p?.done && p.count > 0 && !p.problem) {
        addButton.textContent = `Add folder · ${plural(p.count, "project")}`;
        addButton.disabled = false;
      } else {
        addButton.textContent = "Add folder";
        addButton.disabled = true;
      }
    }

    input.addEventListener("input", changed);
    // On the field, in the bubbling phase, so it runs before the dialog's own handler: Esc with the list
    // open closes the list, and Tab takes a suggestion instead of moving focus.
    input.addEventListener("keydown", e => {
      const names = list.hidden ? [] : shown();
      if (e.key === "ArrowDown" && !names.length) {
        // The list was dismissed, or had nothing: ↓ asks again, the way a combobox reopens.
        e.preventDefault();
        s.dismissed = false;
        clearTimeout(s.suggestTimer);
        suggest();
        renderSuggestions();
      } else if ((e.key === "ArrowDown" || e.key === "ArrowUp") && names.length) {
        e.preventDefault();
        // -1, the text as typed, is a stop of its own, so ↑ from the first name goes back to it.
        const stops = names.length + 1;
        s.active = (s.active + 1 + (e.key === "ArrowDown" ? 1 : -1) + stops) % stops - 1;
        renderSuggestions();
      } else if ((e.key === "Enter" && s.active >= 0 && names[s.active]) || (e.key === "Tab" && !e.shiftKey && names.length)) {
        // Tab with the list showing takes the highlighted name, or the first: the list is what Tab
        // completes from. Once Esc has dismissed it, Tab moves focus as usual.
        e.preventDefault();
        e.stopPropagation();
        accept(names[Math.max(s.active, 0)]);
      } else if (e.key === "Escape" && names.length) {
        e.preventDefault();
        e.stopPropagation();
        s.dismissed = true;
        renderSuggestions();
      } else if (e.key === "Enter") {
        e.preventDefault();
        // A click, so the offline blocker and a disabled button both stop it the way they stop a mouse.
        addButton.click();
      }
    });

    render();
    return { onSuggestions, onPreview, onFolders, onReconnect, onOpen, focus: () => input.focus() };
  }

  function openManage() {
    if (manage) return;
    manage = manageDialog();
  }

  function manageDialog() {
    const rows = el("ul", { class: "folder-rows" });
    const notice = el("p", { class: "muted manage-note", role: "status" });
    // Path -> the searchedAt the folder had when ↻ was pressed. The button stays busy until a search
    // newer than that has ended: a fast search can start and finish between two progress messages.
    const rescanning = new Map();
    const removing = new Set();
    // Rows whose ↻ had focus, or whose dialog did, when their search started: focus goes back to the ↻
    // once it is usable again rather than staying on the dialog box its disabled state left it on.
    const focusBack = new Set();
    const noteAtOpen = note;

    const dialog = ui.dialog({
      title: "Manage folders",
      subtitle: "The dashboard finds test projects in these folders.",
      body: el("div", {}, notice, rows),
      actions: [
        { label: "Close", dismiss: true, onClick: () => dialog.close() },
        { label: "+ Add folder", kind: "primary", onClick: openAdd },
      ],
      onClose: () => { clearInterval(tick); manage = null; },
    });
    // "searched 2 min ago" has to move on while the dialog sits open.
    const tick = setInterval(render, 30000);

    function onFolders() {
      for (const [path, since] of rescanning) {
        const v = viewOf(path);
        if (!v || (!v.searching && v.searchedAt && v.searchedAt !== since)) rescanning.delete(path);
      }
      for (const path of removing) {
        if (!viewOf(path)) {
          removing.delete(path);
          ui.toast({ text: `${short(path)} removed from the list`, kind: "success" });
        }
      }
      render();
    }

    function onReconnect() {
      // Commands in flight may be lost with the connection; the replay shows where each folder stands.
      rescanning.clear();
      removing.clear();
      focusBack.clear();
    }

    function rescan(v) {
      const active = document.activeElement;
      if (active === dialog.el || active?.dataset?.key === `rescan:${v.path}`) focusBack.add(v.path);
      rescanning.set(v.path, v.searchedAt ?? null);
      send({ kind: "rescanFolder", path: v.path });
      render();
    }

    function remove(v) {
      const go = () => { removing.add(v.path); send({ kind: "removeFolder", path: v.path }); render(); };
      // A folder with no projects takes nothing off the list, so it goes without asking.
      if (!v.projectCount) { go(); return; }
      const confirm = ui.dialog({
        title: "Remove this folder?",
        body: el("p", { class: "confirm-text", title: v.path }, `Remove ${short(v.path)}? ${v.projectCount === 1 ? "Its 1 project leaves the list." : `Its ${v.projectCount} projects leave the list.`}`),
        actions: [
          { label: "Cancel", dismiss: true, onClick: () => confirm.close() },
          { label: "Remove", kind: "danger", onClick: () => { confirm.close(); go(); } },
        ],
        // The ✕ that opened it is rebuilt by every progress message that arrives meanwhile, so focus
        // goes back to its successor, found by key.
        onClose: () => {
          const drop = byKey(`remove:${v.path}`);
          if (drop && !drop.disabled) drop.focus({ preventScroll: true });
        },
      });
    }

    function row(v) {
      const searching = v.searching;
      const detail = searching
        ? `Searching… ${plural(searching.looked ?? 0, "folder")} looked at, ${searching.found ?? 0} found`
        : v.searchedAt
          ? `${plural(v.projectCount, "project")} · searched ${window.projects.ago(v.searchedAt)}`
          : `${plural(v.projectCount, "project")} · not searched yet`;
      const again = el("button", { type: "button", class: "btn ghost row-btn", "data-key": `rescan:${v.path}`,
        title: "Search again", "aria-label": `Search ${short(v.path)} again`, onclick: () => rescan(v) },
      el("span", { class: "row-btn-icon", "aria-hidden": "true" }, "↻"), el("span", { class: "row-btn-label" }, "Search again"));
      const drop = el("button", { type: "button", class: "btn ghost row-btn", "data-key": `remove:${v.path}`,
        title: "Remove from the list", "aria-label": `Remove ${short(v.path)}`, onclick: () => remove(v) }, "✕");
      if (searching || rescanning.has(v.path)) ui.busy(again, true);
      if (removing.has(v.path)) ui.busy(drop, true);
      return el("li", { class: "folder-row" },
        searching ? ui.spinner() : el("span", { class: "ok", "aria-hidden": "true" }, "✓"),
        el("div", { class: "folder-main" },
          el("div", { class: "folder-path", title: v.path }, short(v.path)),
          el("div", { class: "muted small" }, detail)),
        again, drop);
    }

    const byKey = key => [...rows.querySelectorAll("[data-key]")].find(b => b.dataset.key === key);

    function render() {
      // Rebuilt on every progress message; focus is found again by key, as the page does for its lists.
      const key = rows.contains(document.activeElement) ? document.activeElement.dataset.key : null;
      rows.replaceChildren(...(views.length
        ? views.map(row)
        : [el("li", { class: "muted folder-empty" }, "No folders yet. Add one and the dashboard finds the test projects in it.")]));
      if (key) {
        const again = byKey(key);
        // A button that turned busy is disabled and cannot hold focus; the dialog keeps it instead.
        if (again && !again.disabled) again.focus({ preventScroll: true });
        else dialog.el.focus({ preventScroll: true });
      }
      for (const path of focusBack) {
        if (rescanning.has(path) || viewOf(path)?.searching) continue;
        focusBack.delete(path);
        const again = byKey(`rescan:${path}`);
        // Only if the reader has not moved on to something else meanwhile.
        if (again && !again.disabled && document.activeElement === dialog.el) again.focus({ preventScroll: true });
      }
      // Only a note that arrived while the dialog was open is news to its reader.
      const text = note && note !== noteAtOpen ? note : "";
      if (notice.textContent !== text) notice.textContent = text;
      notice.hidden = !text;
    }

    render();
    return { onFolders, onReconnect };
  }

  return { openAdd, openManage, onMessage, reset, opened };
})();

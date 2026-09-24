"use strict";
// A test's artifacts, as tiles. The dashboard serves only the files a run reported (/api/artifact),
// behind the page key, which a plain link or <img src> cannot carry. So a file is fetched as a blob
// and shown from it, and nothing a test wrote is ever parsed as HTML on this page. A trace is the
// exception: Playwright's viewer, on the dashboard's second port, fetches it itself by a token.
window.attachments = (() => {
  const textLimit = 1024 * 1024;
  const extensions = {
    image: ["png", "jpg", "jpeg", "gif", "webp", "svg"],
    video: ["webm", "mp4"],
    text: ["txt", "log", "json", "xml", "har", "csv", "md", "html", "htm"],
  };

  const fileName = path => path.split(/[\\/]/).pop();

  function extension(path) {
    const name = fileName(path);
    const dot = name.lastIndexOf(".");
    return dot < 0 ? "" : name.slice(dot + 1).toLowerCase();
  }

  // Precept.Web names its trace trace.zip (trace-{session}.zip for a named session) and describes it
  // as "Playwright trace"; either is enough, so a trace a suite attached itself is found too.
  function kindOf(artifact) {
    const ext = extension(artifact.path);
    if (ext === "zip" && (/trace/i.test(fileName(artifact.path)) || /Playwright trace$/.test(artifact.description))) return "trace";
    for (const [kind, list] of Object.entries(extensions)) if (list.includes(ext)) return kind;
    return "other";
  }

  // The runner prefixes a retried test's files with the attempt that wrote them.
  function label(artifact) {
    const m = /^\[Attempt (\d+) of (\d+)\] (.*)$/.exec(artifact.description || "");
    return m ? { name: m[3], attempt: `Attempt ${m[1]} of ${m[2]}` } : { name: artifact.description || fileName(artifact.path), attempt: null };
  }

  const megabytes = bytes => `${(bytes / (1024 * 1024)).toFixed(1)} MB`;

  // Null once a toast has said why, or at once when quiet.
  async function ask(route, runId, path, { method = "GET", quiet = false } = {}) {
    const say = text => { if (!quiet) ui.toast({ text, kind: "error" }); };
    let response;
    try {
      response = await fetch(`${route}?run=${encodeURIComponent(runId)}&path=${encodeURIComponent(path)}`,
        { method, headers: { "X-Precept-Key": pageKey }, cache: "no-store" });
    } catch {
      say("The dashboard could not be reached.");
      return null;
    }
    if (response.status === 404) {
      say("This file is gone, or the dashboard no longer remembers this run.");
      return null;
    }
    if (!response.ok) {
      say(`The file could not be read (${response.status}).`);
      return null;
    }
    return response;
  }

  const fetchArtifact = async (runId, path, options) => (await ask("/api/artifact", runId, path, options))?.blob() ?? null;

  // Thumbnails outlive a re-render of the panel, which rebuilds every tile; the oldest are let go.
  const thumbnails = new Map();
  function thumbnail(runId, path) {
    const key = `${runId}\n${path}`;
    if (!thumbnails.has(key)) {
      thumbnails.set(key, fetchArtifact(runId, path, { quiet: true }).then(blob => blob && URL.createObjectURL(blob)));
      if (thumbnails.size > 120) {
        const [oldest, url] = thumbnails.entries().next().value;
        thumbnails.delete(oldest);
        url.then(u => u && URL.revokeObjectURL(u));
      }
    }
    return thumbnails.get(key);
  }

  // Stroke icons, drawn in the text colour. Paths on a 24-unit grid.
  const iconPaths = {
    file: ["M14 3v4a1 1 0 0 0 1 1h4", "M17 21H7a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h7l5 5v11a2 2 0 0 1-2 2z"],
    text: ["M14 3v4a1 1 0 0 0 1 1h4", "M17 21H7a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h7l5 5v11a2 2 0 0 1-2 2z", "M9 13h6", "M9 17h6"],
    network: ["M12 3a9 9 0 1 0 0 18a9 9 0 0 0 0-18z", "M3.6 9h16.8", "M3.6 15h16.8", "M12 3a15 15 0 0 1 0 18", "M12 3a15 15 0 0 0 0 18"],
    trace: ["M4 6h2", "M9 6h11", "M4 12h2", "M9 12h8", "M4 18h2", "M9 18h5"],
    video: ["M8 5v14l11-7z"],
    image: ["M4 6a2 2 0 0 1 2-2h12a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2z", "M4 16l4-4a2 2 0 0 1 3 0l5 5", "M14 14l1-1a2 2 0 0 1 3 0l2 2", "M15 8h.01"],
    copy: ["M8 10a2 2 0 0 1 2-2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2h-8a2 2 0 0 1-2-2z", "M16 8V6a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h2"],
    check: ["M5 12l5 5L20 7"],
    external: ["M12 6H6a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2v-6", "M11 13l9-9", "M15 4h5v5"],
  };
  const svgNs = "http://www.w3.org/2000/svg";
  function icon(name, cls = "at-icon") {
    const svg = document.createElementNS(svgNs, "svg");
    for (const [k, v] of Object.entries({ viewBox: "0 0 24 24", fill: "none", stroke: "currentColor", "stroke-width": "1.75", "stroke-linecap": "round", "stroke-linejoin": "round", "aria-hidden": "true", class: cls })) svg.setAttribute(k, v);
    for (const d of iconPaths[name]) {
      const path = document.createElementNS(svgNs, "path");
      path.setAttribute("d", d);
      svg.append(path);
    }
    return svg;
  }

  async function withBusy(button, work) {
    ui.busy(button, true);
    try { return await work(); } finally { ui.busy(button, false); }
  }

  function viewer(artifact, body, { size = "wide", onClose = null } = {}) {
    const { name, attempt } = label(artifact);
    const d = ui.dialog({
      title: name,
      subtitle: [attempt, fileName(artifact.path)].filter(Boolean).join(" · "),
      body,
      size,
      onClose,
      actions: [{ label: "Close", kind: "primary", dismiss: true, onClick: () => d.close() }],
    });
    return d;
  }

  function showImage(blob, artifact) {
    const url = URL.createObjectURL(blob);
    const image = el("img", { src: url, alt: label(artifact).name, class: "av-image" });
    image.addEventListener("click", () => image.classList.toggle("actual"));
    viewer(artifact, el("div", { class: "av-frame" }, image), { onClose: () => URL.revokeObjectURL(url) });
  }

  function showVideo(blob, artifact) {
    const url = URL.createObjectURL(blob);
    viewer(artifact, el("div", { class: "av-frame" }, el("video", { src: url, controls: "", class: "av-video" })),
      { onClose: () => URL.revokeObjectURL(url) });
  }

  async function showText(blob, artifact) {
    const cut = blob.size > textLimit;
    const text = await blob.slice(0, textLimit).text();
    viewer(artifact, el("div", {},
      cut ? el("p", { class: "faint small" }, `Showing the first 1 MB of ${megabytes(blob.size)}. The whole file is at its path.`) : null,
      el("pre", { class: "av-text" }, text)));
  }

  // The tab is opened inside the click and pointed at the viewer once its token has arrived: a tab
  // opened after an await is no longer the user's doing, and browsers block it as a pop-up. It is cut
  // loose from this page first, since the viewer shows pages of the application under test.
  async function openTrace(runId, artifact, button) {
    const tab = window.open("", "_blank");
    if (tab) tab.opener = null;
    const response = await withBusy(button, () => ask("/api/trace", runId, artifact.path, { method: "POST" }));
    const url = (await response?.json())?.url;
    if (!url) { tab?.close(); return; }
    if (tab) tab.location.replace(url);
    else window.open(url, "_blank", "noopener");
  }

  async function open(runId, artifact, button) {
    const kind = kindOf(artifact);
    if (kind === "trace") { await openTrace(runId, artifact, button); return; }
    const blob = await withBusy(button, () => fetchArtifact(runId, artifact.path));
    if (!blob) return;
    // Disabling the button while busy took focus off it, and the dialog returns focus to whatever had
    // it when it opened.
    if (button.isConnected) button.focus();
    switch (kind) {
      case "image": showImage(blob, artifact); break;
      case "video": showVideo(blob, artifact); break;
      case "text": await showText(blob, artifact); break;
    }
  }

  function copyButton(path, name, dataKey, withLabel) {
    const button = el("button", { type: "button", class: `at-copy keep-online${withLabel ? " labelled" : ""}`, "data-key": dataKey, title: "Copy path", "aria-label": `Copy the path of ${name}` },
      icon("copy"), withLabel ? "Copy path" : null);
    button.addEventListener("click", () => {
      if (!navigator.clipboard) { ui.toast({ text: "This browser does not allow copying from the page.", kind: "error" }); return; }
      navigator.clipboard.writeText(path).then(() => {
        button.replaceChildren(icon("check"), withLabel ? "Copied" : "");
        button.classList.add("done");
        button.title = "Copied";
        setTimeout(() => {
          if (!button.isConnected) return;
          button.replaceChildren(icon("copy"), withLabel ? "Copy path" : "");
          button.classList.remove("done");
          button.title = "Copy path";
        }, 1500);
      }, () => ui.toast({ text: "The path could not be copied.", kind: "error" }));
    });
    return button;
  }

  const hints = { trace: "opens in a new tab", image: "opens here", video: "opens here", text: "opens as text" };

  function tile(runId, artifact, dataKey) {
    const kind = kindOf(artifact);
    const { name, attempt } = label(artifact);
    const ext = extension(artifact.path).toUpperCase();
    const art = kind === "trace" ? "trace" : kind === "video" ? "video" : kind === "image" ? "image" : ext === "HAR" ? "network" : "text";
    const thumb = el("span", { class: "at-thumb" }, icon(art, "at-icon big"));
    if (kind === "image") {
      thumbnail(runId, artifact.path).then(url => {
        if (url) thumb.replaceChildren(el("img", { src: url, alt: "" }));
      });
    }
    const sub = el("span", { class: "at-sub" },
      [attempt, kind === "trace" ? null : ext, hints[kind]].filter(Boolean).join(" · "),
      kind === "trace" ? icon("external", "at-icon tiny") : null);
    const openButton = el("button", { type: "button", class: "at-open", "data-key": `${dataKey}:open`, "aria-label": `${name}, ${hints[kind]}` },
      thumb, el("span", { class: "at-meta" }, el("span", { class: "at-name" }, name), sub));
    openButton.addEventListener("click", () => open(runId, artifact, openButton));
    return el("li", { class: "at-tile" }, openButton, copyButton(artifact.path, name, `${dataKey}:copy`, false));
  }

  function plain(artifact, dataKey) {
    const { name, attempt } = label(artifact);
    return el("li", { class: "at-row" },
      icon("file"),
      el("span", { class: "at-meta" }, el("span", { class: "at-name" }, name),
        el("span", { class: "at-sub" }, [attempt, extension(artifact.path).toUpperCase() || "File", "can't be shown here"].filter(Boolean).join(" · "))),
      copyButton(artifact.path, name, `${dataKey}:copy`, true));
  }

  // The artifacts section, the same in both detail panels: tiles for what opens, rows for the rest.
  function list({ runId, artifacts, key }) {
    const shown = [], others = [];
    artifacts.forEach((a, i) => (kindOf(a) === "other" ? others : shown).push(kindOf(a) === "other" ? plain(a, `${key}:${i}`) : tile(runId, a, `${key}:${i}`)));
    return el("div", { class: "attachments" },
      shown.length ? el("ul", { class: "at-grid" }, shown) : null,
      others.length ? el("ul", { class: "at-rows" }, others) : null);
  }

  return { list, kindOf };
})();

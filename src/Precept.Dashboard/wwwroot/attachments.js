"use strict";
// Opening a test's artifacts. The dashboard serves only the files a run reported (/api/artifact),
// behind the page key, which a plain link or <img src> cannot carry. So every file is fetched as a
// blob and shown from it, and nothing a test wrote is ever parsed as HTML on this page. A trace is the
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
    if (ext === "zip" && (/trace/i.test(fileName(artifact.path)) || artifact.description === "Playwright trace")) return "trace";
    for (const [kind, list] of Object.entries(extensions)) if (list.includes(ext)) return kind;
    return "other";
  }

  const megabytes = bytes => `${(bytes / (1024 * 1024)).toFixed(1)} MB`;

  // Null once a toast has said why.
  async function ask(route, runId, path, method = "GET") {
    let response;
    try {
      response = await fetch(`${route}?run=${encodeURIComponent(runId)}&path=${encodeURIComponent(path)}`,
        { method, headers: { "X-Precept-Key": pageKey }, cache: "no-store" });
    } catch {
      ui.toast({ text: "The dashboard could not be reached.", kind: "error" });
      return null;
    }
    if (response.status === 404) {
      ui.toast({ text: "This file is gone, or the dashboard no longer remembers this run.", kind: "error" });
      return null;
    }
    if (!response.ok) {
      ui.toast({ text: `The file could not be read (${response.status}).`, kind: "error" });
      return null;
    }
    return response;
  }

  const fetchArtifact = async (runId, path) => (await ask("/api/artifact", runId, path))?.blob() ?? null;

  // The viewer's URL on the dashboard's second port, with a token that names this one trace.
  const traceUrl = async (runId, path) => (await (await ask("/api/trace", runId, path, "POST"))?.json())?.url ?? null;

  async function withBusy(button, work) {
    ui.busy(button, true);
    try { return await work(); } finally { ui.busy(button, false); }
  }

  function save(blob, path) {
    const url = URL.createObjectURL(blob);
    const link = el("a", { href: url, download: fileName(path), hidden: "" });
    document.body.append(link);
    link.click();
    link.remove();
    // Revoked later rather than now: a browser may still be reading the blob when click() returns.
    setTimeout(() => URL.revokeObjectURL(url), 60_000);
  }

  function viewer(artifact, onDownload, body, { size = "wide", subtitle = fileName(artifact.path), onClose = null, actions = [] } = {}) {
    const d = ui.dialog({
      title: artifact.description || fileName(artifact.path),
      subtitle,
      body,
      size,
      onClose,
      actions: [
        ...actions,
        { label: "Download", keepOnline: true, onClick: onDownload },
        { label: "Close", kind: "primary", dismiss: true, onClick: () => d.close() },
      ],
    });
    return d;
  }

  function showImage(blob, artifact) {
    const url = URL.createObjectURL(blob);
    const image = el("img", { src: url, alt: artifact.description || fileName(artifact.path), class: "av-image" });
    image.addEventListener("click", () => image.classList.toggle("actual"));
    viewer(artifact, () => save(blob, artifact.path), el("div", { class: "av-frame" }, image), { onClose: () => URL.revokeObjectURL(url) });
  }

  function showVideo(blob, artifact) {
    const url = URL.createObjectURL(blob);
    viewer(artifact, () => save(blob, artifact.path), el("div", { class: "av-frame" }, el("video", { src: url, controls: "", class: "av-video" })),
      { onClose: () => URL.revokeObjectURL(url) });
  }

  async function showText(blob, artifact) {
    const cut = blob.size > textLimit;
    const text = await blob.slice(0, textLimit).text();
    viewer(artifact, () => save(blob, artifact.path), el("div", {},
      cut ? el("p", { class: "faint small" }, `Showing the first 1 MB of ${megabytes(blob.size)}. Download the file to see all of it.`) : null,
      el("pre", { class: "av-text" }, text)));
  }

  // The viewer fetches the trace itself, from its own origin, by the token in the URL: the page hands
  // it nothing and waits for nothing. The file is fetched here only if Download is pressed.
  // WebKit gives the viewer's service worker no client for a framed page, and the viewer then fails
  // to fetch the trace; as a page of its own it works. So Safari needs the viewer in a tab.
  function showTrace(url, runId, artifact, testName) {
    viewer(artifact, e => download(runId, artifact, e.currentTarget),
      el("div", { class: "av-trace-body" },
        el("p", { class: "faint small" }, "If the trace does not show (Safari does not show it here), open it in a new tab."),
        el("iframe", { src: url, title: "Playwright trace viewer", class: "av-trace" })), {
        size: "full",
        subtitle: `${testName} · ${fileName(artifact.path)}`,
        actions: [{ label: "Open in new tab", keepOnline: true, onClick: () => window.open(url, "_blank", "noopener") }],
      });
  }

  async function open(runId, artifact, button, testName) {
    const kind = kindOf(artifact);
    const got = await withBusy(button, () => kind === "trace" ? traceUrl(runId, artifact.path) : fetchArtifact(runId, artifact.path));
    if (!got) return;
    // Disabling the button while busy took focus off it, and the dialog returns focus to whatever had
    // it when it opened.
    if (button.isConnected) button.focus();
    switch (kind) {
      case "trace": showTrace(got, runId, artifact, testName); break;
      case "image": showImage(got, artifact); break;
      case "video": showVideo(got, artifact); break;
      case "text": await showText(got, artifact); break;
    }
  }

  async function download(runId, artifact, button) {
    const blob = await withBusy(button, () => fetchArtifact(runId, artifact.path));
    if (blob) save(blob, artifact.path);
  }

  // One row, the same in both detail panels. Open and Download ask the dashboard, so they stay
  // blocked offline; Copy path does not.
  function row({ runId, artifact, key, testName, onCopy }) {
    const kind = kindOf(artifact);
    const openButton = kind === "other" ? null
      : el("button", { type: "button", "data-key": `${key}:open` }, kind === "trace" ? "View trace" : "Open");
    openButton?.addEventListener("click", () => open(runId, artifact, openButton, testName));
    const downloadButton = el("button", { type: "button", "data-key": `${key}:download` }, "Download");
    downloadButton.addEventListener("click", () => download(runId, artifact, downloadButton));
    return el("li", {},
      el("span", {}, artifact.description),
      el("code", {}, artifact.path),
      openButton,
      downloadButton,
      el("button", { type: "button", class: "keep-online", "data-key": `${key}:copy`, onclick: onCopy }, "Copy path"));
  }

  return { row, kindOf };
})();

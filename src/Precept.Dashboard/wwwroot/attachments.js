"use strict";
// Opening a test's artifacts. The dashboard serves only the files a run reported (/api/artifact),
// behind the page key, which a plain link or <img src> cannot carry. So every file is fetched as a
// blob and shown from it, and nothing a test wrote is ever parsed as HTML on this page.
window.attachments = (() => {
  const textLimit = 1024 * 1024;
  const traceViewer = "https://trace.playwright.dev";
  // The viewer adds its message listener only once its service worker controls the page, which on a
  // first visit is after the frame's load event. A probe lost every post sent at load and none sent
  // 200 ms or more after it; 750 ms leaves room for a slower machine.
  const traceDelay = 750;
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
  async function fetchArtifact(runId, path) {
    let response;
    try {
      response = await fetch(`/api/artifact?run=${encodeURIComponent(runId)}&path=${encodeURIComponent(path)}`,
        { headers: { "X-Precept-Key": pageKey }, cache: "no-store" });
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
    return await response.blob();
  }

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

  function viewer(artifact, blob, body, { size = "wide", subtitle = fileName(artifact.path), onClose = null, actions = [] } = {}) {
    const d = ui.dialog({
      title: artifact.description || fileName(artifact.path),
      subtitle,
      body,
      size,
      onClose,
      actions: [
        ...actions,
        { label: "Download", keepOnline: true, onClick: () => save(blob, artifact.path) },
        { label: "Close", kind: "primary", dismiss: true, onClick: () => d.close() },
      ],
    });
    return d;
  }

  function showImage(blob, artifact) {
    const url = URL.createObjectURL(blob);
    const image = el("img", { src: url, alt: artifact.description || fileName(artifact.path), class: "av-image" });
    image.addEventListener("click", () => image.classList.toggle("actual"));
    viewer(artifact, blob, el("div", { class: "av-frame" }, image), { onClose: () => URL.revokeObjectURL(url) });
  }

  function showVideo(blob, artifact) {
    const url = URL.createObjectURL(blob);
    viewer(artifact, blob, el("div", { class: "av-frame" }, el("video", { src: url, controls: "", class: "av-video" })),
      { onClose: () => URL.revokeObjectURL(url) });
  }

  async function showText(blob, artifact) {
    const cut = blob.size > textLimit;
    const text = await blob.slice(0, textLimit).text();
    viewer(artifact, blob, el("div", {},
      cut ? el("p", { class: "faint small" }, `Showing the first 1 MB of ${megabytes(blob.size)}. Download the file to see all of it.`) : null,
      el("pre", { class: "av-text" }, text)));
  }

  // The viewer answers nothing, and nothing it shows can be read across origins, so the page cannot
  // tell whether a post arrived. It posts once, on a timer, and leaves any second post to the user:
  // a post the viewer has already taken loads the trace again and loses what the user selected in it.
  function showTrace(blob, artifact, testName) {
    let closed = false;
    const frame = el("iframe", { src: `${traceViewer}/`, title: "Playwright trace viewer", class: "av-trace" });
    const post = () => frame.contentWindow?.postMessage({ method: "load", params: { trace: blob } }, traceViewer);
    // Once: the viewer's own navigations must not post the trace again.
    frame.addEventListener("load", () => setTimeout(() => { if (!closed) post(); }, traceDelay), { once: true });
    const note = el("p", { class: "faint small" },
      "The trace viewer loads from trace.playwright.dev and needs internet access. The trace opens in your browser and is not uploaded. If it does not appear, press Load trace again.");
    viewer(artifact, blob, el("div", { class: "av-trace-body" }, note, frame), {
      size: "full",
      subtitle: `${testName} · ${fileName(artifact.path)}`,
      onClose: () => { closed = true; },
      actions: [{ label: "Load trace again", keepOnline: true, onClick: post }],
    });
  }

  async function open(runId, artifact, button, testName) {
    const blob = await withBusy(button, () => fetchArtifact(runId, artifact.path));
    if (!blob) return;
    // Disabling the button while busy took focus off it, and the dialog returns focus to whatever had
    // it when it opened.
    if (button.isConnected) button.focus();
    switch (kindOf(artifact)) {
      case "trace": showTrace(blob, artifact, testName); break;
      case "image": showImage(blob, artifact); break;
      case "video": showVideo(blob, artifact); break;
      case "text": await showText(blob, artifact); break;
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

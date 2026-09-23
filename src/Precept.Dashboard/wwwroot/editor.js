"use strict";
// Which editor a test's "Open in" link hands the file to. Kept in this browser only: the dashboard
// never opens anything itself, the browser asks before passing the link on.
window.editor = (() => {
  const key = "precept-dashboard-editor";
  const list = [
    { id: "vscode", label: "VS Code" },
    { id: "vscode-insiders", label: "VS Code Insiders" },
    { id: "cursor", label: "Cursor" },
    { id: "rider", label: "JetBrains Rider" },
    { id: "none", label: "None" },
  ];
  function current() {
    let id = null;
    try { id = localStorage.getItem(key); } catch { }
    return list.some(e => e.id === id) ? id : "vscode";
  }
  function set(id) { try { localStorage.setItem(key, id); } catch { } }
  const label = () => list.find(e => e.id === current()).label;
  // Windows paths become /C:/dir/file, the form VS Code's file handler reads; each segment is encoded
  // so a space or # in a folder name cannot end the path early.
  function encodePath(abs) {
    const slashed = abs.replaceAll("\\", "/");
    const withRoot = /^[A-Za-z]:\//.test(slashed) ? "/" + slashed : slashed;
    return withRoot.split("/").map((s, i) => (i === 1 && /^[A-Za-z]:$/.test(s)) ? s : encodeURIComponent(s)).join("/");
  }
  function link(abs, line) {
    const id = current();
    const p = encodePath(abs);
    switch (id) {
      case "vscode": return `vscode://file${p}:${line}`;
      case "vscode-insiders": return `vscode-insiders://file${p}:${line}`;
      case "cursor": return `cursor://file${p}:${line}`;
      case "rider": return `jetbrains://rider/navigate/reference?path=${encodeURIComponent(abs)}&line=${line}`;
      default: return null;
    }
  }
  return { list, current, set, label, link };
})();

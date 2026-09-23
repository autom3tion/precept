// Applied before the first paint, same as the docs site: loaded without defer, in <head>, so the
// stored choice lands on <html> before app.css's first paint matters. The CSP forbids inline
// scripts (script-src 'self'), so this can't be the docs site's inline <script> - it has to be its
// own file, listed in StaticAssets.Files and DashboardServer.PublicPaths like every other script.
"use strict";

(function () {
  try {
    var stored = localStorage.getItem("precept-theme");
    if (stored) document.documentElement.dataset.theme = stored;
  } catch (e) { /* private mode */ }
})();

// The locked page has no button to attach to; the read above is all it needs.
document.addEventListener("DOMContentLoaded", function () {
  var button = document.getElementById("theme-toggle");
  if (!button) return;

  button.addEventListener("click", function () {
    var root = document.documentElement;
    var dark = root.dataset.theme
      ? root.dataset.theme === "dark"
      : window.matchMedia("(prefers-color-scheme: dark)").matches;

    root.dataset.theme = dark ? "light" : "dark";
    try { localStorage.setItem("precept-theme", root.dataset.theme); } catch (e) { /* private mode */ }
  });
});

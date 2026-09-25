// Applied before the first paint, same as the docs site: loaded without defer, in <head>, so the
// stored choice lands on <html> before app.css's first paint matters, which is long before .NET has
// loaded. The CSP forbids inline scripts (script-src 'self'), so this can't be the docs site's
// inline <script>. Switching the theme is page.js's toggleTheme.
"use strict";

(function () {
  try {
    var stored = localStorage.getItem("precept-theme");
    if (stored) document.documentElement.dataset.theme = stored;
  } catch (e) { /* private mode */ }
})();

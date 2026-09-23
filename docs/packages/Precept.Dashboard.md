# Precept.Dashboard

A page on your own machine that shows local Precept runs as they happen: each test as it starts and
finishes, its retries, its log as it is written, and a live view of the Chromium page it drives. Run
your suite headless and still follow its tests and their logs.

This is a **tool**, not a library. Nothing in your test code references it.

```bash
dotnet tool install --global Precept.Dashboard
precept-dashboard
```

Leave it running and run your tests as usual. Local runs find it on their own; runs on a build
agent never look for it.

See [Watching a run](https://autom3tion.github.io/precept-docs/dashboard.html) for what it shows,
what it costs a run, and how to switch it off.

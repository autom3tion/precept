# Precept.Dashboard

A page on your own machine that shows local Precept runs as they happen: each test as it starts and
finishes, its retries, its log as it is written, and a live view of the Chromium page it drives. Run
your suite headless and still follow its tests and their logs.

It also lists the test projects on your machine. Open one to see its tests, then run one test, a
suite or all of them in the environment you pick, and watch them pass or fail in place.

This is a **tool**, not a library. Nothing in your test code references it.

```bash
dotnet tool install --global Precept.Dashboard
precept-dashboard
```

It opens a link with a key; the page opens only with that key. Leave it running and run your tests
as usual. Local runs find it on their own; runs on a build agent never look for it.

See [Watching a run](https://autom3tion.github.io/precept-docs/dashboard.html) for what it shows,
what it costs a run, and how to switch it off, and
[Projects](https://autom3tion.github.io/precept-docs/dashboard.html#projects) for running tests from
it.

# Watching a run

`precept-dashboard` is a page on your own machine that shows local test runs as they happen. You can
run a large suite headless and still follow which tests are running and what they log. The page does
not show the browser a test drives.

The page shows each run's tests as they start and finish, their outcome and retries, and each
test's log as it is written.

## Install it

It is a .NET tool, installed once per machine:

```bash
dotnet tool install --global Precept.Dashboard
```

A team that wants everyone on the same version can pin it in a tool manifest instead:

```bash
dotnet new tool-manifest
dotnet tool install Precept.Dashboard
```

Then start it with `dotnet precept-dashboard`.

## Start it

```bash
precept-dashboard
```

It prints its address and opens it in your browser. Leave it running, then run your tests as usual.
Your test project needs no changes: a local run looks for the dashboard and connects to it. Open
the address it prints; it answers only to that host and port, and refuses any other hostname for
the same machine.

A run that starts before the dashboard does is picked up within two seconds, and the page shows
what that run has done so far. Logs of tests that finished before it joined are not shown; the
TRX report has them.

| Option | What it does |
| --- | --- |
| `--port <n>` | Listen on this port instead of a free one. |
| `--no-browser` | Do not open the page. |
| `--version` | Print the version. |

Starting it a second time prints the address of the one already running.

## What you see

- **Runs.** One row per test run, with its environment and live counts. The dashboard keeps the last
  20 runs while it is open. Closing it forgets them.
- **Tests.** Running tests at the top, with their latest log line. Finished tests grouped by class.
  A retried test shows which attempt it is on.
- **Detail.** The selected test's log, live while it runs. Its failure and stack trace. The paths of
  its artifacts, with a button to copy each one.

## Switch it off for a project

A run never looks for the dashboard on a build agent. To stop a local run looking too, add this to
`precept.json` or an overlay:

```json
{
  "Dashboard": { "Enabled": false }
}
```

`PRECEPT_DASHBOARD__ENABLED=false` does the same for one shell.

## What it costs a run

- **No dashboard running:** one file check every two seconds.
- **Dashboard running:** the run's events and a batch of new log lines twice a second.

A test never waits for the dashboard. If the dashboard falls behind, the run drops events rather
than slowing down, and the page says how many it missed.

## Security

The dashboard listens on `127.0.0.1` only. When it starts it writes its port and a random token to
`~/.precept/dashboard.json`, which only you can read. A run must present that token. Other websites
open in your browser cannot connect to it. Anyone logged in to the same machine can open the page,
because it is served on loopback without a password.

The page shows whatever your tests log, including any test credentials they print.

To keep the file somewhere else, set `PRECEPT_DASHBOARD_FILE` to an absolute path. Set it both where
you start the dashboard and where you run the tests.

## When a run does not appear

| The run prints | What to do |
| --- | --- |
| Nothing about the dashboard | The run is on CI, or `Dashboard:Enabled` is `false`, or the dashboard and the run use different `PRECEPT_DASHBOARD_FILE` values. |
| `speaks protocol N and this run speaks M` | Update whichever is older. The message says which: `dotnet tool update --global Precept.Dashboard`, or the project's Precept packages. |
| `refused this run (token)` | The address file changed under the run. Restart the dashboard, then the run. |

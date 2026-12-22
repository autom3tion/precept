# Dashboard: security and background use

[The dashboard](dashboard.md) builds and runs code on your machine, and shows whatever your tests log.
This page says who can reach it, what it keeps on disk, what it costs a run, and how to have it start
when you log in.

## Security

The dashboard listens on `127.0.0.1` only. An `appsettings.json` in the folder you start it from,
or a `Kestrel__` environment variable, cannot add another address. When it starts it writes its
port and the page key to `~/.precept/dashboard.json`, which only you can read.

- **Runs** are not reached over the network at all. The dashboard connects to a run through a pipe
  that only your account can open, and it finds the pipe's name in the run's record.
- **History** is one file, `~/.precept/dashboard.db`, readable only by you. It holds what your
  tests logged.
- **Run variables** are one file, `~/.precept/dashboard-variables.json`, readable only by you. The
  page can save a secret but is never sent one in readable form, and the build never gets them.
  Anyone with the page key can make an encrypted string of them under a passphrase of their own, so
  treat the key as you would the secrets. See
  [Run variables](dashboard-variables.md#run-variables).
- **The page** needs the key. The link the dashboard prints carries it once. The page stores the
  key in the browser for this address and port only, and takes it out of the address bar. Other
  tabs on the same address use the stored key.
- **The key changes** each time the dashboard starts. A tab that holds an old key shows "Open the
  link `precept-dashboard` printed". Open the new link and the tab works again.
- **Other people** logged in to the same machine cannot use the page without the key. The dashboard
  never puts the key on a command line: to open your browser it opens a small file that only you
  can read, `dashboard-open.html` next to `dashboard.json`, and that file forwards to the link.
- **Other websites** open in your browser cannot connect to it.

### Which files it opens

The page can open a file only if a run reported it as a test's artifact. It cannot ask the
dashboard for any other file on the machine.

- **A run that is not being followed** is read from its record. Its artifacts open only if they
  are inside the test app's own folder, such as `bin/Debug/net10.0/PreceptArtifacts`. Links are
  followed before that is checked, so a link that leads out of the folder does not open.
- **A run you follow live** shows its artifacts wherever `ArtifactDirectory` puts them.
- **A file that has been replaced by a link** since the run does not open.

### The trace viewer

The trace viewer runs on a second port that the dashboard picks at startup. A trace shows pages
of the application under test, and on its own port nothing in them can reach the page key. The
viewer gets a trace through a random link that works for one hour and opens only that file.

When the viewer comes from the test app's folder, the dashboard serves only the files that were in
that folder when you opened the trace. It does not use a `.playwright` folder that is a link, or one
above the folder that holds `PreceptRuns`.

### What it runs and shows

The dashboard builds and runs a project only when you open it or press **Run**. Adding a folder
asks MSBuild to evaluate each project in it, which runs that project's MSBuild files. Add only
folders you trust.

The page shows whatever your tests log, and whatever the application under test shows on screen,
including any test credentials it displays.

### Moving its files

To keep `dashboard.json` and the files beside it somewhere else, set `PRECEPT_DASHBOARD_FILE` to an absolute path where you start
the dashboard. A run reads it only to find the variables that `--precept-variables dashboard:` asks
for, so set it there too.

## What it costs a run

- **Every local run:** one small record file, written as tests finish, and one idle pipe that only
  your account can open. See [the run record](artifacts-and-logging.md#the-run-record).
- **Dashboard following the run:** the run's events, and a batch of new log lines twice a second.
- **On a build agent:** nothing. No record and no pipe, unless `Dashboard` is `Always`.

A run never looks for the dashboard and never waits for it. If the dashboard falls behind, the run
drops events rather than slowing down, and the page says how many it missed.

**Watching:** frames only for the pages you are looking at. Thumbnails update once a second and the
open test up to 15 times a second. A hidden or closed tab stops every stream.

No pictures are recorded. For a lasting record use the Web module's
[trace and video settings](browser-recordings.md#what-a-test-records).

## Keep it running

You can start the dashboard when you log in, so every local run shows up without you starting
anything first. Start it with two options:

| Option | Why |
| --- | --- |
| `--no-browser` | No browser tab opens at every login. |
| `--port <n>` | The page keeps the same address. Your browser keeps the theme, the editor and panel widths per address, so with a new port every time they would reset. |

Start it at login, as yourself, not as a Windows service or a system daemon. It runs your projects
and reads your `~/.precept` folder, and it can reach only the runs of your own account.

On Windows, create a Task Scheduler task. Run this once in PowerShell:

```powershell
$action   = New-ScheduledTaskAction -Execute "$env:USERPROFILE\.dotnet\tools\precept-dashboard.exe" -Argument "--no-browser --port 5299"
$trigger  = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit 0 -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
Register-ScheduledTask -TaskName "Precept dashboard" -Action $action -Trigger $trigger -Settings $settings
```

Keep `-ExecutionTimeLimit 0`. By default Task Scheduler stops a task after three days.

A simpler alternative is a shortcut in the Startup folder. Press Win+R, type `shell:startup`, and
create a shortcut with this target. Set its **Run** property to **Minimized**:

```text
%USERPROFILE%\.dotnet\tools\precept-dashboard.exe --no-browser --port 5299
```

To open the page, run `precept-dashboard`. It finds the dashboard already running and opens the
page with the right key.

Good to know:

- The dashboard keeps a console window. Closing it stops the dashboard.
- The key changes every time the dashboard starts. An old bookmarked link shows the locked page.
  Run `precept-dashboard` to get in again.
- Runs are kept on disk for 90 days. See [History](dashboard-runs.md#history). The project list is kept on disk
  too. See [Where it keeps the list](dashboard-projects.md#where-it-keeps-the-list).

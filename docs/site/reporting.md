# Reporting

A reporter sends a run's results to where your team already looks: a ReportPortal dashboard, a Teams
channel, or the Test Case work items in Azure DevOps. You can also write
[HTML and TRX reports](running.md#html-and-trx-reports) locally or on CI without registering a reporter.

Three reporters ship. By default they report from a build agent only, and
[send nothing from your own machine](#ci-and-local-runs).

| Package | Sends |
| --- | --- |
| `Precept.Reporting.ReportPortal` | A launch per run, a suite per feature, a test item per scenario, with logs and captured files attached. |
| `Precept.Reporting.Teams` | One Adaptive Card at the end of a run: the verdict, the counts, the pass rate, and a link to the build. |
| `Precept.Reporting.AzureDevOps` | A test run whose results are filed against the Test Case work items your scenarios name, in their titles or in a tag. |

```mermaid
flowchart TD
    accTitle: Test results go to ReportPortal, Azure DevOps and Teams, and the Teams card links to the other two
    tests["<b>Your tests</b>"]
    rp["<b>ReportPortal</b><br/>a launch per run"]
    ado["<b>Azure DevOps</b><br/>a test run"]
    teams["<b>Teams</b><br/>one card"]

    tests -->|"each test"| rp
    tests -->|"each test"| ado
    tests -->|"when the run ends"| teams
    rp -->|"link"| teams
    ado -->|"link"| teams
```

The card [links to the other reports](#linking-a-runs-reports-to-each-other) when there are any.

Reference the package and register it in your [startup](startup.md#startup). Everything else is
configuration:

```csharp
public sealed class Startup : IPreceptStartup
{
    public void ConfigureServices(IServiceCollection services, PreceptSettings settings)
    {
        services.AddPreceptReportPortalReporting();
        services.AddPreceptTeamsReporting();
        services.AddPreceptAzureDevOpsReporting();
    }
}
```

```json
{
  "Reporting": {
    "ReportPortal": { "Endpoint": "https://rp.example.com", "Project": "acme_regression" },
    "Teams": { "Variant": "Pipeline", "NotifyOn": "Failure" },
    "AzureDevOps": { "OrganizationUrl": "https://dev.azure.com/acme", "Project": "Web", "TestPlanId": 412 }
  }
}
```

Endpoints belong in `precept.json`. Keys and webhook URLs do not, because they are credentials. Set those
as environment variables, which keeps them out of source control:

- `PRECEPT_REPORTING__REPORTPORTAL__APIKEY`
- `PRECEPT_REPORTING__TEAMS__WEBHOOKURL`
- `PRECEPT_REPORTING__AZUREDEVOPS__PERSONALACCESSTOKEN`

Each package's page documents its own settings:
[ReportPortal](Precept.Reporting.ReportPortal.md), [Teams](Precept.Reporting.Teams.md),
[Azure DevOps](Precept.Reporting.AzureDevOps.md). What a pipeline has to pass them, and where the
credentials come from, is on [Running a suite on CI](azure-devops.md).

Two topics have a page of their own: [filing results against Azure DevOps test cases](test-cases.md),
and [writing a reporter](writing-a-reporter.md) for a destination of your own.

## What gets attached, and what does not

ReportPortal and Azure DevOps upload the files a test captured (screenshots, Playwright traces,
request logs) as attachments of its item or result. A trace or a request log holds the test user's
cookies and anything the test typed, passwords included; see
[Traces and HARs hold credentials](browsers.md#traces-and-hars-hold-credentials). Three settings in
the reporter's own section decide which files go:

| Setting | Default | What it does |
| --- | --- | --- |
| `AttachArtifacts` | `true` | Upload a test's files at all. `false` uploads none. |
| `AttachOnSuccess` | `false` | Attach a passing test's files too. By default only a failure's files are uploaded. |
| `MaxAttachmentBytes` | `8388608` (8 MB) | Largest single file uploaded. Anything larger is **skipped, silently**: no error, no log line, and the other files still go. |

If a dashboard item has the screenshot but not the trace, this cap is the likely reason. A Playwright
trace of a scenario with more than a handful of steps is routinely over 8 MB.

The TRX has no such cap. The same trace is still copied next to the `.trx` and reaches the pipeline's
published attachments. Look there first, to tell a skipped upload from a trace that was never recorded.

Raise the cap where traces are worth opening from the dashboard:

```json
{ "Reporting": { "ReportPortal": { "MaxAttachmentBytes": 52428800 } } }
```

Or per agent, as `PRECEPT_REPORTING__REPORTPORTAL__MAXATTACHMENTBYTES`. The Azure DevOps reporter
has the same setting under its own section.

The server has a limit of its own past that. A ReportPortal deployment's upload size is set on its reverse proxy, and Azure DevOps refuses an
attachment over 100 MB. A file that clears Precept's cap but not the server's fails with the
server's error, which the reporter does report.

Where files are written and how they reach the TRX
is on [Artifacts and logging](artifacts-and-logging.md#artifacts-and-logging).

## What the Teams card looks like

The card tells a channel how the run went, and links to the place with the details. It leaves stack
traces out, because they are hard to read in a channel and push the next suite's card out of sight:

```
┌──────────────────────────────────────────────┐
│ ❌  Checkout regression                       │   ← tinted green or red, edge to edge
│     4 of 133 failed · 7 m 24 s                │
├──────────────────────────────────────────────┤
│    126        4         3         2           │
│  Passed    Failed   Skipped    Flaky          │
│                                               │
│  Pass rate                  97% · 126 of 130  │
│  ▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓░░░░  │
│                                               │
│  Environment   staging                        │
│  [ Open build 20260814.3 ]                    │
└──────────────────────────────────────────────┘
```

Four layouts ship. `Variant` picks one, in code, in `precept.json`, or as
`PRECEPT_REPORTING__TEAMS__VARIANT` for a single run:

| Variant | Card |
| --- | --- |
| `Summary` *(default)* | The above: verdict, counts, pass rate, environment. No failure messages. |
| `Compact` | One line: verdict, pass rate, duration, button. For a channel that hears from a dozen suites a day. |
| `Detailed` | `Summary`, then the failed tests and their messages, capped by `MaxFailuresListed` and `MaxFailureMessageLength`. |
| `Pipeline` | `Summary`, then the build: pipeline, build number, branch, commit, who queued it. |

```csharp
services.AddPreceptTeamsReporting(teams => teams.Variant = PreceptTeamsCardVariant.Pipeline);
```

The fact list under the pass rate always names the environment. `Facts` adds rows of your own,
one per key. A key is shown as written, with one exception: a key with no lowercase letter is
written as a label, so a fact set from CI as `PRECEPT_REPORTING__TEAMS__FACTS__BUILD` reads
`Build` on the card rather than `BUILD`.

```json
{
  "Reporting": {
    "Teams": {
      "Facts": { "Browser": "chromium", "Suite": "Checkout" }
    }
  }
}
```

**The build the card points at comes from the agent, not from a setting.** On Azure DevOps it is read
from `BUILD_BUILDID` and the collection and project variables, and on GitHub from `GITHUB_RUN_ID` and the
repository. Set `RunUrl` only to point somewhere else, such as a dashboard of your own.

The `Pipeline` variant's facts come from the same place. Off an agent there is no build to describe, and
that variant shows the `Summary` card instead.

Flaky and inconclusive tiles appear only when the run had any. A count of zero is stated in grey
rather than red. The pass rate leaves skipped tests out of both sides, because a suite that skips
half its scenarios against an environment is not 50% broken.

An image is optional and yours: a pipeline's status badge, a team logo, a shield for the
environment.

```json
{
  "Reporting": {
    "Teams": {
      "ImageUrl": "https://dev.azure.com/acme/Web/_apis/build/status/nightly",
      "ImagePlacement": "Banner"
    }
  }
}
```

`ImagePlacement` takes `Thumbnail` (the default, beside the heading), `Banner` (full width, under
it) or `None`, which is how an overlay drops the image for one environment without deleting the URL
from the shared file. The address has to be one every reader's Teams client can fetch without
signing in. The card is rendered in their client, not on the agent, so a link into a private
artifact store renders as a broken image for the whole channel.

## Linking a run's reports to each other

When a run reports to Teams and to somewhere else too, the Teams card gets a button for each:

```
[ Open Azure DevOps ]  [ Open ReportPortal ]
```

Register the reporters and the buttons appear. There is nothing to configure: each reporter posts the
address of what it opened to `PreceptRunLinks`, and the card shows whatever is there.
`"LinkToOtherReports": false` turns the buttons off.

**One button per service, not one per URL.** The agent's build and the test run filed against it
are two ways into the same Azure DevOps. The card then links the test run. It holds the results, the
messages and the screenshots that the card leaves out, and its build is one click further on. Without the
Azure DevOps reporter the card links the build. A `RunUrl` you configured by hand is always kept.

**A button can be missing, though rarely.** Each reporter posts its address at the start of the run, and
the card shows the ones that have arrived when it is written. Reporters do not wait for each other, so a
very short run may finish first.

A reporter of your own can post to the same place, and is then linked from the card exactly like
the shipped ones. See [writing a reporter](writing-a-reporter.md#linking-to-what-it-opened).

## CI and local runs

**The three shipped reporters send nothing from your own machine unless you ask.** On a build agent,
registering them is all it takes. On a laptop the same suite never starts them, so a missing API key is
not an error there. Your local runs then stay out of the project's statistics. One line says what
happened, and it is not a warning:

```
[Precept] ReportPortal, Teams, AzureDevOps reporting is CI-only and this run is not on a build agent, so nothing is sent.
```

A run counts as CI when the agent's own variable is set: `TF_BUILD`, `GITHUB_ACTIONS`, `GITLAB_CI`,
`JENKINS_URL`, `TEAMCITY_VERSION`, `BUILDKITE` and the rest, or a `CI` that does not say `false`.
There is nothing to configure on the pipeline.

To report from your own machine, for example to check a card's layout or to fill a dashboard while
writing the integration, one key in `precept.local.json` brings them all in:

```json
{ "Reporting": { "CiOnly": false } }
```

`PRECEPT_REPORTING__CIONLY=false` does the same for a single run, and `Reporting:<Reporter>:CiOnly`
for a single reporter. From there the settings are ordinary settings again: a missing key *is* an
error, because you have just asked this machine to report.

The detection itself is a setting as well, at the top level rather than under `Reporting`.
`PRECEPT_ISCONTINUOUSINTEGRATION=true` makes a local run behave as a CI one throughout, and
`"IsContinuousIntegration": false` in an overlay takes an agent back out of it.

This is separate from the [environment](configuration.md#configuration), which says *what* is under test.
A pipeline and a developer can both run against staging with the same `precept.staging.json`, and only the
pipeline reports.

A reporter you write yourself is not CI-only unless it says so. A CSV file or a local dashboard
keeps working everywhere. Return `true` from `CiOnly`, or bind a setting to it, when it needs a
credential. `Reporting:CiOnly` overrides every reporter either way, in both directions.

Each reporter also keeps an `Enabled` flag of its own, for switching one off outright:

```json
{ "Reporting": { "ReportPortal": { "Enabled": false } } }
```

## What reporting costs a run

Reporting never holds up a test. Each reporter gets a bounded queue and a pump task of its own. Publishing a result is one small
record and a non-blocking write per reporter. A destination that takes two seconds to answer, or
has stopped answering altogether, delays no test and no other reporter.

Never blocking has consequences:

- **A queue that fills drops events.** Backpressure would mean a test thread waiting on somebody's
  web service. Drops are counted and reported at the end of the run, so a short report says it is
  short instead of looking complete. Raise `QueueCapacity`, or batch inside the reporter, as
  `Precept.Reporting.AzureDevOps` does.
- **A reporter that throws is contained.** The first failure is a warning. After `MaxFailures` of
  them the reporter is dropped for the rest of the run, so an endpoint that is down costs one
  message rather than one per test.
- **The run waits at the end, but not forever.** After the last test the queues are drained under
  `ShutdownTimeoutSeconds`, shared across all reporters. Whatever has not gone out by then is
  abandoned, and the run says so.

| Setting | Default | |
| --- | --- | --- |
| `Reporting:Enabled` | `true` | `false` builds no pipeline at all |
| `Reporting:CiOnly` | unset | overrides every reporter: `false` reports from anywhere, `true` from a build agent only |
| `Reporting:<Reporter>:CiOnly` | `true` for the shipped three | where that one reporter runs |
| `Reporting:QueueCapacity` | `4096` | events one reporter may have waiting |
| `Reporting:ShutdownTimeoutSeconds` | `60` | how long the run waits for reporters to flush |
| `Reporting:MaxFailures` | `10` | throws before a reporter is dropped |
| `Reporting:MaxTrackedFailures` | `100` | failures kept on `PreceptRunSummary.Failures` |

A run with no reporters registered, or with `Reporting:Enabled` set to `false`, constructs nothing
and starts no queue. Neither does a discovery request or `--list-tests`, so listing the tests in an
IDE never opens a launch or posts to a channel.

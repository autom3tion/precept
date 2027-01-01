# Running a Precept suite on Azure Pipelines

This page walks through running a Precept suite on Azure Pipelines. It comes with two YAML files
to copy into the repository that holds your tests:

| File | What it is |
| --- | --- |
| [`azure-pipelines.yml`](azure-pipelines.yml) | The entry pipeline. Its `parameters` block is what the **Run pipeline** dialog shows: environment, filter, parallelism, retries, which dashboards hear about the run. |
| [`templates/precept-test-job.yml`](templates/precept-test-job.yml) | One Precept run as a job. Restores, builds, installs browsers, runs the suite, publishes the TRX and the captured artifacts. |

They are split because the schedule, the triggers and the dialog belong to a pipeline, while the
run itself does not. A nightly, a per-release smoke check and an on-demand regression are three
entry files over one job template.

- [Before the first run](#before-the-first-run)
- [The run dialog](#the-run-dialog)
- [How a pipeline sets any Precept setting](#how-a-pipeline-sets-any-precept-setting)
- [Environments](#environments)
- [The two filters](#the-two-filters)
- [Parallelism and retries](#parallelism-and-retries)
- [Reporting](#reporting)
- [Azure DevOps test plans](#azure-devops-test-plans)
- [Results, attachments and exit codes](#results-attachments-and-exit-codes)
- [Scheduling a different configuration](#scheduling-a-different-configuration)
- [Gating a deployment on the suite](#gating-a-deployment-on-the-suite)
- [When it goes wrong](#when-it-goes-wrong)

## Before the first run

### The test project

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Precept.TestPlatform" Version="0.16.0" />
    <PackageReference Include="Precept.Reqnroll" Version="0.16.0" />
    <PackageReference Include="Precept.Web" Version="0.16.0" />
    <PackageReference Include="Precept.Api" Version="0.16.0" />

    <!-- Only for the reporters the suite actually uses. -->
    <PackageReference Include="Precept.Reporting.ReportPortal" Version="0.16.0" />
    <PackageReference Include="Precept.Reporting.Teams" Version="0.16.0" />
    <PackageReference Include="Precept.Reporting.AzureDevOps" Version="0.16.0" />
  </ItemGroup>

</Project>
```

### `global.json`

`dotnet test` on the .NET 10 SDK has to be told to drive Microsoft.Testing.Platform. The job
template runs `dotnet test` from the root of the checkout. The SDK reads `global.json` from the
directory the command is run in and upward, not from the project's directory, so this file has to
be at the repository root:

```json
{
  "test": { "runner": "Microsoft.Testing.Platform" }
}
```

Without it the run fails with *"Testing with VSTest target is no longer supported"*.

### The startup

Reporters are registered in code, once. Nothing in the pipeline turns them on. They are
[CI-only](reporting.md#ci-and-local-runs) by default. They run on the agent, because it sets `TF_BUILD`.
On a developer's machine they stay off, and ask for no credentials.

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

### `precept.json` and its overlays

Anything that is not a credential belongs in the repository. The environment overlays are what let
one pipeline serve five environments:

```
precept.json          the defaults, and the endpoints that never change
precept.dev.json
precept.test.json
precept.auto.json
precept.stage.json
precept.prod.json
```

```jsonc
// precept.json
{
  "Environment": "local",
  "MaxParallelism": 8,
  "RunTimeoutMinutes": 180,

  "Web":  { "Browser": "chromium", "Headless": true },
  "Api":  { "TimeoutMilliseconds": 30000 },

  "Reporting": {
    // Endpoints and project names, yes. Keys and webhook URLs, no — those come from the
    // variable group as PRECEPT_* variables.
    "ReportPortal": { "Endpoint": "https://rp.acme.com", "Project": "acme_regression" },
    "Teams":        { "Variant": "Pipeline", "NotifyOn": "FailureOrFlaky" },
    "AzureDevOps":  { "TestCaseTagPrefix": "tc:" }
  }
}
```

```jsonc
// precept.prod.json — production is read-only and has no test tenancy
{
  "Web": { "BaseUrl": "https://acme.com" },
  "Api": { "BaseUrl": "https://api.acme.com" },
  "Filter": {
    "Exclude": "destructive or seeded-data or @wip"
  }
}
```

`Precept.TestPlatform` copies `precept*.json` to the output directory on build, so there is no
`<None Update>` to write.

### The variable group

Create a variable group named `precept-secrets` (Pipelines → Library) holding the two credentials,
both marked secret:

| Variable | From |
| --- | --- |
| `reportPortalApiKey` | ReportPortal → your profile → API key |
| `teamsWebhookUrl` | the channel's **Workflows** connector |

A secret variable is not put into the environment automatically. That is why the job template has
an explicit `env:` mapping. If a name here does not match, the value arrives at the test process as
the literal string `$(reportPortalApiKey)`, and the reporter fails authenticating rather than
silently doing nothing.

### The Azure DevOps token

The Azure DevOps reporter uses the build's own token, so there is no third secret to create. Two
things have to be true:

1. The job must be allowed to see it. That is what
   `PRECEPT_REPORTING__AZUREDEVOPS__PERSONALACCESSTOKEN: $(System.AccessToken)` in the template
   does; on a classic pipeline it is the **Allow scripts to access the OAuth token** checkbox.
2. The build service identity, *"{Project} Build Service ({Organization})"*, needs test
   management rights on the project. Without them the run is created and the results are refused.

A personal access token with `Test Management (read & write)` works instead. You need one if the
results should be filed into a *different* project from the one running the pipeline. Add
`Work Items (read)` as well when the run is against a test plan; see
[test plans](#azure-devops-test-plans) for what it buys.

### One run that fails

Once the pipeline is in place, run it with a test that you know fails. The job should turn red, and
the published test results should show the failure with its attachments. A pipeline that has only ever
been green has not shown that it can report a failure.

## The run dialog

| Parameter | Reaches Precept as | Notes |
| --- | --- | --- |
| **Environment** | `--precept-environment` | Picks `precept.{env}.json` and `testdata.{env}.json`. |
| **Filter** | `--precept-filter` | Selects among the tests that exist. Must not start with `@`. |
| **Exclude** | `Filter:Exclude` | Removes tests before discovery. Blank leaves the overlay's own alone. |
| **Max parallelism** | `MaxParallelism` | `0` means the agent's processor count. |
| **Parallel scope** | `ParallelScope` | `Class` (default) or `Test`. |
| **Default retries** | `DefaultRetries` | Reruns, not runs. |
| **Per-test timeout** | `DefaultTimeoutMilliseconds` | The dialog asks for minutes; the template converts. `0`, the default, sets no per-test limit. |
| *(job timeout)* | `RunTimeoutMinutes` | Five minutes short of the job's `timeoutInMinutes`, so a hung suite is ended by Precept with a TRX and a report rather than by the agent with nothing. |
| **Browsers** | `Web:Browser` | One job per entry, run in parallel. |
| **Report to ReportPortal** | `Reporting:ReportPortal:Enabled` | |
| **ReportPortal launch mode** | `Reporting:ReportPortal:LaunchMode` | `DEBUG` keeps a run out of the project's statistics, which suits an experiment. |
| **Post to Teams** | `Reporting:Teams:Enabled` | |
| **Teams: which runs** | `Reporting:Teams:NotifyOn` | `Always`, `Failure`, `FailureOrFlaky`. |
| **Teams: card layout** | `Reporting:Teams:Variant` | `Summary` (default), `Compact`, `Detailed`, `Pipeline`. |
| **File against Azure DevOps** | `Reporting:AzureDevOps:Enabled` | |
| **Test plan id / suite id** | `Reporting:AzureDevOps:TestPlanId` / `TestSuiteId` | `0` means an unplanned run. |
| **Only mapped tests** | `Reporting:AzureDevOps:OnlyMappedTests` | |

Parameters are resolved at compile time in Azure Pipelines. That is why adding one is an edit to
`azure-pipelines.yml` and never to the template, and why a **scheduled** run cannot have its own.

## How a pipeline sets any Precept setting

The table above is not the limit. Every Precept setting can be set from a pipeline, because the
last source in the configuration chain is the environment:

```
precept.json  →  precept.{environment}.json  →  PRECEPT_* environment variables
```

The variable name is the configuration key with `:` written as `__`:

| Setting | Variable |
| --- | --- |
| `MaxParallelism` | `PRECEPT_MAXPARALLELISM` |
| `Web:Headless` | `PRECEPT_WEB__HEADLESS` |
| `Web:Video` | `PRECEPT_WEB__VIDEO` |
| `Api:BaseUrl` | `PRECEPT_API__BASEURL` |
| `Api:DefaultHeaders:X-Tenant` | `PRECEPT_API__DEFAULTHEADERS__X-TENANT` |
| `ConnectionStrings:Default` | `PRECEPT_CONNECTIONSTRINGS__DEFAULT` |
| `Filter:Include` | `PRECEPT_FILTER__INCLUDE` |
| `Reporting:CiOnly` | `PRECEPT_REPORTING__CIONLY` |
| `Reporting:ReportPortal:ApiKey` | `PRECEPT_REPORTING__REPORTPORTAL__APIKEY` |
| `Reporting:ReportPortal:Attributes:build` | `PRECEPT_REPORTING__REPORTPORTAL__ATTRIBUTES__BUILD` |
| `Reporting:Teams:WebhookUrl` | `PRECEPT_REPORTING__TEAMS__WEBHOOKURL` |
| `Reporting:Teams:Variant` | `PRECEPT_REPORTING__TEAMS__VARIANT` |
| `Reporting:Teams:Facts:Branch` | `PRECEPT_REPORTING__TEAMS__FACTS__BRANCH` |
| `Reporting:AzureDevOps:TestPlanId` | `PRECEPT_REPORTING__AZUREDEVOPS__TESTPLANID` |

That table is a selection. [Environment variables](environment-variables.md) is the complete list, with the default of every setting and what it does.

The rule holds for [settings of your own](configuration.md#your-own-settings) too. An `AuthSettings`
class bound to the `Auth` section reads `PRECEPT_AUTH__CLIENTSECRET`, which is how a client secret
reaches the suite from a variable group without ever being in the repository. For a dictionary, the
last segment is the key, so `ATTRIBUTES__BUILD` adds an attribute named `build`.

Two things are deliberately *not* settings, so they are not spelled this way. `--precept-environment`
and `--precept-filter` are command-line options, because they say what this run is rather than how
the suite behaves. `PRECEPT_ENVIRONMENT` does work as a fallback for the first. There is no
`PRECEPT_FILTER` for the second, and the name would be misleading if there were, because `Filter`
is the section holding `Filter:Include` and `Filter:Exclude`, which is the *other* filter.

**Do not name a variable of your own `PRECEPT_*`.** The settings loader strips the prefix and binds
everything after it as a configuration key. A variable with that prefix is read into the run whether you
meant it as a setting or not, and one that collides with a real key changes the run silently.

The job template keeps its own working variables (the filter it was handed, the project path, the TRX
file name) under `SUITE_*` for that reason, and only real settings are `PRECEPT_*`. Follow the
same split in anything you add.

**One trap.** An environment variable wins over the overlay whatever its value, and an empty string
is a value. Setting `PRECEPT_FILTER__EXCLUDE` to nothing does not mean "the pipeline has no
opinion". It means "this run excludes nothing", and it will bring back every test
`precept.prod.json` was keeping out. The job template sets that variable from inside the run
script, only when the parameter is non-blank, for exactly this reason. Take the same care with any
variable you add.

## Environments

The environment is resolved once per run, first source to say anything winning:

| | Source |
| --- | --- |
| 1 | `--precept-environment`, which the pipeline passes |
| 2 | `PRECEPT_ENVIRONMENT` |
| 3 | `DOTNET_ENVIRONMENT` |
| 4 | the build configuration, via the `PreceptEnvironment` MSBuild property |
| 5 | `"Environment"` in `precept.json` |
| 6 | `local` |

The pipeline uses source 1, so it is in charge whatever a developer's machine or the project file
says. A name with no overlay is not an error, but the run says so:

```
[Precept] Environment 'stage'. Filter excluded 5 of 233 tests.
[Precept] There is no 'precept.stag.json' beside the test binary, so the run is using
          'precept.json' alone.
```

Watch for that line the first time a new environment name is added to the parameter list. It is
what a typo looks like, and a suite quietly running on defaults against production is the failure
it exists to catch.

`Precept.TestData` follows the same name: `testdata.stage.json` overlays `testdata.json`.

**The environment does not say whether a run is on CI.** A pipeline and a developer can both run against
`stage` with the same overlay, and only the pipeline reports.
[`IsContinuousIntegration`](reporting.md#ci-and-local-runs) is the separate switch for that, and the agent
sets it by itself.

## The two filters

Both take the same expression language (`tag`, `name:` and `class:` operands, `and`/`or`/`not`,
parentheses, `*` and `?` wildcards, quoting for anything with spaces), and they do different jobs.

**`--precept-filter`** selects among the tests a run has. It is the *Filter* parameter, and it is
what "run the smoke pack against stage" means:

```
smoke and not slow
(@api or @web) and not @wip
name:*checkout* and tag:regression
class:*.PaymentTests
```

**`Filter:Include` / `Filter:Exclude`** decide which tests the run has at all. What they remove is
gone before discovery publishes anything: absent from the run, from the report and from a test
explorer's tree, not reported as skipped, and not reachable by the filter above. When a class
loses every test it had, its `[BeforeSuite]` and `[AfterSuite]` hooks never run either. That is the
environment's own policy, and it belongs in `precept.{environment}.json`. The *Exclude* parameter
is there for a one-off.

The leading `@` restriction is Microsoft.Testing.Platform's, not Precept's: a command-line argument
beginning with `@` is read as a response file name. Write `smoke and not @slow`, or wrap the whole
thing in parentheses. The job template refuses the value up front so the failure names the
parameter rather than a file nobody wrote.

## Parallelism and retries

`MaxParallelism` bounds how many units of work are in flight, and `ParallelScope` says what a unit is: a whole class by default, or a single test.

The default matters more than it looks. **The Reqnroll generator emits one class per `.feature`
file.** A suite of six features never runs more than six units at once, however high the limit, and the
run takes as long as its longest feature. Precept warns at the start of a run when the gap is large
enough to matter.

Setting the scope to `Test` schedules every scenario individually. What
you give up is ordering within a feature, and the classes that need it take `[NonParallelizable]`.
The full trade-off is on
[the execution model page](execution-model.md#why-a-high-maxparallelism-can-look-ignored).

Retries count **reruns**: `0` reruns nothing, and `2` means a test may run three times in all.
Only hard failures are rerun; a skip or an inconclusive verdict will not change. A test that was rerun keeps every attempt in its output, each headed by how that attempt ended. A
scenario that failed twice and passed on the third does not report one clean green run.

Turning retries up on a pipeline hides flakiness rather than fixing it. `FailureOrFlaky` on the
Teams card is the counterweight: the channel hears about a test that only passed on a rerun.

## Reporting

| Package | Sends |
| --- | --- |
| `Precept.Reporting.ReportPortal` | A launch per run, a suite per feature, a test item per scenario, with logs and captured files attached. |
| `Precept.Reporting.Teams` | One Adaptive Card at the end of a run, listing what failed. |
| `Precept.Reporting.AzureDevOps` | A test run whose results are filed against the Test Case work items the scenarios name. |

Reporting never touches the execution path. Each reporter gets a bounded queue and a pump task of
its own, so a hung dashboard delays no test and no other reporter. What it costs a run is one
record and a non-blocking write per test.

The ReportPortal launch description carries a link back to the Azure DevOps build, built from the
agent's own variables: `BUILD_BUILDID`, `SYSTEM_TEAMFOUNDATIONCOLLECTIONURI` and
`SYSTEM_TEAMPROJECT`. There is nothing to configure. A launch someone opened from a chat message
leads back to the pipeline that produced it.

To try a card's layout or fill a dashboard from your own machine, one key in `precept.local.json`
brings every reporter in: `{ "Reporting": { "CiOnly": false } }`. From there a missing API key *is*
an error, because you have just asked that machine to report.

## Azure DevOps test plans

The mapping from scenario to Test Case work item lives beside the scenario, in its title or in a
tag:

```gherkin
Scenario: [41207] A customer checks out with a stored card
```

```gherkin
@smoke @tc:41207
Scenario: A customer checks out with a stored card
```

Either files that result against Test Case 41207, which is what makes the work item show its own
latest automated outcome. A scenario covering two test cases names both and is reported against
each.

Setting **Test plan id** makes it a *planned* run. Azure DevOps then accepts a result only when it
names the **test point** it fills, which is a test case in a suite under a configuration. Precept
resolves those points from the ids the scenarios already carry, so there is no mapping file.

What a planned run cannot hold is a result that fills no slot. A test naming no work item, or naming one
with no point in the plan, is left out. That is not silent: the count and the reason go into the
run's comment:

```
Precept run 3f2a…, 240 tests against 'stage'. 12 test(s) named no Test Case work item and were
left out of this planned run. 3 result(s) named a Test Case with no test point in plan 412.
```

**Test suite id** names the branch of the plan the run is for: that suite and every suite below it.
Without one, the run covers the whole plan. A test case the branch holds in two suites, or under two
configurations, is two planned slots, and the scenario is reported into each.

Leave the plan at `0` if that is not what you want. An unplanned run still updates each Test Case's
latest automated outcome, and it keeps the unmapped tests.

A planned result also carries the test case's revision, and that is a *work item* read rather than
a test one. Precept asks, takes a refusal as the answer, and files revision 1 rather than failing
the run. Add `Work Items (read)` to the identity for the real number. Either way the run says which
it did.

## Results, attachments and exit codes

`--report-trx` is available in every suite that uses the generated entry point: the TRX writer is a
dependency of `Precept.TestPlatform`, so there is nothing to install for it. The file carries the declaring class, each test's categories, the lines it logged, and its failure split
into message and stack trace. The logged lines include the Gherkin step trace.

Recorded files (screenshots, Playwright traces, videos) are copied next to the `.trx` and listed as
`<ResultFile>` entries, which is what `publishRunAttachments: true` uploads. The template also
publishes the raw artifact directory as a pipeline artifact, because a Playwright trace is worth
downloading whole and opening in the trace viewer.

Exit codes worth knowing:

| Code | Means |
| --- | --- |
| 0 | Everything passed. |
| 2 | At least one test failed. |
| 8 | No test ran. |
| 10 | The run failed outside its tests: the suite was refused before it started, an `[AfterSuite]` or `AfterRunAsync` threw, or `--precept-tests-file` asked for a test that does not exist. The log says which. |

Code 8 is the one to think about. A filter that matches nothing, or an overlay `Filter` that
removes everything, produces it. It is right that it fails: a green run of zero tests is exactly
what a pipeline should never report as success. The template adds a message naming the filter,
since the platform's own message says only that nothing ran.

Add `--minimum-expected-tests 200` after the `--` for a suite whose size you know. It turns "the
filter quietly matched twelve of two hundred tests" into a failure as well.

## Scheduling a different configuration

A scheduled run takes the parameter *defaults* and nothing else, because Azure Pipelines has
nowhere to put per-schedule values. A nightly that needs a different configuration is therefore a
second entry file over the same job template. This is the whole file:

```yaml
# azure-pipelines.nightly.yml
trigger: none
pr: none

schedules:
  - cron: '0 2 * * *'
    displayName: Nightly full regression against stage
    branches:
      include: [main]
    always: true

variables:
  - group: precept-secrets

stages:
  - stage: Test
    jobs:
      - template: templates/precept-test-job.yml
        parameters:
          jobSuffix: nightly
          testProject: tests/Acme.Tests/Acme.Tests.csproj
          testProjectDirectory: tests/Acme.Tests
          environment: stage
          excludeFilter: 'wip'
          maxParallelism: 12
          parallelScope: Test
          defaultRetries: 1
          teamsNotifyOn: FailureOrFlaky
          testPlanId: 412
```

The same shape gives a per-PR smoke pipeline: `filter: 'smoke'`, `environment: dev`,
`reportPortal: false`, and a `pr:` trigger instead of a schedule.

## Gating a deployment on the suite

Put the test stage after the deployment stage and let the exit code do the work. A job that fails
fails the stage, and a stage that fails stops the ones after it:

```yaml
stages:
  - stage: DeployStage
    jobs: [ ... ]

  - stage: VerifyStage
    dependsOn: DeployStage
    jobs:
      - template: templates/precept-test-job.yml
        parameters:
          jobSuffix: smoke
          environment: stage
          filter: 'smoke'
          testProject: tests/Acme.Tests/Acme.Tests.csproj
          testProjectDirectory: tests/Acme.Tests

  - stage: DeployProd
    dependsOn: VerifyStage
    condition: succeeded()
    jobs: [ ... ]
```

For production, use an Azure DevOps **environment** with an approval check rather than a pipeline
parameter. A run against `prod` should be something a person signed off, not something anyone with
queue permission can select from a dropdown.

## When it goes wrong

| Symptom | Cause |
| --- | --- |
| *"Testing with VSTest target is no longer supported"* | No `global.json` with `"test": { "runner": "Microsoft.Testing.Platform" }`. |
| `--report-trx` is not a known option | A Precept.TestPlatform older than the release that made the TRX writer one of its dependencies. Upgrade, or reference `Microsoft.Testing.Extensions.TrxReport` in the test project. |
| The run fails opening a response file named after your tags | The filter starts with `@`. Drop the leading one or wrap the expression in parentheses. |
| Exit code 8, no tests ran | The filter matched nothing, or the overlay's `Filter` removed everything. |
| `[Precept] … reporting is CI-only and this run is not on a build agent` | Expected on a laptop. On an agent it means no CI variable was set, for example a container job without `TF_BUILD`. Set `PRECEPT_ISCONTINUOUSINTEGRATION=true`. |
| ReportPortal rejects the key | The variable group name or the variable name does not match, so the literal `$(reportPortalApiKey)` was sent. |
| Azure DevOps creates the run but refuses the results | The build service identity has no test management rights on the project. |
| A planned run is missing most of its tests | Those scenarios name no Test Case work item, or the plan holds no point for them under the suite the run names. The run's comment says which. |
| `MaxParallelism` looks ignored | One class per `.feature` file, so the suite has fewer units than the limit. Set `ParallelScope` to `Test`. |
| A test explorer or IDE ignores the environment | It has nowhere to type a runner argument. Use a build configuration bound to `PreceptEnvironment`, or `testconfig.json`. From a `.runsettings` file only the environment variables can be used, [passed to the run](environment-variables.md#variables-from-a-file). |
| Attachments missing from the TRX, artifact present on disk | The path went past 260 characters on a Windows agent. Keep `ArtifactDirectory` short; the template puts it under the agent temp directory. |
| Every scenario discovered twice | A `.feature` file under `bin` was globbed. Precept's targets drop those; check nothing re-added them. |

The rest of the documentation starts at [the introduction](index.md).

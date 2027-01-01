# Running

A Precept suite runs like any other .NET test project: with `dotnet test`, from an IDE's test explorer, or
as a program of its own. To run the whole suite:

```bash
dotnet test --project Checkout.Tests/Checkout.Tests.csproj
```

Or run the test binary directly to reach the platform's own command line:

```bash
dotnet run --project Checkout.Tests -- --list-tests
```

`dotnet test` needs a `global.json` that opts into the Microsoft.Testing.Platform runner. The SDK
reads that file from the directory the command is run in and upward, so it goes at the repository
root, not beside the project. See [Installing](installing.md#installing).

When a suite needs secrets that you keep in a `.runsettings` or `.env` file, or in the dashboard, pass
them with [`--precept-variables`](environment-variables.md#variables-from-a-file).

For a build agent, [Running a suite on CI](azure-devops.md) is a complete Azure Pipelines example.
It covers the environment, filters, parallelism, retries and each reporter, chosen from the
**Run pipeline** dialog, with the two YAML files to copy into your repository.

## Watching a run

To see tests start and finish, and read their logs while they run, start
[`precept-dashboard`](dashboard.md) before running the suite.

## HTML and TRX reports

With the generated entry point, `Precept.TestPlatform` includes both report writers. Use
`--report-html` for an interactive file you can open in a browser, `--report-trx` for a pipeline
that publishes test results, or both together. Neither file is written by default.

```bash
dotnet test --project Checkout.Tests/Checkout.Tests.csproj -- --report-html
dotnet run --project Checkout.Tests -- --report-html --report-html-filename checkout.html --report-trx
```

The runner prints the report paths at the end of the run. Use `--results-directory` to choose
the folder. The HTML report includes test logs and failure details. It lists screenshot paths
without embedding the images, so keep the [artifacts](artifacts-and-logging.md) when sharing a run. The file also holds your user
name, the machine name and the path of the test app, so check that before you send it outside your team.
Microsoft.Testing.Platform marks the HTML format and its options as experimental.

## When something goes wrong

Run the one test again, with everything it says:

```bash
dotnet run --project Checkout.Tests -- --precept-filter "name:*checkout*" --output Detailed --show-stdout All --report-trx
```

What a test logs, Gherkin steps included, belongs to the test and not to the console, so an ordinary
run does not show it. See [Artifacts and logging](artifacts-and-logging.md). Screenshots and traces
are in the test's own folder under `ArtifactDirectory`.

| Symptom | Likely cause |
| --- | --- |
| *"Testing with VSTest target is no longer supported"*, or `--project` is an unknown switch | `global.json` at the repository root does not name the runner. A copy beside the project is not read. See [Installing](installing.md#global.json). |
| *"Zero tests ran"* with exit code 10 | The suite was refused before it started, and `dotnet test` does not print why. `dotnet run --project <dir> -- --list-tests` does. |
| Every test passed, but the exit code is 10 | Something other than a test failed, and the console names it: an [`[AfterSuite]`](execution-model.md#execution-model) or [`AfterRunAsync`](startup.md#when-each-method-runs) that threw, or [an ID](filtering.md#test-ids-in-a-file) that no test has. |
| The build is green, but no test is found (exit code 8) | The filter matched nothing, or `Filter:Exclude` in `precept.json` [removed the tests](filtering.md#removing-tests-from-an-environment). If the tests are feature files, delete every `*.feature.cs` and build again. |
| The run tries to open a file named after your tag | The filter starts with `@`. See [Filtering](filtering.md#selecting-from-the-command-line). |
| Every scenario is listed twice | A `.feature` file under `bin` or `obj` is being compiled too. |
| A setting has no effect | Its module is [not registered](configuration.md#where-a-section-comes-from) in the startup class, another [overlay or variable](environments.md) wins, or the key is misspelt. An unknown key is never an error. |
| A `Reqnroll` setting works in `precept.json` but not in an overlay | It is read while the project builds. See [Configuring Reqnroll](writing-tests.md#configuring-reqnroll). |
| A password or a token is missing | A `.runsettings` or `.env` file is read only when you pass it with [`--precept-variables`](environment-variables.md#variables-from-a-file). |
| The run stops before any test starts, with an error about a hook or a test | Discovery is [strict](writing-tests.md#attributes): a hook has the wrong shape, a class has [two hooks of the same kind](writing-tests.md#attributes), a test or hook is [`async void`](upgrading.md#async-void-tests-and-hooks), or a test has parameters and no `[TestCase]`. |
| A scenario is pending instead of passed or failed | One of its steps has no step definition. [`MissingOrPendingStepsOutcome`](writing-tests.md#configuring-reqnroll) decides how that is reported. |
| Every test fails with the same exception | `BeforeRunAsync` [threw it](startup.md#when-each-method-runs). |
| Raising `MaxParallelism` changes nothing | A feature file is one class, and the tests of a class run one after another. See [why it can look ignored](execution-model.md#why-a-high-maxparallelism-can-look-ignored). |
| A test fails only when others run beside it | It shares something with another class. Fix that, or mark the class `[NonParallelizable]`. |
| A test passed, but its log shows a failure | It was [rerun](execution-model.md#retries). The log has a block for each attempt. |
| Tests fail because the run was over its time limit | Something hung until [`RunTimeoutMinutes`](execution-model.md#timeouts) ran out. Find that test before you raise the limit. |
| A reporter does nothing on your machine | Reporters [run on build agents only](reporting.md#ci-and-local-runs) unless you say otherwise. |

On Azure Pipelines, see also [what goes wrong there](azure-devops.md#when-it-goes-wrong). If you work
with a coding agent, the [MCP server](Precept.Mcp.md) looks for most of these causes in the project
itself.

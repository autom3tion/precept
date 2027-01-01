# The MCP server

`Precept.Mcp` answers a coding agent's questions about a test project. This page says where each answer comes from, and why.

## The shape of it

```mermaid
flowchart TD
    agent["<b>Coding agent</b>"]
    arguments["<b>ToolArguments</b><br/>checks the call first"]
    tools["<b>The tools</b><br/>all read-only"]
    framework[("<b>Precept's assemblies</b><br/>the server's own copy")]
    project[("<b>The project</b><br/>MSBuild, its files")]
    records[("<b>Run records</b><br/>PreceptRuns")]
    build[("<b>The built assembly</b><br/>as metadata")]

    agent --> arguments --> tools
    tools --> framework
    tools --> project
    tools --> records
    tools --> build
```

| Tool | What it reads, besides the project |
| --- | --- |
| `precept_explain_module`, `precept_explain_testdata` | Precept's assemblies |
| `precept_read_results`, `precept_validate_filter` | Run records |
| `precept_find_steps` | The built assembly |
| `precept_explain_secrets` | The dashboard's saved variables |
| `precept_explain_failure` | Only the text it is given, and no project |

The others, `precept_diagnose_project`, `precept_explain_environment` and `precept_explain_parallelism`, read the project alone.

Four rules hold the design together:

1. **The server never runs the project's code.** A tool that would need to answers from what is on disk.
2. **An answer comes from the real code**, never from a list restated by hand.
3. **A wrong answer costs an agent more than none.** What is not known is said, never guessed.
4. **Every tool is read-only.** `ReadOnly` is what lets a client call it without asking. `McpToolArgumentsTests` fails on a tool without it, so one that writes needs a decision first.

## Why it references every module

`ModuleCatalogue.Entries` holds the package descriptions, examples and types used for reflection. `ModuleTools` renders them for the caller. `ModuleCatalogue.SettingsSections` projects the same entries into the schema generator so a rendering change cannot change which sections it sees.

The server has a `ProjectReference` to every module, and reads its answers from those assemblies:

- **Settings** sections and their defaults, by reflection.
- **Assertions** a module adds: extension methods whose first parameter is a `Subject<T>`.
- **Test data** set naming and the built-in `{{token}}` names. `InternalsVisibleTo("Precept.Mcp")` on `Precept.TestData` is what reaches `TestDataStore.ConventionalSetName`.

A list restated by hand goes stale on the release that changes one of them, confidently. **Adding a module means adding it here too.**

`ArchitectureTests.ModuleCatalogue` checks both the server's project references and the headings returned by `precept_explain_module` against the packable libraries in `src`. It reads each project's `PackageId` because the Reqnroll project's name differs from the name a consumer installs.

`McpExampleTests` checks what cannot be reflected: it compiles every C# example and registration line, binds every settings example to its class, and looks up every documentation link. The examples are text, and several had come to name methods and keys that did not exist.

The server's copy is not necessarily the project's, so an answer about a project names the version behind it, through `PreceptVersions.Provenance`. `precept_validate_filter` names only the server's version, and `precept_read_results` and `precept_explain_failure` name none.

### What that costs `Precept.Mcp.csproj`

| Reference | What it brings along | What stops it |
| --- | --- | --- |
| `Precept.TestPlatform` | `Microsoft.Testing.Platform.MSBuild`, whose targets generate an entry point that collides with the server's top-level statements | `IsTestingPlatformApplication=false` |
| `Precept.Web` | Playwright's 127 MB driver. The server reads Playwright's assembly and never launches a browser. | `_PreceptDropPlaywrightDriver` drops it from the package |
| `Precept.Reqnroll.ReqnrollPlugin`, for `PreceptReqnrollSettings` | Reqnroll's targets, which would have the server globbing for feature files | `ExcludeAssets="build"` |

The last one is there because the plugin flows `Reqnroll.Tools.MsBuild.Generation` with `PrivateAssets="none"`, so that the *package* injects the code-behind generator into a consumer's build. The same flag carries the targets across a plain `ProjectReference` (verified with `-preprocess`). `tests/Precept.Tests` references the same pair the same way.

## Wrong arguments: `ToolArguments`

The SDK binds the arguments, and hides the message of an exception it did not expect. A missing argument is one: an agent that wrote `filter` for `expression` read only "An error occurred invoking", which it can do nothing with.

- **`ToolArguments` is a call filter that runs before the tool.** It compares the arguments with the tool's own schema and names what to correct.
- **An argument the tool does not have is mentioned only beside another problem**, because some clients add their own.

## Failures: `precept_explain_failure`

**A failure matches a pattern, never a single word.** This is the first tool an agent calls with a failure, and it passes whole console outputs.

It used to look for plain substrings. "10 tests failed" contained "0 tests" and was answered with feature files that compile to nothing. Any message with "attempt", "double" or "api key" in it got a framework cause too. So each signal is now a regular expression that is the symptom by itself.

**The runner's own errors are matched by their wording**, and `FailureLookupKnowsTheRunnersOwnErrors` takes the messages from the runner itself. A new error that stops a suite from starting needs an entry here and a line there.

**One cause can rule another out** (`Unless`). `dotnet test` hides why a suite was refused: it prints "Zero tests ran" and exit code 10. Without the exception that was answered as feature files that compile to nothing.

When you add a signal, add two things to `McpToolTests`:

- its wording, to `FailureLookupUnderstandsCommonWordings`
- an ordinary failure that comes close to it, to `FailureLookupIgnoresSharedWords`

## Results: `precept_read_results`

**Results are read from the run record, never from a run the server started.** Starting one would execute the project's code on an agent's word, and hold a tool call open for as long as a suite takes. The agent has a shell for it.

- **`PreceptRuns` is read through `RunRecord`**, the definition the run writes with.
- **It looks under every configuration in `bin`**, because MSBuild names only Debug's folder, and takes the newest by the header's start time.
- **A run of another project is left out**, here and in `precept_validate_filter`. Projects can share an output folder, and a neighbour's newer run was once answered as this project's. The header's project path decides, and the assembly when there is none. A path that differs only because the project was moved, or is reached through a link, still counts as the project's own (`IsOf`).
- **Logs come only for one named test**, to keep a summary short and because a log is the likeliest place for a secret.
- **A Playwright trace is not read, and its commands are printed.** Playwright's `trace` command shows it as text. `PlaywrightTrace` names the Node.js and `cli.js` in the app's own `.playwright` folder: that version recorded the trace, and `playwright.ps1` would need PowerShell. Running it from the server would execute the project's files, and the trace format changes between versions. Nothing is printed when a command could not work: no driver, one older than 1.61, or a deleted trace.
- **The server does not drive a browser.** Playwright's own MCP server does, and every tool here is read-only.
- **The dashboard's database is not read.** It has more history, but a run is in it only once a dashboard has found it.

Three cases would mislead in silence, so each has a verdict of its own:

| Case | What it means |
| --- | --- |
| The run is older than its own app's assembly | An old answer, the one an agent is most likely to misuse. Otherwise a fix is built, and the run before it is read as the verdict on it. |
| The header still says "running", with no process | A crash |
| A run of no tests | Not a pass |
| The header has a `Failure` | A run that failed outside its tests. Every test can have passed, and the process still exits with code 10. |

**"Run it" selects one test.** Each character of the name that a shell or the filter grammar would read becomes `?`. The class is used only for a name with no letter or digit, or with a line break. It was once used for every unusual name, and a title like `[1431228] A user can pay` ran its whole feature.

### Comparing two runs

`compareTo` is a parameter and not a tool of its own, so an agent has one place to ask about results. Tests are matched by ID.

- **Only a test that failed and now passes is called fixed.** The mistake a comparison invites is to read "not failing any more" as "fixed". A test that was skipped, or that a filter left out, has its own section, with the failed ones first.
- **"previous" is the run before the chosen one**, whatever it covered or however it ended. Skipping to a more suitable run would hide which one was used, so the answer names the run and warns about what makes the two unlike.

## Filters: `precept_validate_filter`

**A filter is matched against recorded tests.** `--list-tests` would be exact, but it executes the project's code. The project is an option.

- **It takes every run on disk, and each test's newest result**, because the newest run is often a filtered one.
- **The answer says what that leaves out.** With no run it says the matches are not known, never that there are none.
- **Each operand is also tried by itself.** The count alone does not show the usual mistake: `smoke and not slwo` selects a believable number of tests and excludes nothing. `TestFilterExpression.OperandsMatchingNone` does this, and is internal because only this tool needs it.

## Steps: `precept_find_steps`

**Steps are read as metadata and matched by Reqnroll.** The tool must not run the project, and must not have matching rules of its own: a cucumber expression, a method name or an enum parameter that it read differently from Reqnroll would be a wrong answer given with confidence.

Both hold because Reqnroll's `BindingSourceProcessor` takes a description of types, methods and attributes, not reflection objects. Its IDE extension needs the same.

```
the built assembly
  → MetadataLoadContext         loads no code, so not even an attribute's constructor runs
  → StepBindings                fills in the description
  → BindingSourceProcessor      Reqnroll's
  → StepDefinitionMatchService  Reqnroll's
```

The assembly is the newest build in any configuration. A source file newer than it is a warning: a step written since the build would otherwise be reported as missing, and written twice.

The constraints behind the details:

- **`Map` translates types.** A type read as metadata is not equal to `typeof(int)`, and Reqnroll compares with that. `Map` gives it the runtime's own type for the framework's and Reqnroll's types, and never looks up any other, because that would load the project.
- **`Converter` answers for enums itself**, and believes a `[TypeConverter]`. A project's enum stays a `RuntimeBindingType`, which is where Reqnroll looks for the enums an expression may name, and converting to one needs a loaded type.
- **An attribute derived from `[Given]` is reported as not read**, never skipped in silence. It passes its sentence to the base in code.
- **`Match` asks again for a lone candidate.** `GetBestMatch` calls one a match even when its arguments do not fit, because a run leaves that to the call.
- **One file is offered for each assembly name.** ASP.NET Core assemblies are often both beside the app and in the shared framework, and the context refuses the second.

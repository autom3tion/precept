# The MCP server

Why the server references every module and what that costs its project file, how a failure is matched to a cause, how wrong arguments are answered, where a run's results are read from, what a filter is matched against, and how steps are found without running the project.

## The MCP server answers out of the real code, so it references every module

`Precept.Mcp` has a `ProjectReference` to all of them — Core, TestPlatform, Api, Web, Screenplay, Data, Files, Grpc, Containers, TestData and the three reporters — and reads its answers from those assemblies: settings sections and their defaults by reflection, the assertions a module adds (extension methods whose first parameter is a `Subject<T>`), the test data set-naming convention and built-in `{{token}}` names (`InternalsVisibleTo("Precept.Mcp")` on `Precept.TestData` is what reaches `TestDataStore.ConventionalSetName`). A list restated by hand goes stale on the release that changes one of them, confidently. Every answer carries `PreceptVersions.Provenance`, because the server's copy is not necessarily the project's. Adding a module means adding it here too. Three consequences of the breadth, all in `Precept.Mcp.csproj`: `Precept.TestPlatform` brings `Microsoft.Testing.Platform.MSBuild`, whose targets generate an entry point that collides with the server's top-level statements (`IsTestingPlatformApplication=false` turns that off); `Precept.Web` brings Playwright's 127 MB driver through the project reference, dropped from the package by `_PreceptDropPlaywrightDriver` — the server reads Playwright's assembly and never launches a browser; and the reference to `Precept.Reqnroll.ReqnrollPlugin` (for `PreceptReqnrollSettings`) carries `ExcludeAssets="build"`, because the plugin flows `Reqnroll.Tools.MsBuild.Generation` with `PrivateAssets="none"` so the *package* injects the code-behind generator into a consumer's build — and that same flag carries Reqnroll's targets across a plain `ProjectReference` (verified with `-preprocess`), which would have the server globbing for feature files. `tests/Precept.Tests` references the same pair the same way.

## A failure matches a pattern, never a single word

`precept_explain_failure` is the first thing an agent calls with a failure, and it passes whole console outputs. It used to look for plain substrings, so "10 tests failed" contained "0 tests" and was answered with feature files that compile to nothing, and any message with "attempt", "double" or "api key" in it got a framework cause too. A wrong cause costs the agent more than none, so each signal is a regular expression that is the symptom by itself. When you add one, add its wording to `FailureLookupUnderstandsCommonWordings` and an ordinary failure that comes close to it to `FailureLookupIgnoresSharedWords`, both in `McpToolTests`.

## Wrong arguments are answered before the tool is invoked

The SDK binds the arguments, and hides the message of an exception it did not expect. A missing argument is one, so an agent that wrote `filter` for `expression` read only "An error occurred invoking", which it can do nothing with. `ToolArguments` is a call filter that compares the arguments with the tool's own schema and names what to correct. An argument the tool does not have is mentioned only beside another problem, because some clients add their own.

Every tool is marked `ReadOnly`, which is what lets a client call it without asking. `McpToolArgumentsTests` fails on one that is not, so a tool that writes needs a decision first.

## Results are read from the run record, never from a run the server started

`precept_read_results` reads `PreceptRuns` through `RunRecord`, the definition the run writes with. The server starts no run: that would execute the project's code on an agent's word and hold a tool call open for as long as a suite takes, and the agent has a shell for it. It looks under every configuration in `bin`, because MSBuild names only Debug's folder, and takes the newest by the header's start time. The answer an agent is most likely to misuse is an old one, so a run older than its own app's assembly says so: otherwise a fix is built and the run before it is read as the verdict on it. The other silent cases have a verdict of their own too: a header still "running" with no process is a crash, and a run of no tests is not a pass. Logs come only for one named test, to keep a summary short and because a log is the likeliest place for a secret. The dashboard's database is not read: it has more history, but a run is in it only once a dashboard has found it.

`compareTo` is a parameter and not a tool of its own, so an agent has one place to ask about results. Tests are matched by ID. The mistake a comparison invites is to read "not failing any more" as "fixed", so only a test that failed and now passes is called that: one that was skipped, or that a filter left out, has its own section, with the failed ones first. "previous" is the run before the chosen one, whatever it covered or however it ended. Skipping to a more suitable run would hide which one was used, so the answer names the run and warns about what makes the two unlike.

## A filter is matched against recorded tests, because listing them runs the project

`precept_validate_filter` takes the project as an option, and matches against what `PreceptRuns` recorded: `--list-tests` would be exact, but it executes the project's code. It takes every run on disk and each test's newest result, because the newest run is often a filtered one. The answer says what that leaves out, and with no run it says the matches are not known, never that there are none. The count alone does not show the usual mistake: `smoke and not slwo` selects a believable number of tests and excludes nothing. So each operand is also tried by itself, through `TestFilterExpression.OperandsMatchingNone`, which is internal because only this tool needs it.

## Steps are read as metadata and matched by Reqnroll

`precept_find_steps` must not run the project and must not have matching rules of its own: a cucumber expression, a method name or an enum parameter that it read differently from Reqnroll would be a wrong answer given with confidence. Both hold because Reqnroll's `BindingSourceProcessor` takes a description of types, methods and attributes, not reflection objects (its IDE extension needs the same). `StepBindings` fills that description from a `MetadataLoadContext`, which loads no code, so not even an attribute's constructor runs, and hands the result to Reqnroll's `StepDefinitionMatchService`. The constraints behind the details:

- A type read as metadata is not equal to `typeof(int)`, and Reqnroll compares with that. `Map` gives it the runtime's own type for the framework's and Reqnroll's types, and never looks up any other, because that would load the project.
- A project's enum stays a `RuntimeBindingType`, which is where Reqnroll looks for the enums an expression may name. Converting to one needs a loaded type, so `Converter` answers for enums itself, and believes a `[TypeConverter]`.
- An attribute derived from `[Given]` passes its sentence to the base in code. It is reported as not read, never skipped in silence.
- `GetBestMatch` calls a lone candidate a match even when its arguments do not fit, because a run leaves that to the call. `Match` asks again for that one definition.
- One file is offered for each assembly name. ASP.NET Core assemblies are often both beside the app and in the shared framework, and the context refuses the second.

The assembly is the newest build in any configuration, and a source file newer than it is a warning: a step written since the build would otherwise be reported as missing, and written twice.

# Dashboard Projects Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Give the dashboard a **Projects** tab. It lists every local Precept project as a card, opens one full screen with its suites and tests, and runs one test, one suite, or all of them in an environment you pick, with live status in place.

**Architecture:**
- **Shared project code.** The MCP server's project-reading code moves into `Precept.Tooling`, a shared library that is not packaged. The dashboard and the MCP server both use it.
- **Two new runner options.** `--precept-list-json` writes the discovered tests as JSON. `--precept-tests` selects tests by ID.
- **`hello` learns where a run came from:** its `projectPath` and its `launchId`.
- **New dashboard parts:**
  - `ProjectCatalog`: folders, cards, and persistence to disk.
  - `TestLister`: build, then list.
  - `RunLauncher`: build, then start the app; stop it; capture its output.
- **The page** gets tabs, a Projects grid, and a project view. The page itself now needs a key.

**Tech Stack:** .NET 10, Microsoft.Testing.Platform, ASP.NET Core (Kestrel, WebSockets), `System.Diagnostics.Process`, and plain HTML/CSS/JS.

**Spec:** `docs/superpowers/specs/2026-09-23-dashboard-projects-design.md`

## Global Constraints

- **Branch.** Work on `feat/live-dashboard`. Push only when the user asks. Never touch `main`.
- **Protocol.** `DashboardProtocol.Version` stays 1. `hello` gains `projectPath` and `launchId`, and older peers ignore both.
- **Page key.** A random key is made at startup and opened as `http://127.0.0.1:<port>/?key=<key>`. It is turned into an `HttpOnly`, `SameSite=Strict` cookie, and `/ui` and every `/api` route require that cookie. The key is also stored in `dashboard.json`, which stays owner-only.
- **No paths or command lines in commands,** except **+ Folder**.
  - A run names a project ID from the catalog, and a class name or test IDs from that project's listing.
  - The environment must be one of that project's environments.
  - The server builds every argument itself.
- **Building needs a click.** A build, which runs the project's own MSBuild code, happens only when a project is opened or a run is started. Scanning only reads files.
- **Exact values from the spec:**
  - Scanning skips `bin`, `obj`, `.git`, `node_modules` and hidden folders, goes at most 8 levels deep, and stops at 500 candidates per folder.
  - MSBuild inspection runs 2 at a time.
  - Output keeps 5,000 lines.
  - The build is limited to 10 minutes and the listing to 2 minutes.
  - One run per project.
  - The catalog lives at `dashboard-projects.json`, beside `dashboard.json` (normally `~/.precept/`), owner-only.
- **Launch command:**
  ```
  dotnet <TargetPath> [--precept-environment <env>] [--precept-filter "class:<ClassName>" | --precept-tests <file>] --results-directory <project>/TestResults
  ```
  run in the project folder, with `PRECEPT_DASHBOARD_LAUNCH=<launch id>` and `PRECEPT_DASHBOARD_FILE=<this dashboard's address file>`.
- **Listing command:** `dotnet <TargetPath> --list-tests --precept-list-json <file>`. Older Precept falls back to `--list-tests` alone, names only.
- **The page writes test-provided text only with `textContent`**, through `el()`. The CSP stays as it is, with scripts allowed only from `'self'`.
- **Framework tests** use the `Check` helper (`tests/Precept.Tests/Assert.cs`), never Precept's own assertions. They are written as `[TestSuite("…")]`, `[TestCategory("unit")]`, `[Test("sentence")]`.
- **Build settings.** `TreatWarningsAsErrors`, `Nullable` and `GenerateDocumentationFile` are on. Package versions go in `Directory.Packages.props` only.
- **Comments** explain why, never what. Match the surrounding code.
- **`docs/site` style:**
  - Plain, short sentences.
  - What it is, then how to use it.
  - Tables and lists over long paragraphs.
  - No chains of em-dashes.
  - Headings unchanged.
  - Written for package consumers.
- **Commits.** One conventional commit per task. End the message with a blank line, then a `Co-Authored-By:` trailer naming the model that wrote it.
- **Commands.**
  - A subset: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*X"`.
  - The full suite: `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj`.
  - `--treenode-filter` is unavailable.

## Review Focus

1. **A folder scan pointed at a big tree (`~`).** It must stop at the limits with a note, never hang the dashboard, and never follow symlinks into loops. Pinned in Task 5.
2. **A project that fails to build, or whose Precept is older than `--precept-list-json`.** The view shows why, keeps the last good list, and never shows an empty project without explaining it. Pinned in Task 8.
3. **Stop during the build, or during the run.** Every process started for the project ends, browsers included. The project can run again at once. Pinned in Task 10 by a real-process test.
4. **A request without the page key,** from another local user, a script, or a stale tab. It is refused on `/ui` and `/api`, while `/runs` works as before. Pinned in Task 4.
5. **A command naming something that isn't in the catalog or listing:** a project ID, an environment, a class, or a test ID. It is refused, and nothing is started. Pinned in Task 10.

---

## File Structure

| File | Responsibility |
|---|---|
| `src/Precept.Tooling/Precept.Tooling.csproj` (create) | The shared, unpackaged library. |
| `src/Precept.Tooling/Projects/{ProjectContext,ProjectEvaluation,EnvironmentResolution,PreceptVersions}.cs` (moved from `src/Precept.Mcp/Projects`) | Reading a project through MSBuild. |
| `src/Precept.Mcp/Projects/TestDataLayout.cs` (stays) | MCP-only. It depends on `Precept.TestData`. |
| `src/Precept.TestPlatform/PreceptCommandLineProvider.cs` (modify) | The `precept-list-json` and `precept-tests` options. |
| `src/Precept.TestPlatform/Discovery/PreceptTestListing.cs` (create) | The JSON listing. |
| `src/Precept.TestPlatform/PreceptTestFramework.cs` (modify) | Write the listing on discovery, and select tests by ID. |
| `src/Precept.TestPlatform/build/Precept.TestPlatform.targets` (modify) | The `Precept.ProjectPath` runtime property. |
| `src/Precept.TestPlatform/Dashboard/RunOrigin.cs` (create) | `projectPath` (property or walk-up) and `launchId`. |
| `src/Precept.Core/Dashboard/DashboardMessages.cs`, `DashboardAddress.cs` (modify) | `hello` fields, and `DashboardAddress.Key`. |
| `src/Precept.Dashboard/PageKey.cs` (create) | Cookie issue and check. |
| `src/Precept.Dashboard/Projects/ProjectCatalog.cs`, `CatalogFile.cs`, `ProjectScanner.cs`, `ProjectInspector.cs` (create) | Folders, projects, persistence, scanning, inspection. |
| `src/Precept.Dashboard/Projects/IProcessRunner.cs`, `ProcessRunner.cs` (create) | Starting processes, reading their output, killing the tree. |
| `src/Precept.Dashboard/Projects/TestLister.cs` (create) | Build, then list. |
| `src/Precept.Dashboard/Projects/RunLauncher.cs` (create) | Build, then run; stop; output. |
| `src/Precept.Dashboard/Projects/ProjectsHub.cs` (create) | Page commands and messages for projects. `UiHub` delegates to it. |
| `src/Precept.Dashboard/{DashboardServer,RunEndpoint,UiHub,UiMessages,StaticAssets,DashboardCommand}.cs` (modify) | Wiring. |
| `src/Precept.Dashboard/wwwroot/index.html`, `app.js`, `app.css` (modify), `projects.js` (create) | Tabs, router, Projects grid, project view. |
| `eng/dashboard-benchmark/Viewer/Program.cs` (modify) | Send the page key. |
| Docs | `dashboard.md`, `filtering.md`, the package README, `CLAUDE.md`, the skill, and the spec's status line. |

---

## Delivery step 1: groundwork

### Task 1: `Precept.Tooling`, the MCP server's project code, shared

**Files:**
- Create: `src/Precept.Tooling/Precept.Tooling.csproj`, `src/Precept.Tooling/AssemblyInfo.cs`
- Move (with `git mv`): `src/Precept.Mcp/Projects/ProjectContext.cs`, `ProjectEvaluation.cs`, `EnvironmentResolution.cs` and `PreceptVersions.cs`, all into `src/Precept.Tooling/Projects/`
- Modify: `src/Precept.Mcp/Precept.Mcp.csproj`, `Precept.slnx`, `tests/Precept.Tests/Precept.Tests.csproj`, and every file that has `using Precept.Mcp.Projects;` (`src/Precept.Mcp/Tools/*.cs`, `src/Precept.Mcp/Diagnostics/ProjectDiagnostics.cs`, `src/Precept.Mcp/Projects/TestDataLayout.cs`, `tests/Precept.Tests/McpProject.cs`, `McpDiagnosticsTests.cs`, `McpToolTests.cs`)
- Test: the existing MCP tests, plus a new check in `tests/Precept.Tests/McpDiagnosticsTests.cs` or a new `ToolingTests.cs`

**Interfaces:**
- Produces: namespace `Precept.Tooling.Projects`, with the same internal types and members as before: `ProjectContext`, `ProjectEvaluation`, `ProjectEvaluator`, `MsBuildEvaluator`, `EnvironmentCandidate`, `EnvironmentResolution`, `ProjectVersion` and `PreceptVersions`.
- `MsBuildEvaluator.PropertyNames` gains `"TargetPath"` and `"TargetFrameworks"`.
- `ProjectContext` gains:
  - `public string TargetPath => Property("TargetPath");`
  - `public IReadOnlyList<string> TargetFrameworks`: the `;`-split `TargetFrameworks`, else `[TargetFramework]`, with empty entries dropped.

- [ ] **Step 1: Create the project**

`src/Precept.Tooling/Precept.Tooling.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <RootNamespace>Precept.Tooling</RootNamespace>
    <!--
      Shared by the two tools, precept-mcp and precept-dashboard, and carried inside each tool
      package as a referenced assembly. It is never a package of its own: nothing outside those
      tools should build on it.
    -->
    <IsPackable>false</IsPackable>
  </PropertyGroup>

  <ItemGroup>
    <ProjectReference Include="../Precept.Core/Precept.Core.csproj" />
  </ItemGroup>

</Project>
```

`src/Precept.Tooling/AssemblyInfo.cs`:

```csharp
using System.Runtime.CompilerServices;

// Everything here is internal: the two tools are its only consumers, and the framework's own suite tests it.
[assembly: InternalsVisibleTo("Precept.Mcp")]
[assembly: InternalsVisibleTo("Precept.Dashboard")]
[assembly: InternalsVisibleTo("Precept.Tests")]
```

Add the project to `Precept.slnx` next to `Precept.Mcp`. Add `<ProjectReference Include="../Precept.Tooling/Precept.Tooling.csproj" />` to `Precept.Mcp.csproj`. Add `<ProjectReference Include="../../src/Precept.Tooling/Precept.Tooling.csproj" />` to `tests/Precept.Tests/Precept.Tests.csproj`.

- [ ] **Step 2: Move the four files and change their namespace**

```bash
mkdir -p src/Precept.Tooling/Projects
git mv src/Precept.Mcp/Projects/ProjectContext.cs src/Precept.Mcp/Projects/ProjectEvaluation.cs \
       src/Precept.Mcp/Projects/EnvironmentResolution.cs src/Precept.Mcp/Projects/PreceptVersions.cs \
       src/Precept.Tooling/Projects/
```

Change `namespace Precept.Mcp.Projects;` to `namespace Precept.Tooling.Projects;` in the four moved files. Add `using Precept.Tooling.Projects;` wherever these types are used: the Tools, Diagnostics and `TestDataLayout` files, and the three test files. Keep `using Precept.Mcp.Projects;` where `TestDataLayout` is used.

If a moved file refers to a type still in `Precept.Mcp`, report it. Do not move that type too. `PreceptVersions.Provenance` builds its text from `Server`, which reads `Precept.Core`'s assembly, so it should need nothing from the MCP server.

- [ ] **Step 3: Add the two properties, with a test**

Append this to the test class that already covers `ProjectContext` through `McpProject`, or create `tests/Precept.Tests/ToolingTests.cs` with `[TestSuite("Tooling")]`:

```csharp
[Test("A project's built app and target frameworks come from MSBuild")]
public async Task TargetPathAndFrameworks()
{
    using var project = new McpProject()
        .Property("TargetPath", "/src/Consumer/bin/Debug/net10.0/Consumer.dll")
        .Property("TargetFrameworks", "net10.0;net9.0");

    var context = await project.LoadAsync();

    Check.Equal("/src/Consumer/bin/Debug/net10.0/Consumer.dll", context.TargetPath, "the app to run");
    Check.Equal("net10.0,net9.0", string.Join(",", context.TargetFrameworks), "every framework, in order");
}
```

`McpProject.Property(name, value)` sets an evaluated property; check its exact signature in `tests/Precept.Tests/McpProject.cs` and adapt. Then add `"TargetPath"` and `"TargetFrameworks"` to `MsBuildEvaluator.PropertyNames`, and the two members to `ProjectContext`:

```csharp
/// <summary>The built app, as MSBuild names it: what the dashboard runs to list and execute tests.</summary>
public string TargetPath => Property("TargetPath");

/// <summary>The frameworks the project builds for, in the order the project lists them.</summary>
public IReadOnlyList<string> TargetFrameworks
{
    get
    {
        var many = Property("TargetFrameworks");
        var list = (many.Length > 0 ? many : Property("TargetFramework"))
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return list;
    }
}
```

- [ ] **Step 4: Build and test**

Run:
- `dotnet build Precept.slnx`
- `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*Mcp*"`
- the new test
- the full suite once
- `eng/verify-packages.sh`, which proves the `precept-mcp` tool package still carries what it needs

Expected: all pass.

- [ ] **Step 5: Commit**

```bash
git add -A src/Precept.Tooling src/Precept.Mcp tests/Precept.Tests Precept.slnx
git commit -m "refactor: move the MCP server's project reading into a shared Precept.Tooling library"
```

---

### Task 2: `--precept-list-json` and `--precept-tests`

**Files:**
- Create: `src/Precept.TestPlatform/Discovery/PreceptTestListing.cs`
- Modify: `src/Precept.TestPlatform/PreceptCommandLineProvider.cs`, `src/Precept.TestPlatform/PreceptTestApplication.cs`, `src/Precept.TestPlatform/PreceptTestFramework.cs`
- Test: `tests/Precept.Tests/TestListingTests.cs` (new)

**Interfaces:**
- Produces:
  - `PreceptCommandLineProvider.ListJsonOption = "precept-list-json"` and `TestsOption = "precept-tests"`, each `ArgumentArity.ExactlyOne`.
  - `internal static string? ReadListJson(ICommandLineOptions options)`.
  - `internal static IReadOnlySet<string>? ReadTests(ICommandLineOptions options)`, which reads the file with one ID per line, trims each line and skips blank ones.
  - `internal static class PreceptTestListing`:
    - `public static ListedTest From(PreceptTestCase test)`
    - `public static void Write(string path, IEnumerable<PreceptTestCase> tests)`
    - `public static IReadOnlyList<ListedTest> Read(string path)`, for the dashboard and for tests
  - `internal sealed record ListedTest(string Id, string Name, string Suite, string ClassName, IReadOnlyList<string> Tags, string? File, int? Line, int MaxAttempts)`
  - `internal sealed record TestListingFile(string PreceptVersion, IReadOnlyList<ListedTest> Tests)`

**Rules:**
- `--precept-list-json` has an effect only on a discovery request (`--list-tests`). `DiscoverAsync` writes the file with the tests it publishes: after the `Filter` section and after `--precept-filter`, so the list matches what would run.
- `--precept-tests` is applied in `Filter(...)` together with `--precept-filter`, as an AND. An ID that is not in the file excludes that test.
- Validation:
  - `precept-list-json`: the argument must not be blank, and its folder must exist.
  - `precept-tests`: the file must exist.
- Both options are listed in `--help`, with descriptions in the style of the existing two.
- The JSON uses camel case (`JsonSerializerDefaults.Web`) and is indented. `File` is relative to the project folder when it lies under it, and absolute otherwise. `PreceptVersion` is `Precept.Core`'s informational version, with anything after `+` removed.
- Mapping:
  - `Id` is `PreceptTestCase.Uid` and `Name` is `DisplayName`.
  - `Suite` is `DeclaringClass.SuiteName`.
  - `ClassName` is `DeclaringClass.Type.FullName`.
  - `Tags` is `Categories`.
  - `File` and `Line` are `SourceFile` and `SourceLine`.
  - `MaxAttempts` is `MaxAttempts`.

  Check each property's exact name in `src/Precept.TestPlatform/Discovery/PreceptTestModel.cs`.

- [ ] **Step 1: Write the failing tests** (`TestListingTests.cs`)

```csharp
using Precept.TestPlatform.Discovery;
using Precept.Tests.Fixtures;

namespace Precept.Tests;

[TestSuite("Test listing")]
[TestCategory("unit")]
public class TestListingTests
{
    private static readonly PreceptSettings Settings = new() { IsContinuousIntegration = false };

    private static IReadOnlyList<PreceptTestCase> Tests() =>
        [.. PreceptTestDiscoverer.Discover(typeof(BasicFixture).Assembly, Settings)
            .SelectMany(c => c.Tests)
            .Where(t => t.DeclaringClass.Type == typeof(BasicFixture))];

    [Test("A listed test carries what the dashboard shows and selects by")]
    public void ListedTestFields()
    {
        var test = Tests().First();

        var listed = PreceptTestListing.From(test);

        Check.Equal(test.Uid, listed.Id, "the id the run reports");
        Check.Equal(test.DisplayName, listed.Name, "the name");
        Check.Equal(typeof(BasicFixture).FullName!, listed.ClassName, "the class a suite filter names");
        Check.Equal(test.DeclaringClass.SuiteName, listed.Suite, "the suite");
        Check.Equal(test.MaxAttempts, listed.MaxAttempts, "attempts, not retries");
    }

    [Test("A listing round-trips through its file")]
    public void ListingRoundTrips()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("precept-list").FullName, "tests.json");

        PreceptTestListing.Write(path, Tests());
        var read = PreceptTestListing.Read(path);

        Check.Equal(Tests().Count, read.Count, "every test");
        Check.Contains("\"preceptVersion\"", File.ReadAllText(path), "and the version it was listed by");
    }

    [Test("An ids file selects exactly those tests")]
    public void IdsSelect()
    {
        var tests = Tests();
        var ids = new HashSet<string>(StringComparer.Ordinal) { tests[0].Uid };

        var kept = tests.Where(t => PreceptTestListing.Selected(t, ids)).ToArray();

        Check.Equal(1, kept.Length, "one id, one test");
        Check.True(tests.All(t => PreceptTestListing.Selected(t, null)), "no file selects everything");
    }
}
```

`BasicFixture` and its namespace live in `tests/Precept.Tests.Fixtures`; check the `using` that `DiscoveryTests.cs` uses and copy it. Add `public static bool Selected(PreceptTestCase test, IReadOnlySet<string>? ids) => ids is null || ids.Contains(test.Uid);` to `PreceptTestListing`. `Filter(...)` uses it too.

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*TestListingTests"`
Expected: build error. `PreceptTestListing` does not exist.

- [ ] **Step 3: Implement `PreceptTestListing`**

```csharp
using System.Reflection;
using System.Text.Json;

namespace Precept.TestPlatform.Discovery;

internal sealed record ListedTest(string Id, string Name, string Suite, string ClassName, IReadOnlyList<string> Tags, string? File, int? Line, int MaxAttempts);

internal sealed record TestListingFile(string PreceptVersion, IReadOnlyList<ListedTest> Tests);

/// <summary>
/// The discovered tests as a file, for tools that show a suite without running it — the dashboard's
/// project view. Written from the same discovery a run makes, so what it lists is what would run.
/// </summary>
internal static class PreceptTestListing
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static ListedTest From(PreceptTestCase test) => new(
        test.Uid,
        test.DisplayName,
        test.DeclaringClass.SuiteName,
        test.DeclaringClass.Type.FullName ?? test.DeclaringClass.Type.Name,
        [.. test.Categories],
        test.SourceFile,
        test.SourceLine,
        test.MaxAttempts);

    public static bool Selected(PreceptTestCase test, IReadOnlySet<string>? ids) => ids is null || ids.Contains(test.Uid);

    public static void Write(string path, IEnumerable<PreceptTestCase> tests)
    {
        var version = typeof(PreceptSettings).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        var file = new TestListingFile(plus < 0 ? version : version[..plus], [.. tests.Select(From)]);
        File.WriteAllText(path, JsonSerializer.Serialize(file, Json));
    }

    public static IReadOnlyList<ListedTest> Read(string path) =>
        JsonSerializer.Deserialize<TestListingFile>(File.ReadAllText(path), Json)?.Tests ?? [];
}
```

Adjust the property names to match `PreceptTestModel.cs`. If `SourceLine` is not `int?`, convert it. `File` stays as discovery gives it; the dashboard makes it relative.

- [ ] **Step 4: Wire the options**

- In `PreceptCommandLineProvider`, add:
  - the two constants;
  - the two `CommandLineOption`s in `GetCommandLineOptions()`, with descriptions:
    - `precept-list-json`: "With --list-tests, also write the listed tests as JSON to this file (id, name, suite, class, tags, source, attempts)."
    - `precept-tests`: "Run only the tests whose ids are listed in this file, one per line. Combines with --precept-filter."
  - validation in `ValidateOptionArgumentsAsync`, following the pattern of the existing checks;
  - `ReadListJson` and `ReadTests`, following the pattern of `ReadFilter`.
- Pass both values from `PreceptTestApplication`'s factory into the `PreceptTestFramework` constructor as new parameters: `string? listJsonPath` and `IReadOnlySet<string>? selectedIds`. Store them in fields.
- In `Filter(...)`, add `&& PreceptTestListing.Selected(t, _selectedIds)` next to the `_commandLineFilter` check.
- In `DiscoverAsync`, after it has computed the tests it publishes, add:

```csharp
if (_listJsonPath is not null)
{
    // Written from exactly the tests published above, so a tool reading the file and a tool reading
    // the platform's discovery see the same suite.
    PreceptTestListing.Write(_listJsonPath, published);
}
```

Name `published` after whatever `DiscoverAsync`'s local is actually called.

- [ ] **Step 5: Check it end to end on the sample, by hand**

Run:

```bash
dotnet build samples/Precept.Sample.Tests
samples/Precept.Sample.Tests/bin/Debug/net10.0/Precept.Sample.Tests --list-tests --precept-list-json /tmp/sample-tests.json
head -c 600 /tmp/sample-tests.json
```

Expected:
- exit 0;
- a JSON file with `preceptVersion` and `tests` entries that have `suite` and `className`.

Then pick one test's ID, write it to `/tmp/ids.txt`, and run `…/Precept.Sample.Tests --precept-tests /tmp/ids.txt`. Expected: exactly one test runs. Put both outputs in the report.

- [ ] **Step 6: Tests and full suite**

Run the `TestListingTests` class and the full suite.

- [ ] **Step 7: Commit**

```bash
git add src/Precept.TestPlatform tests/Precept.Tests/TestListingTests.cs
git commit -m "feat: --precept-list-json writes the discovered tests, and --precept-tests selects tests by id"
```

---

### Task 3: A run says which project it came from, and which launch

**Files:**
- Create: `src/Precept.TestPlatform/Dashboard/RunOrigin.cs`
- Modify: `src/Precept.TestPlatform/build/Precept.TestPlatform.targets`, `src/Precept.Core/Dashboard/DashboardMessages.cs` (`HelloMessage`), `src/Precept.TestPlatform/Dashboard/DashboardFeed.cs` (`Create`)
- Modify: `samples/Precept.Sample.Tests/Precept.Sample.Tests.csproj` and `tests/Precept.Tests/Precept.Tests.csproj`. Both are `ProjectReference` consumers and spell out what the package's targets do, so add the same property to both.
- Test: `tests/Precept.Tests/RunOriginTests.cs` (new)

**Interfaces:**
- Produces:
  - `HelloMessage.ProjectPath : string` (default `""`) and `HelloMessage.LaunchId : string` (default `""`).
  - `internal static class RunOrigin`:
    - `public const string ProjectPathProperty = "Precept.ProjectPath"`
    - `public const string LaunchVariable = "PRECEPT_DASHBOARD_LAUNCH"`
    - `public static string ProjectPath(Func<string, object?>? getData = null, string? baseDirectory = null)`
    - `public static string LaunchId(Func<string, string?>? variable = null)`

**Rules:**
- **`ProjectPath`** returns the first of these that applies:
  1. `AppContext.GetData("Precept.ProjectPath")`, when it is a non-blank string whose file exists;
  2. else, walking up from `AppContext.BaseDirectory`, at most 6 levels, the first folder with exactly one `*.csproj`, returned as that file's full path;
  3. else `""`.
- **`LaunchId`** is the trimmed variable, or `""`.
- **Targets.** In `Precept.TestPlatform.targets`, next to the `Precept.Environment` item, add an item without a condition:

```xml
<!--
  Where the run came from, for the local dashboard: it lists the project as a card and knows which
  project a run belongs to. Always written; the project path is always known at build time.
-->
<ItemGroup>
  <RuntimeHostConfigurationOption Include="Precept.ProjectPath"
                                  Value="$(MSBuildProjectFullPath)"
                                  Visible="false" />
</ItemGroup>
```

  Add the same `ItemGroup` to the sample's and the test project's csproj, with a comment in the style of the existing "spelled out here because a ProjectReference does not flow build assets" comments.

- [ ] **Step 1: Write the failing tests** (`RunOriginTests.cs`)

```csharp
using Precept.TestPlatform.Dashboard;

namespace Precept.Tests;

[TestSuite("Run origin")]
[TestCategory("unit")]
public class RunOriginTests
{
    [Test("The project path the build recorded is used when its file exists")]
    public void BuildPropertyWins()
    {
        var dir = Directory.CreateTempSubdirectory("precept-origin");
        var project = Path.Combine(dir.FullName, "Acme.Tests.csproj");
        File.WriteAllText(project, "<Project />");

        var path = RunOrigin.ProjectPath(name => name == RunOrigin.ProjectPathProperty ? project : null, "/nowhere");

        Check.Equal(project, path, "the recorded path");
    }

    [Test("Without the property, the run finds its project above its output folder")]
    public void WalkUpFindsProject()
    {
        var dir = Directory.CreateTempSubdirectory("precept-origin");
        var project = Path.Combine(dir.FullName, "Acme.Tests.csproj");
        File.WriteAllText(project, "<Project />");
        var output = Directory.CreateDirectory(Path.Combine(dir.FullName, "bin", "Debug", "net10.0")).FullName;

        Check.Equal(project, RunOrigin.ProjectPath(_ => null, output), "found by walking up");
    }

    [Test("A folder with two project files is not guessed at")]
    public void AmbiguousFolderIsSkipped()
    {
        var dir = Directory.CreateTempSubdirectory("precept-origin");
        File.WriteAllText(Path.Combine(dir.FullName, "A.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(dir.FullName, "B.csproj"), "<Project />");
        var output = Directory.CreateDirectory(Path.Combine(dir.FullName, "bin")).FullName;

        Check.Equal("", RunOrigin.ProjectPath(_ => null, output), "no answer is better than a wrong one");
    }

    [Test("The launch id comes from the dashboard's variable")]
    public void LaunchIdFromVariable()
    {
        Check.Equal("abc", RunOrigin.LaunchId(name => name == RunOrigin.LaunchVariable ? " abc " : null), "trimmed");
        Check.Equal("", RunOrigin.LaunchId(_ => null), "empty when not launched by a dashboard");
    }
}
```

`AmbiguousFolderIsSkipped` must stop the walk at the ambiguous folder. It must not carry on upward into the temp folder and pick up an unrelated project.

- [ ] **Step 2: Run to verify they fail**

Run: `--precept-filter "class:*RunOriginTests"`. Expected: build error.

- [ ] **Step 3: Implement**

```csharp
namespace Precept.TestPlatform.Dashboard;

/// <summary>
/// What a run tells the dashboard about where it came from: the project it was built from, so the
/// dashboard can list it as a card, and the launch that started it, so a project view can follow
/// the run it asked for.
/// </summary>
internal static class RunOrigin
{
    public const string ProjectPathProperty = "Precept.ProjectPath";
    public const string LaunchVariable = "PRECEPT_DASHBOARD_LAUNCH";

    private const int MaxLevels = 6;

    public static string ProjectPath(Func<string, object?>? getData = null, string? baseDirectory = null)
    {
        if ((getData ?? AppContext.GetData)(ProjectPathProperty) is string recorded &&
            !string.IsNullOrWhiteSpace(recorded) && File.Exists(recorded))
        {
            return Path.GetFullPath(recorded);
        }

        // A project that references Precept's source projects gets no build targets from a package,
        // so nothing recorded the path; the output folder sits under the project, a few levels down.
        var directory = new DirectoryInfo(baseDirectory ?? AppContext.BaseDirectory);
        for (var level = 0; directory is not null && level <= MaxLevels; level++, directory = directory.Parent)
        {
            var projects = directory.GetFiles("*.csproj");
            if (projects.Length == 1)
            {
                return projects[0].FullName;
            }

            if (projects.Length > 1)
            {
                return "";
            }
        }

        return "";
    }

    public static string LaunchId(Func<string, string?>? variable = null) =>
        (variable ?? Environment.GetEnvironmentVariable)(LaunchVariable)?.Trim() ?? "";
}
```

Wrap `GetFiles` in a `try`/`catch` for `UnauthorizedAccessException` and `IOException`, and return `""` on either. The run must never fail because of this.

In `HelloMessage`, add:

```csharp
/// <summary>The project file the run was built from, or empty when it could not be told.</summary>
public string ProjectPath { get; init; } = "";

/// <summary>Set when a dashboard started this run: the launch the project view is waiting for.</summary>
public string LaunchId { get; init; } = "";
```

In `DashboardFeed.Create`, set `ProjectPath = RunOrigin.ProjectPath(), LaunchId = RunOrigin.LaunchId(),`.

- [ ] **Step 4: Run**

Run: `class:*RunOriginTests`, `class:*DashboardProtocolTests` (the `hello` round-trip must still pass), and the full suite. Build the sample, then check that `samples/Precept.Sample.Tests/bin/Debug/net10.0/Precept.Sample.Tests.runtimeconfig.json` contains `Precept.ProjectPath`.

- [ ] **Step 5: Commit**

```bash
git add src tests samples
git commit -m "feat: a run tells the dashboard which project it came from and which launch started it"
```

---

### Task 4: The page key

**Files:**
- Create: `src/Precept.Dashboard/PageKey.cs`
- Modify: `src/Precept.Core/Dashboard/DashboardAddress.cs`, `src/Precept.Dashboard/DashboardServer.cs`, `src/Precept.Dashboard/DashboardCommand.cs`, `src/Precept.Dashboard/StaticAssets.cs`
- Modify: every test that opens `/ui` or calls `/api`: `tests/Precept.Tests/DashboardServerTests.cs`, `DashboardLiveViewServerTests.cs` and `DashboardCommandTests.cs`, plus `eng/dashboard-benchmark/Viewer/Program.cs`
- Test: `tests/Precept.Tests/DashboardPageKeyTests.cs` (new)

**Interfaces:**
- Produces:
  - `DashboardAddress` gains a trailing `string Key = ""` parameter. It is a positional record, so add it last, with a default, and older files read with it empty.
  - `DashboardAddress.PageUrlWithKey => $"http://127.0.0.1:{Port}/?key={Key}"`.
  - `internal static class PageKey`:
    - `public const string CookieName = "precept_dashboard"`
    - `public static bool Allows(HttpContext context, string key)`, which compares the cookie with `FixedTimeEquals`
    - `public static IResult? Exchange(HttpContext context, string key)`: on `GET /?key=<key>` it sets the cookie and redirects to `/`; otherwise it returns `null`
  - `DashboardServer.Address.Key`, the key.
  - The test helper `DashboardTestPage.OpenAsync(DashboardServer server) : Task<ClientWebSocket>`, which sets `Origin` and `Cookie`. Put it in `tests/Precept.Tests/DashboardFakes.cs`, replace every private `OpenPageAsync` with it, and add `DashboardTestPage.Http(DashboardServer)`, an `HttpClient` that sends the cookie.

**Rules:**
- The key is 32 random bytes, base64url, made in `StartAsync` next to the run token.
- **Routes:**
  - `GET /` with a valid `key` query sets the cookie `precept_dashboard=<key>` with `HttpOnly`, `SameSite=Strict`, `Path=/` and no `Expires` (a session cookie), then redirects with 302 to `/`.
  - `GET /` without the cookie serves a small page: "Open the link `precept-dashboard` printed. It includes a key that only you can read." Put this in `wwwroot/locked.html`, embedded like the other assets.
  - `GET /` with the cookie serves `index.html`, as now.
- **Checks:**
  - `/ui` needs the cookie as well as the Origin check. Without it, the response is 401.
  - Every `/api/*` route needs the cookie. Without it, the response is 401.
  - `/runs` is unchanged: token only, no Origin.
  - `app.js`, `app.css` and the new `projects.js` stay public; they hold no data.
- **Printing and opening.** `DashboardCommand` prints and opens `PageUrlWithKey`. A second instance prints the running one's `PageUrlWithKey`.

- [ ] **Step 1: Write the failing tests** (`DashboardPageKeyTests.cs`)

```csharp
using System.Net;
using System.Net.WebSockets;
using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard page key")]
[TestCategory("unit")]
public class DashboardPageKeyTests
{
    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-key").FullName, "dashboard.json");

    [Test("The link with the key sets the cookie and comes back without the key in the address")]
    public async Task KeyBecomesCookie()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

        var response = await http.GetAsync(server.Address.PageUrlWithKey);

        Check.Equal(HttpStatusCode.Redirect, response.StatusCode, "redirected");
        Check.Equal("/", response.Headers.Location!.OriginalString, "to the page without the key");
        var cookie = string.Join(";", response.Headers.GetValues("Set-Cookie"));
        Check.Contains("precept_dashboard=", cookie, "the cookie is set");
        Check.Contains("httponly", cookie.ToLowerInvariant(), "out of scripts' reach");
        Check.Contains("samesite=strict", cookie.ToLowerInvariant(), "and never sent by another site");
    }

    [Test("Without the key, the page socket and the api are refused")]
    public async Task NoKeyNoAccess()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{server.Address.Port}");

        await Check.ThrowsAsync<WebSocketException>(
            () => socket.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Address.Port}/ui"), CancellationToken.None),
            "another user on this machine cannot start anything");

        using var http = new HttpClient();
        var api = await http.GetAsync($"{server.Address.PageUrl}api/sessions");
        Check.Equal(HttpStatusCode.Unauthorized, api.StatusCode, "nor read the runs");

        var page = await http.GetStringAsync(server.Address.PageUrl);
        Check.Contains("Open the link", page, "the page says how to get in");
    }

    [Test("With the cookie, the page socket opens")]
    public async Task CookieOpensSocket()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);

        using var page = await DashboardTestPage.OpenAsync(server);

        Check.Equal(WebSocketState.Open, page.State, "the page is in");
    }

    [Test("The address file carries the key so a second start can print the full link")]
    public async Task AddressFileHasKey()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);

        Check.Equal(server.Address.Key, DashboardAddressFile.TryRead(file)!.Key, "the key is in the owner-only file");
        Check.True(server.Address.Key.Length >= 40, "and it is long enough not to be guessed");
    }
}
```

- [ ] **Step 2: Run to verify they fail**

Run: `class:*DashboardPageKeyTests`. Expected: build errors (`PageUrlWithKey`, `DashboardTestPage`, `Key`).

- [ ] **Step 3: Implement**

`PageKey.cs`:

```csharp
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Precept.Dashboard;

/// <summary>
/// The key that lets a browser drive the dashboard. The dashboard builds and runs code as its user,
/// and loopback is reachable by every account on the machine; only the user can read the file the
/// key is in, so only the user's browser can present it.
/// </summary>
internal static class PageKey
{
    public const string CookieName = "precept_dashboard";

    public static bool Allows(HttpContext context, string key) =>
        context.Request.Cookies.TryGetValue(CookieName, out var presented) &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented ?? ""), Encoding.UTF8.GetBytes(key));

    /// <summary>
    /// The link <c>precept-dashboard</c> opens carries the key once; it becomes a cookie, and the
    /// browser is sent back to an address without it, so the key is not left in history or on screen.
    /// </summary>
    public static IResult? Exchange(HttpContext context, string key)
    {
        if (context.Request.Query["key"].ToString() is not { Length: > 0 } presented ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(key)))
        {
            return null;
        }

        context.Response.Cookies.Append(CookieName, key, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            Secure = false,
        });

        return Results.Redirect("/");
    }
}
```

In `DashboardServer.StartAsync`:
- Make the key: `var key = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));`.
- Pass it into `DashboardAddress`.
- Add a middleware after the Host check. For `/ui` and paths that start with `/api/`, if `!PageKey.Allows(context, key)`, respond 401 and return.
- `StaticAssets.Map(app, key)`. The `/` route:
  - if `PageKey.Exchange` returns a result, returns it;
  - else, if `PageKey.Allows`, serves `index.html`;
  - else serves `locked.html` with a 200, with the same headers and CSP.

`DashboardCommand`: every place that prints or opens `address.PageUrl` for the user uses `PageUrlWithKey`. `AnswersAsync` still probes `api/sessions`. It now gets a 401, which also proves a dashboard is answering, so treat 200 or 401 as "answers".

- [ ] **Step 4: Update the existing tests and the benchmark viewer**

- Replace the three private `OpenPageAsync` helpers with `DashboardTestPage.OpenAsync(server)`, which adds `socket.Options.SetRequestHeader("Cookie", $"{PageKey.CookieName}={server.Address.Key}")`.
- Tests that call `/api/sessions` use `DashboardTestPage.Http(server)`.
- In `DashboardCommandTests`, update any assertion on the printed URL.
- `eng/dashboard-benchmark/Viewer/Program.cs`:
  - Read the key from the address file: take `PRECEPT_DASHBOARD_FILE` and parse `key` out of the JSON.
  - Send `Cookie: precept_dashboard=<key>`.
  - Build it with `dotnet build eng/dashboard-benchmark/Viewer`.

- [ ] **Step 5: Run everything dashboard-related**

Run: `class:*Dashboard*`, the full suite, and `eng/verify-packages.sh`, which starts the tool.

- [ ] **Step 6: Commit**

```bash
git add src tests eng/dashboard-benchmark
git commit -m "feat: the dashboard page needs the key precept-dashboard prints"
```

---

## Delivery step 2: tabs and the Projects grid

### Task 5: `ProjectCatalog`: folders, scanning, inspection, persistence

**Files:**
- Create in `src/Precept.Dashboard/Projects/`:
  - `CatalogFile.cs`
  - `ProjectScanner.cs`
  - `ProjectInspector.cs`
  - `ProjectCatalog.cs`
- Modify: `src/Precept.Dashboard/Precept.Dashboard.csproj`, adding `<ProjectReference Include="../Precept.Tooling/Precept.Tooling.csproj" />`
- Test: `tests/Precept.Tests/ProjectCatalogTests.cs` (new)

**Interfaces:**
- Produces, all in namespace `Precept.Dashboard.Projects`:

```csharp
internal enum ProjectSource { Folder, Run }

internal sealed record LastRun(int Passed, int Failed, int Skipped, DateTimeOffset At);

internal sealed record ProjectFacts(
    string Name,
    string? PreceptVersion,          // "0.12.0", "source", or null when not restored
    string DefaultEnvironment,
    string DefaultEnvironmentOrigin, // "PRECEPT_ENVIRONMENT", "precept.json", "default", …
    IReadOnlyList<string> Environments,
    string TargetPath,
    IReadOnlyList<string> TargetFrameworks);

internal sealed record ProjectView(
    string Id, string Path, ProjectSource Source,
    string State,                    // "inspecting" | "ready" | "error"
    string? Error, ProjectFacts? Facts, LastRun? LastRun, int? TestCount);

internal sealed record CatalogData(
    IReadOnlyList<string> Folders,
    IReadOnlyList<CatalogEntry> Projects);

internal sealed record CatalogEntry(string Path, ProjectSource Source, bool Removed, LastRun? LastRun);

internal static class CatalogFile
{
    public const string FileName = "dashboard-projects.json";
    public static string PathBeside(string addressFile);   // same folder as dashboard.json
    public static CatalogData Read(string path, out string? problem); // empty on missing; on unreadable keeps .bak and reports
    public static void Write(string path, CatalogData data);          // atomic, owner-only on Unix
}

internal sealed record ScanResult(IReadOnlyList<string> Projects, string? Note);

internal static class ProjectScanner
{
    public const int MaxDepth = 8;
    public const int MaxCandidates = 500;
    public static ScanResult Scan(string folder, CancellationToken ct);
    public static bool IsCandidate(string csprojPath);     // text mentions Precept.TestPlatform
}

internal delegate Task<ProjectFacts> ProjectInspect(string projectPath, CancellationToken ct);

internal static class ProjectInspector
{
    public static Task<ProjectFacts> InspectAsync(string projectPath, CancellationToken ct,
        ProjectEvaluator? evaluate = null, Func<string, string?>? variable = null); // through Precept.Tooling
    public static string IdFor(string projectPath);        // lowercase hex of SHA-256 over the full path, first 16 chars
}

internal sealed class ProjectCatalog
{
    public ProjectCatalog(string catalogPath, ProjectInspect inspect, Action<ProjectView> changed, Action<string> removed);
    public IReadOnlyList<string> Folders { get; }
    public IReadOnlyList<ProjectView> Projects { get; }
    public ProjectView? Find(string id);
    public string? LoadProblem { get; }
    public Task StartAsync(CancellationToken ct);           // read the file, rescan every folder
    public Task<string?> AddFolderAsync(string path, CancellationToken ct);  // returns a problem or null
    public void RemoveFolder(string path);
    public Task RefreshAsync(CancellationToken ct);
    public void RemoveProject(string id);
    public void Learn(string projectPath);                  // from a run's hello
    public void RecordRun(string projectPath, LastRun run);
    public void SetTestCount(string id, int count);
}
```

**Rules:**
- **Folders.** `AddFolderAsync` rejects a relative path, and a folder that does not exist, with a message. It stores the full path, then scans the folder and inspects the new candidates.
- **Scanning.**
  - `Directory.EnumerateDirectories` with `AttributesToSkip = FileAttributes.Hidden | FileAttributes.ReparsePoint`, so symlinks are not followed.
  - Folders are skipped by name: `bin`, `obj`, `.git`, `node_modules`, and any name starting with `.`.
  - Depth is capped at `MaxDepth`. At `MaxCandidates` the scan stops and the note says "Stopped after 500 projects. Add a narrower folder."
  - Unreadable folders are skipped.
- **Candidates.** `*.csproj` whose text contains `Precept.TestPlatform`.
- **Inspection.**
  - Two at a time, with `SemaphoreSlim(2)`.
  - `changed` is raised with `State="inspecting"` at once, then with `"ready"` or `"error"`. On an error, `Error` holds the first line.
  - Cached by the project file's timestamp. A rescan inspects again only when the project file, or any `precept*.json` beside it, has a newer timestamp than the cached facts. Track the latest time seen.
- **Facts from `Precept.Tooling`:**
  - `ProjectContext.LoadAsync(path, ct)`;
  - `Name` is `AssemblyName`, or the file name;
  - `PreceptVersion` is `PreceptVersions.ForProject(context)?.Version`. If `context.References("Precept.TestPlatform")` is false and the csproj text has a `ProjectReference` to `Precept.TestPlatform`, it is `"source"`;
  - the default environment is `EnvironmentResolution.Resolve(context)`: its `Value` and `Source`;
  - `Environments` are the distinct names from `context.SettingsFiles`: `precept.json` gives the default environment's name, and `precept.{env}.json` gives `env`. They are sorted, with the default first;
  - `TargetPath` and `TargetFrameworks` come from Task 1.
- **Learning.** `Learn(path)` does nothing when the path is empty, the file is missing, or the project is already known and not removed. Otherwise it adds the project with `Source=Run`, saves, and inspects it.
- **Removing.**
  - `RemoveProject` sets `Removed=true`, saves, and raises `removed`.
  - A removed project stays hidden across scans and `Learn`. `AddFolderAsync` does not revive it either.
  - A project whose file is gone at `RefreshAsync` is dropped from the file and raises `removed`.
- **Saving.** `RecordRun` stores `LastRun` for the project and saves.
- **The catalog file.**
  - A missing file is an empty catalog.
  - A file that won't parse is renamed to `dashboard-projects.json.bak`, the catalog starts empty, and `LoadProblem` says so.
  - The write is atomic: write a temp file, then move it.
  - On Unix the file is `0600`. Use `File.SetUnixFileMode`, as `DashboardAddressFile.Write` does, and copy its pattern.
- **Threading.** Every public method is safe to call from any thread. Use one `Lock _gate` for the in-memory state. Never await while holding it. `changed` and `removed` are raised outside the lock.

- [ ] **Step 1: Write the failing tests** (`ProjectCatalogTests.cs`)

```csharp
using Precept.Dashboard.Projects;

namespace Precept.Tests;

[TestSuite("Project catalog")]
[TestCategory("unit")]
public class ProjectCatalogTests
{
    private const string Precept = "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>";
    private const string Plain = "<Project><ItemGroup><PackageReference Include=\"xunit\" /></ItemGroup></Project>";

    private static DirectoryInfo Root() => Directory.CreateTempSubdirectory("precept-catalog");

    private static string Project(DirectoryInfo root, string relative, string text = Precept)
    {
        var path = Path.Combine(root.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static Task<ProjectFacts> Facts(string path, CancellationToken _) =>
        Task.FromResult(new ProjectFacts(Path.GetFileNameWithoutExtension(path), "0.12.0", "local", "default", ["local", "staging"], "", ["net10.0"]));

    private static (ProjectCatalog Catalog, List<ProjectView> Changes) Catalog(DirectoryInfo home, ProjectInspect? inspect = null)
    {
        var changes = new List<ProjectView>();
        var catalog = new ProjectCatalog(
            Path.Combine(home.FullName, CatalogFile.FileName),
            inspect ?? Facts,
            v => { lock (changes) { changes.Add(v); } },
            _ => { });
        return (catalog, changes);
    }

    [Test("A folder scan finds Precept projects and nothing else")]
    public void ScanFindsCandidates()
    {
        var root = Root();
        var a = Project(root, "Acme/Acme.Tests/Acme.Tests.csproj");
        Project(root, "Acme/Acme.Web/Acme.Web.csproj", Plain);
        Project(root, "Acme/Acme.Tests/bin/Debug/Copy.csproj");
        Project(root, "Acme/.hidden/Hidden.csproj");
        Project(root, "node_modules/x/X.csproj");

        var result = ProjectScanner.Scan(root.FullName, CancellationToken.None);

        Check.Equal(a, result.Projects.Single(), "only the real test project");
        Check.True(result.Note is null, "no limit was hit");
    }

    [Test("A scan stops at the depth and count limits with a note")]
    public void ScanLimits()
    {
        var root = Root();
        var deep = string.Join('/', Enumerable.Range(0, ProjectScanner.MaxDepth + 2).Select(i => $"d{i}"));
        Project(root, $"{deep}/Deep.csproj");
        for (var i = 0; i <= ProjectScanner.MaxCandidates; i++)
        {
            Project(root, $"many/p{i}/P{i}.csproj");
        }

        var result = ProjectScanner.Scan(root.FullName, CancellationToken.None);

        Check.Equal(ProjectScanner.MaxCandidates, result.Projects.Count, "stopped at the cap");
        Check.Contains("500", result.Note ?? "", "and said so");
        Check.False(result.Projects.Any(p => p.EndsWith("Deep.csproj", StringComparison.Ordinal)), "too deep is not searched");
    }

    [Test("Adding a folder lists its projects and remembers the folder across restarts")]
    public async Task FolderPersists()
    {
        var root = Root();
        var home = Root();
        var project = Project(root, "Acme.Tests/Acme.Tests.csproj");
        var (catalog, _) = Catalog(home);
        await catalog.StartAsync(CancellationToken.None);

        Check.True(await catalog.AddFolderAsync(root.FullName, CancellationToken.None) is null, "accepted");
        await Eventually.Until(() => catalog.Projects.Any(p => p.State == "ready"), "inspected");

        var (again, _) = Catalog(home);
        await again.StartAsync(CancellationToken.None);
        Check.Equal(root.FullName, again.Folders.Single(), "the folder is remembered");
        Check.Equal(project, again.Projects.Single().Path, "and its project found again");
    }

    [Test("A relative or missing folder is refused with a reason")]
    public async Task BadFolderRefused()
    {
        var (catalog, _) = Catalog(Root());
        await catalog.StartAsync(CancellationToken.None);

        Check.True(await catalog.AddFolderAsync("relative/path", CancellationToken.None) is { } a && a.Length > 0, "relative");
        Check.True(await catalog.AddFolderAsync("/definitely/not/here", CancellationToken.None) is { } b && b.Length > 0, "missing");
        Check.Equal(0, catalog.Folders.Count, "nothing stored");
    }

    [Test("A project that ran is learned, and a removed one stays removed")]
    public async Task LearnAndRemove()
    {
        var root = Root();
        var home = Root();
        var project = Project(root, "Learned.Tests/Learned.Tests.csproj");
        var (catalog, _) = Catalog(home);
        await catalog.StartAsync(CancellationToken.None);

        catalog.Learn(project);
        await Eventually.Until(() => catalog.Projects.Any(p => p.Source == ProjectSource.Run && p.State == "ready"), "learned");

        catalog.RemoveProject(catalog.Projects.Single().Id);
        catalog.Learn(project);
        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);

        Check.Equal(0, catalog.Projects.Count, "removed means removed, whoever finds it again");
    }

    [Test("A project that fails inspection shows why")]
    public async Task InspectionError()
    {
        var root = Root();
        Project(root, "Broken/Broken.csproj");
        var (catalog, _) = Catalog(Root(), (_, _) => Task.FromException<ProjectFacts>(new InvalidOperationException("MSBuild said no\nmore detail")));
        await catalog.StartAsync(CancellationToken.None);

        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
        await Eventually.Until(() => catalog.Projects.Any(p => p.State == "error"), "failed");

        Check.Equal("MSBuild said no", catalog.Projects.Single().Error!, "the first line");
    }

    [Test("The last run is remembered per project")]
    public async Task LastRunPersists()
    {
        var root = Root();
        var home = Root();
        var project = Project(root, "Acme.Tests/Acme.Tests.csproj");
        var (catalog, _) = Catalog(home);
        await catalog.StartAsync(CancellationToken.None);
        catalog.Learn(project);

        catalog.RecordRun(project, new LastRun(3, 1, 0, DateTimeOffset.UnixEpoch));
        var (again, _) = Catalog(home);
        await again.StartAsync(CancellationToken.None);

        Check.Equal(new LastRun(3, 1, 0, DateTimeOffset.UnixEpoch), again.Projects.Single().LastRun!, "survives a restart");
    }

    [Test("An unreadable catalog file is kept aside and the dashboard starts empty")]
    public async Task UnreadableFile()
    {
        var home = Root();
        File.WriteAllText(Path.Combine(home.FullName, CatalogFile.FileName), "{ not json");
        var (catalog, _) = Catalog(home);

        await catalog.StartAsync(CancellationToken.None);

        Check.True(catalog.LoadProblem is { Length: > 0 }, "the problem is reported");
        Check.True(File.Exists(Path.Combine(home.FullName, CatalogFile.FileName + ".bak")), "the old file is kept");
    }

    [Test("Environments come from the settings files, the default first")]
    public async Task InspectorReadsEnvironments()
    {
        var root = Root();
        var project = Project(root, "Acme.Tests/Acme.Tests.csproj");
        File.WriteAllText(Path.Combine(root.FullName, "Acme.Tests", "precept.json"), "{ \"Environment\": \"local\" }");
        File.WriteAllText(Path.Combine(root.FullName, "Acme.Tests", "precept.staging.json"), "{}");
        File.WriteAllText(Path.Combine(root.FullName, "Acme.Tests", "precept.prod.json"), "{}");

        var facts = await ProjectInspector.InspectAsync(project, CancellationToken.None, evaluate: (_, _) =>
            Task.FromResult(new Precept.Tooling.Projects.ProjectEvaluation(true,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["AssemblyName"] = "Acme.Tests", ["TargetFramework"] = "net10.0" },
                ["Precept.TestPlatform"])));

        Check.Equal("local", facts.DefaultEnvironment, "from precept.json");
        Check.Equal("local,prod,staging", string.Join(",", facts.Environments), "default first, then the overlays");
        Check.Equal("Acme.Tests", facts.Name, "the assembly name");
    }
}
```

Give `ProjectInspector.InspectAsync` an optional `ProjectEvaluator? evaluate = null` parameter, passed through to `ProjectContext.LoadAsync`. This follows the same "evaluator as a parameter" rule the MCP server uses. The test depends on it: it pins the environment rule without running MSBuild.

`InspectorReadsEnvironments` must not pick up a real `PRECEPT_ENVIRONMENT` from the machine running the suite. Give `InspectAsync` a `Func<string, string?>? variable` parameter too, passed to `EnvironmentResolution.Resolve`, and pass `_ => null` in the test.

- [ ] **Step 2: Run to verify they fail**

Run: `class:*ProjectCatalogTests`. Expected: build errors.

- [ ] **Step 3: Implement** the four files to the interfaces and rules above.

Keep each file focused on one job:
- `CatalogFile`: the JSON file and the permissions.
- `ProjectScanner`: the file system walk.
- `ProjectInspector`: MSBuild through `Precept.Tooling`, and the ID.
- `ProjectCatalog`: the state, the concurrency and the events.

Reuse `DashboardProtocol.Json` for (de)serialization, so `ProjectSource` is written as a camel-case string.

- [ ] **Step 4: Run to verify they pass**

Run: `class:*ProjectCatalogTests` three times, because the inspection is asynchronous. Then the full suite.

- [ ] **Step 5: Commit**

```bash
git add src/Precept.Dashboard tests/Precept.Tests/ProjectCatalogTests.cs
git commit -m "feat: dashboard keeps a catalog of local Precept projects from folders and runs"
```

---

### Task 6: The catalog reaches the page

**Files:**
- Create: `src/Precept.Dashboard/Projects/ProjectsHub.cs`
- Modify: `src/Precept.Dashboard/DashboardServer.cs`, `UiHub.cs`, `UiMessages.cs` and `RunEndpoint.cs`
- Test: `tests/Precept.Tests/DashboardProjectsServerTests.cs` (new)

**Interfaces:**
- Consumes: `ProjectCatalog` (Task 5), `HelloMessage.ProjectPath` (Task 3), `DashboardTestPage` (Task 4).
- Produces:
  - **Page messages** (dashboard to page, JSON text, through `UiHub.Broadcast` and the replay on connect):
    - `{"kind":"project","project":<ProjectView>}`
    - `{"kind":"projectRemoved","id":"…"}`
    - `{"kind":"folders","folders":["…"],"note":"…"|null}`
    - `{"kind":"catalogProblem","message":"…"}` (sent once, in the replay, when `LoadProblem` is set)
  - **Page commands** (page to dashboard). The `UiCommand` record gains `Path` and `Id`:
    - `{"kind":"addFolder","path":"/abs"}`
    - `{"kind":"removeFolder","path":"/abs"}`
    - `{"kind":"refresh"}`
    - `{"kind":"removeProject","id":"…"}`
  - `ProjectsHub(ProjectCatalog catalog, Action<byte[]> broadcast)`:
    - `IEnumerable<byte[]> Replay()`
    - `Task HandleAsync(UiCommandLike command, CancellationToken ct)`
    - `void OnHello(HelloMessage hello)`
    - `void OnRunFinished(HelloMessage hello, RunFinishedMessage summary)`

**Rules:**
- **The catalog's path.** The catalog is built in `DashboardServer.StartAsync` with `CatalogFile.PathBeside(addressFile)`. Its `changed` and `removed` callbacks broadcast the page messages under `store.Gate`, the same lock every broadcast takes. `catalog.StartAsync` is started in the background, after the server is listening, so a slow scan never delays startup.
- **Replay.** `UiHub`'s replay on connect first sends the folders, then every project, then the catalog problem if there is one, then the existing session replay.
- **`addFolder`.** If `AddFolderAsync` returns a problem, the dashboard broadcasts `folders` with that `note`. The rest of the scan's result comes through `changed`.
- **Learning.** `RunEndpoint`, after a successful `hello`, calls `projects.OnHello(hello)`, which calls `catalog.Learn(hello.ProjectPath)`.
- **Last run.** On `RunFinishedMessage`, it calls `projects.OnRunFinished(hello, summary)`, which calls `catalog.RecordRun(hello.ProjectPath, new LastRun(passed, failed, skipped + inconclusive, EndTime))` when the path is set.
- **Commands run off the socket's read loop.** `ReadCommandsAsync` must not await a long scan, so `HandleAsync` is started with `_ = …` and its exceptions are caught and logged to the console.

- [ ] **Step 1: Write the failing tests**

```csharp
using System.Text;
using System.Text.Json;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard projects")]
[TestCategory("unit")]
public class DashboardProjectsServerTests
{
    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-projects").FullName, "dashboard.json");

    private static async Task<List<JsonElement>> ReadUntil(System.Net.WebSockets.ClientWebSocket page, Func<JsonElement, bool> stop)
    {
        var seen = new List<JsonElement>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var bytes = await WebSocketText.ReceiveAsync(page, DashboardProtocol.MaxMessageBytes, timeout.Token)
                ?? throw new PreceptAssertionException("the page socket closed");
            var element = JsonDocument.Parse(bytes).RootElement.Clone();
            seen.Add(element);
            if (stop(element))
            {
                return seen;
            }
        }
    }

    [Test("Adding a folder from the page lists its project on every open page")]
    public async Task AddFolderFromPage()
    {
        var root = Directory.CreateTempSubdirectory("precept-projects-root");
        Directory.CreateDirectory(Path.Combine(root.FullName, "Acme.Tests"));
        File.WriteAllText(Path.Combine(root.FullName, "Acme.Tests", "Acme.Tests.csproj"),
            "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>");

        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);

        await WebSocketText.SendAsync(page, JsonSerializer.SerializeToUtf8Bytes(new { kind = "addFolder", path = root.FullName }), CancellationToken.None);

        var seen = await ReadUntil(page, m => m.GetProperty("kind").GetString() == "project");
        var project = seen.Last().GetProperty("project");
        Check.EndsWith("Acme.Tests.csproj", project.GetProperty("path").GetString()!, "the project is listed");
    }

    [Test("A run that connects is learned as a project")]
    public async Task RunIsLearned()
    {
        var dir = Directory.CreateTempSubdirectory("precept-projects-run");
        var csproj = Path.Combine(dir.FullName, "Run.Tests.csproj");
        File.WriteAllText(csproj, "<Project />");
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);

        var feed = new DashboardFeed(
            new HelloMessage { RunId = "r", Protocol = DashboardProtocol.Version, ProjectPath = csproj },
            new DashboardLocator(file), WebSocketTransport.ConnectAsync, (_, _, _) => Task.CompletedTask);
        await feed.TickAsync();

        var seen = await ReadUntil(page, m => m.GetProperty("kind").GetString() == "project");
        Check.Equal("run", seen.Last().GetProperty("project").GetProperty("source").GetString()!, "learned from the run");
        await feed.CompleteAsync();
    }
}
```

If `Check.EndsWith` does not exist, use `Check.True(… .EndsWith(…))`. The real MSBuild inspection runs here against a project that is not restorable, so the card may come out as `"error"`. The tests assert only that the project is listed and where it came from.

- [ ] **Step 2: Run to verify they fail.** Then **Step 3: implement.** Then **Step 4: run** `class:*Dashboard*` and the full suite.

- [ ] **Step 5: Commit**

```bash
git add src/Precept.Dashboard tests/Precept.Tests/DashboardProjectsServerTests.cs
git commit -m "feat: dashboard sends its project catalog to the page and learns projects from runs"
```

---

### Task 7: Tabs and the Projects grid

**Files:**
- Modify: `src/Precept.Dashboard/wwwroot/index.html`, `app.js` and `app.css`, and `src/Precept.Dashboard/StaticAssets.cs` (add `/projects.js`)
- Create: `src/Precept.Dashboard/wwwroot/projects.js`

**Interfaces:**
- Consumes: the page messages and commands from Task 6.
- Produces:
  - In `app.js` (global, loaded first): `el`, `socket`, `queueRender`, and a new router: `route()` returns `{ tab: "projects" | "live", projectId?: string }` from `location.hash`, and `navigate(hash)` sets it.
  - `app.js`'s `onMessage` hands any message whose `kind` is `project`, `projectRemoved`, `folders`, `catalogProblem`, `tests`, `output` or `launch` to `window.projects.onMessage(m)`.
  - `projects.js` defines `window.projects = { onMessage, render }`. `render()` is called from `queueRender` when the Projects tab is active.
  - The later task-8 and task-10 kinds (`tests`, `output`, `launch`) are routed now and ignored by `projects.js` until those tasks exist.

**Layout** (the design chose tabs in the top bar):
- **Header.** `index.html`'s header becomes: the brand; a `<nav class="tabs" role="tablist">` with two links, `#/projects` ("Projects") and `#/live` ("Live runs" with a `<span id="live-count">` count of running runs); and the connection pill.
- **Views.** `<main>` holds two views: `<section id="view-projects">`, and the existing `.panes` for Live runs as `<section id="view-live">`. Only the active one is shown. Toggle the `hidden` attribute.
- **Opening tab.** With no hash, the dashboard opens on Projects. It opens on Live runs when the catalog is empty and a run is running. Decide this on the first render after the replay.
- **The Projects view (grid):**
  - **Toolbar:** a search box (it filters by name or path, case-insensitive), a folder input with **+ Folder** (it sends `addFolder`), and **Refresh**.
  - **Folder chips,** each with ×, which sends `removeFolder`.
  - **The folders' note,** if any, under the toolbar. **`catalogProblem`** appears as a notice.
  - **Cards,** in a `display:grid; grid-template-columns: repeat(auto-fill, minmax(240px, 1fr))` grid. Each card is a `<button class="card" data-key="project:<id>">` holding:
    - the name, and the path shortened to the last two segments;
    - a chip `Precept <version>` (or "Precept ?" when unknown);
    - an environment chip with `DefaultEnvironment`;
    - the last run, as "142 passed · 3 failed · 2 h ago" (with relative time), or "never run here";
    - its state: an `inspecting` bar (a thin animated line; it does not animate under `prefers-reduced-motion`), or an `error` line with `Error` and the full text in `title`;
    - a "learned from a run" note when `source === "run"`;
    - a small ⋯ button that sends `removeProject`. It is not inside the card button: put the card button and the ⋯ button side by side in a wrapper.
  - Clicking a card calls `navigate("#/projects/" + id)`. The full view comes in Task 9; for now it shows a placeholder with a "← Projects" link.
  - **Empty state:** "No projects yet. Add a folder that holds your test projects. Projects you run while the dashboard is open appear here by themselves."
- **Narrow screens.** Under 900 px, the grid is one column, the tabs stay in the header, and the toolbar wraps.

- [ ] **Step 1: Implement** the router in `app.js`:
  - `route()` and `navigate()`;
  - `hashchange` calls `queueRender`;
  - toggling the views;
  - the live-runs count, which is the sessions with `view.status === "running"`;
  - routing the messages to `window.projects`.

  Then build the grid in `projects.js`, with its own `state` object (`projects: Map`, `folders`, `note`, `problem`, `search`). Add the CSS in the phase-2 style, and reuse the existing tokens and `.pill`/`.notice` classes. Add `("/projects.js", "wwwroot/projects.js", "text/javascript; charset=utf-8")` to `StaticAssets.Files`, and `<script src="/projects.js" defer></script>` after `app.js` in `index.html`.

- [ ] **Step 2: Checks**

Run:
- `node --check` on both scripts;
- `dotnet build src/Precept.Dashboard`;
- `class:*Dashboard*`.

The controller then checks the page by hand in a real dashboard:
- tabs and the hash;
- adding `~/dev/precept/samples` and seeing the sample's card;
- remove and refresh;
- a narrow width;
- dark mode.

- [ ] **Step 3: Commit**

```bash
git add src/Precept.Dashboard
git commit -m "feat: dashboard page has Projects and Live runs tabs, and a grid of project cards"
```

---

## Delivery step 3: the project view

### Task 8: `TestLister` and a process runner

**Files:**
- Create: `src/Precept.Dashboard/Projects/IProcessRunner.cs`, `ProcessRunner.cs` and `TestLister.cs`
- Modify: `src/Precept.Dashboard/Projects/ProjectsHub.cs`, `UiMessages` if needed, and `src/Precept.Dashboard/Precept.Dashboard.csproj` (add `<InternalsVisibleTo Include="Precept.Tests" />` if the tool does not already expose internals to the tests; it does, through `AssemblyInfo.cs`, so check)
- Test: `tests/Precept.Tests/TestListerTests.cs` and `ProcessRunnerTests.cs` (new)

**Interfaces:**
- Produces:

```csharp
internal sealed record ProcessSpec(
    string FileName, IReadOnlyList<string> Arguments, string WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment);

internal interface IRunningProcess
{
    Task<int> Exited { get; }          // the exit code; completes once the process and its output are done
    void Kill();                       // the whole tree; safe to call twice or after exit
}

internal interface IProcessRunner
{
    IRunningProcess Start(ProcessSpec spec, Action<string> onLine);   // stdout and stderr, line by line
}

internal sealed class ProcessRunner : IProcessRunner { … }            // System.Diagnostics.Process, Kill(entireProcessTree: true)

internal sealed record TestListing(
    IReadOnlyList<ListedTestView> Tests, string? PreceptVersion, bool NamesOnly,
    bool FromLastGoodBuild, string? Note, DateTimeOffset ListedAt);

internal sealed record ListedTestView(string Id, string Name, string Suite, string ClassName,
    IReadOnlyList<string> Tags, string? File, int? Line, int MaxAttempts);

internal sealed class TestLister(IProcessRunner runner, Func<string> tempFile)
{
    public static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ListTimeout = TimeSpan.FromMinutes(2);

    // Builds, then lists. onLine gets every line of build and list output, for the Output panel.
    public Task<TestListing> ListAsync(string projectPath, ProjectFacts facts, TestListing? previous,
        Action<string> onLine, CancellationToken ct);

    public static bool IsStale(string projectPath, TestListing listing);   // any file outside bin/obj newer than ListedAt
}
```

- **The listing file** is read with its own copy of the records. The dashboard does not reference `Precept.TestPlatform`. Deserialize `{ preceptVersion, tests: [ … ] }` into `ListedTestView`. `File` is made relative to the project folder when it lies under it.
- **Page commands:**
  - `{"kind":"openProject","id":"…"}` lists the project if it has no listing or the listing is stale.
  - `{"kind":"refreshProject","id":"…"}` always lists it.
- **Page messages:**
  - `{"kind":"tests","id":"…","listing":<TestListing>,"busy":false}`
  - `{"kind":"tests","id":"…","busy":true}` while listing
  - `{"kind":"output","id":"…","lines":["…"],"reset":true|false}`, where `reset:true` starts a new build's output
- **Cache and replay.** The latest listing and the last 5,000 output lines are kept per project, in memory. On connect, the page is replayed each project's listing and output.
- **Test count.** After a listing, it calls `catalog.SetTestCount(id, listing.Tests.Count)`.

**Listing steps:**
1. `dotnet build <projectPath> -nologo -v q` in the project folder. On a non-zero exit, return `previous` with `FromLastGoodBuild=true` and `Note="The build failed; showing the tests from the last successful build."`. With no `previous`, return an empty listing with `Note="The build failed. See Output."`.
2. The app path is `facts.TargetPath`. When `facts.TargetFrameworks.Count > 1`, set `Note` to "Listed for <first framework>; this project also builds for …". Use the evaluated `TargetPath`, which MSBuild resolves to the first framework's output for a multi-target project; check this against a multi-target sample if in doubt, and otherwise replace the TFM segment.
3. `dotnet <TargetPath> --list-tests --precept-list-json <temp>`.
   - On exit 0 with the file present, read it.
   - On a non-zero exit, or no file, run `dotnet <TargetPath> --list-tests`. Parse the names: each non-blank line after the platform's "The following tests are available" line, trimmed. Set `NamesOnly=true` and `Note="Update Precept to see suites and tags."`. Put every test in one suite named after the project, with `Id` equal to the name.
4. **Time limits.** Past `BuildTimeout` or `ListTimeout`, kill the process and return with `Note="Cancelled after 10 minutes."` (or `"2 minutes"`).

- [ ] **Step 1: Write the failing tests**

`ProcessRunnerTests.cs`, which starts real processes. It uses `/bin/sh` on Unix and `cmd.exe` on Windows; mark the Windows branch with `OperatingSystem.IsWindows()`:

```csharp
using Precept.Dashboard.Projects;

namespace Precept.Tests;

[TestSuite("Process runner")]
[TestCategory("unit")]
public class ProcessRunnerTests
{
    private static ProcessSpec Shell(string script) => OperatingSystem.IsWindows()
        ? new("cmd.exe", ["/c", script], Path.GetTempPath(), new Dictionary<string, string>())
        : new("/bin/sh", ["-c", script], Path.GetTempPath(), new Dictionary<string, string> { ["PRECEPT_PROBE"] = "yes" });

    [Test("Output arrives line by line and the exit code is reported")]
    public async Task OutputAndExit()
    {
        var lines = new List<string>();
        var process = new ProcessRunner().Start(Shell("echo one; echo two 1>&2; echo $PRECEPT_PROBE; exit 3"), l => { lock (lines) { lines.Add(l); } });

        Check.Equal(3, await process.Exited.WaitAsync(TimeSpan.FromSeconds(10)), "the exit code");
        lock (lines)
        {
            Check.True(lines.Contains("one") && lines.Contains("two"), "stdout and stderr both");
            Check.True(lines.Contains("yes"), "the environment reached it");
        }
    }

    [Test("Killing ends the process and the processes it started")]
    public async Task KillTree()
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PreceptIgnoreException("The tree kill is checked on Unix, where the child can be observed with ps.");
        }

        var pidFile = Path.Combine(Path.GetTempPath(), $"precept-child-{Guid.NewGuid():N}");
        var process = new ProcessRunner().Start(Shell($"sleep 60 & echo $! > {pidFile}; wait"), _ => { });
        await Eventually.Until(() => File.Exists(pidFile) && File.ReadAllText(pidFile).Trim().Length > 0, "the child started");
        var child = int.Parse(File.ReadAllText(pidFile).Trim());

        process.Kill();
        await process.Exited.WaitAsync(TimeSpan.FromSeconds(10));
        process.Kill();

        await Eventually.Until(() => !Precept.Dashboard.DashboardAddressFile.IsProcessAlive(child), "the child is gone too");
    }
}
```

`DashboardAddressFile.IsProcessAlive` is internal in Core; `Precept.Tests` sees it. If it lives in a different namespace, adjust the call.

`TestListerTests.cs`, with a fake `IProcessRunner` that plays scripted exits and writes the listing file:

```csharp
using Precept.Dashboard.Projects;

namespace Precept.Tests;

[TestSuite("Test lister")]
[TestCategory("unit")]
public class TestListerTests
{
    private sealed class FakeRunner : IProcessRunner
    {
        public List<ProcessSpec> Started { get; } = [];
        public Func<ProcessSpec, Action<string>, int> Behaviour { get; set; } = (_, _) => 0;

        public IRunningProcess Start(ProcessSpec spec, Action<string> onLine)
        {
            Started.Add(spec);
            return new Done(Behaviour(spec, onLine));
        }

        private sealed class Done(int code) : IRunningProcess
        {
            public Task<int> Exited { get; } = Task.FromResult(code);

            public void Kill() { }
        }
    }

    private static ProjectFacts Facts(string app, params string[] frameworks) =>
        new("Acme.Tests", "0.13.0", "local", "default", ["local"], app, frameworks.Length == 0 ? ["net10.0"] : frameworks);

    private static string Project()
    {
        var dir = Directory.CreateTempSubdirectory("precept-lister");
        var path = Path.Combine(dir.FullName, "Acme.Tests.csproj");
        File.WriteAllText(path, "<Project />");
        return path;
    }

    [Test("A project is built, then asked for its tests as JSON")]
    public async Task BuildThenList()
    {
        var project = Project();
        var runner = new FakeRunner
        {
            Behaviour = (spec, _) =>
            {
                var at = spec.Arguments.ToList().IndexOf("--precept-list-json");
                if (at >= 0)
                {
                    File.WriteAllText(spec.Arguments[at + 1], """
                        { "preceptVersion": "0.13.0", "tests": [ { "id": "t1", "name": "Pays", "suite": "Checkout", "className": "Acme.Checkout", "tags": ["smoke"], "file": null, "line": null, "maxAttempts": 1 } ] }
                        """);
                }

                return 0;
            },
        };

        var listing = await new TestLister(runner, () => Path.GetTempFileName()).ListAsync(project, Facts("/out/Acme.Tests.dll"), null, _ => { }, CancellationToken.None);

        Check.Equal("build", runner.Started[0].Arguments[0], "built first");
        Check.Equal("/out/Acme.Tests.dll", runner.Started[1].Arguments[0], "then the built app is asked");
        Check.True(runner.Started[1].Arguments.Contains("--list-tests"), "as a discovery request");
        Check.Equal("Checkout", listing.Tests.Single().Suite, "with its suite");
        Check.False(listing.NamesOnly, "the full listing");
    }

    [Test("A failed build keeps the last good listing, marked")]
    public async Task FailedBuildKeepsPrevious()
    {
        var previous = new TestListing([new("t1", "Pays", "Checkout", "Acme.Checkout", [], null, null, 1)], "0.13.0", false, false, null, DateTimeOffset.UtcNow);
        var runner = new FakeRunner { Behaviour = (spec, onLine) => { onLine("error CS1002: ; expected"); return spec.Arguments[0] == "build" ? 1 : 0; } };
        var output = new List<string>();

        var listing = await new TestLister(runner, () => Path.GetTempFileName()).ListAsync(Project(), Facts("/out/a.dll"), previous, output.Add, CancellationToken.None);

        Check.True(listing.FromLastGoodBuild, "marked as old");
        Check.Equal(1, listing.Tests.Count, "the old tests are still shown");
        Check.Contains("error CS1002", string.Join("\n", output), "and the errors are in Output");
    }

    [Test("An older Precept is listed by name only, with a note")]
    public async Task OldPreceptFallsBack()
    {
        var runner = new FakeRunner
        {
            Behaviour = (spec, onLine) =>
            {
                if (spec.Arguments.Contains("--precept-list-json"))
                {
                    return 5;
                }

                if (spec.Arguments.Contains("--list-tests"))
                {
                    onLine("The following tests are available:");
                    onLine("  Pays with a saved card");
                    onLine("  Signs in");
                }

                return 0;
            },
        };

        var listing = await new TestLister(runner, () => Path.GetTempFileName()).ListAsync(Project(), Facts("/out/a.dll"), null, _ => { }, CancellationToken.None);

        Check.True(listing.NamesOnly, "names only");
        Check.Equal("Pays with a saved card,Signs in", string.Join(",", listing.Tests.Select(t => t.Name)), "every name");
        Check.Contains("Update Precept", listing.Note ?? "", "and why");
    }

    [Test("A listing is stale once a source file is newer than it")]
    public void Staleness()
    {
        var project = Project();
        var listing = new TestListing([], null, false, false, null, DateTimeOffset.UtcNow.AddMinutes(-1));

        Check.False(TestLister.IsStale(project, listing with { ListedAt = DateTimeOffset.UtcNow.AddMinutes(1) }), "nothing changed since");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(project)!, "New.cs"), "class New {}");
        Check.True(TestLister.IsStale(project, listing), "a new file makes it stale");
    }
}
```

The fake's `Started[0].Arguments[0] == "build"`: the lister runs `dotnet` with `build` as the first argument. `FileName` is `"dotnet"` for both calls, and the app path is the first argument of the second call.

- [ ] **Step 2: Run to verify they fail.** Then **Step 3: implement** `ProcessRunner` with `System.Diagnostics.Process`:
  - Set `RedirectStandardOutput` and `RedirectStandardError`, and hook `OutputDataReceived` and `ErrorDataReceived`.
  - `EnableRaisingEvents`.
  - `Exited` completes after `WaitForExitAsync()`, which also waits for the output to drain.
  - `Kill` is `process.Kill(entireProcessTree: true)` in a try/catch for `InvalidOperationException`.
  - Environment variables are added to `StartInfo.Environment`.

  Then implement `TestLister`, and wire `openProject` and `refreshProject` into `ProjectsHub`. At most one listing runs per project at a time; a second request while one is running is ignored.

- [ ] **Step 4: Run** `class:*TestListerTests`, `class:*ProcessRunnerTests` (3 times) and `class:*Dashboard*`, then the full suite.

- [ ] **Step 5: Check it for real, by hand**

Start the dashboard from source. Add `samples`, open the sample's card through a page command (or, in Task 9, through the view), and read the `tests` message, which must list the sample's suites. The controller does this if the implementer has no browser. At minimum, run the lister against `samples/Precept.Sample.Tests` from a scratch console or a temporary test, and report the suite names.

- [ ] **Step 6: Commit**

```bash
git add src/Precept.Dashboard tests/Precept.Tests
git commit -m "feat: dashboard builds a project and lists its tests"
```

---

### Task 9: The project view

**Files:**
- Modify: `src/Precept.Dashboard/wwwroot/projects.js` and `app.css`

**Interfaces:**
- Consumes: the `tests` and `output` messages and the `openProject`/`refreshProject` commands (Task 8), and `route().projectId` (Task 7).
- Produces:
  - `projects.js` state: `listings: Map<id, TestListing>`, `busy: Set<id>`, `output: Map<id, string[]>`, `selectedSuite: Map<id, string>`, `environment: Map<id, string>`, `filter: string`.
  - Task 10 fills in the Run/Stop buttons and live status. In this task they are rendered but disabled, with `title="Arrives with running"`.

**Layout** (full screen, suites on the left and tests on the right, as the design chose):
- **Header:**
  - "← Projects" (which calls `navigate("#/projects")`), the name, and a `Precept <version>` chip;
  - an environment `<select>` listing `facts.Environments`, with the default's option labelled "<env> (default)";
  - a filter `<input>`;
  - a **Refresh** button (it sends `refreshProject`);
  - **Run all <n>**.
- **When it opens,** the view sends `openProject`. While busy it shows "Building and listing…" with the same thin progress line the cards use.
- **Notes.** `listing.Note` appears as a `.notice` above the panes. `FromLastGoodBuild` uses the notice's warning style.
- **Left pane: suites.** They are grouped from `listing.Tests` by `suite`, in first-seen order. Each suite is a `<button data-key="suite:<name>">` with its name and count. A suite whose class name differs from its display name shows the class name in `title`. The selected suite is highlighted. With nothing selected, the first suite is.
- **Right pane: the selected suite's tests.** Each is a row with:
  - a status dot, grey until Task 10;
  - the name;
  - tag chips;
  - "retries n" when `maxAttempts > 1`, meaning n = maxAttempts − 1;
  - `file:line` in small text, with the full path in `title`;
  - a ▶ button that is disabled in this task.

  A suite header row above the tests has **Run suite** (disabled).
- **Filter.** With a filter set, the left pane shows only suites that have a match, and the right pane shows only matching tests. The match is a case-insensitive substring of the name.
- **Bottom: Output.** A `<details>` whose `<summary>` shows the last line, or "No output yet". Its body is a `<pre>` with the lines. A new `output` message with `reset:true` replaces the lines. The panel opens by itself when a listing comes back with `FromLastGoodBuild` or an empty test list and a note.
- **Narrow screens.** Under 900 px, the suites become a `<select>` above the tests.
- **Rebuilding.** Only when this project's data changes: rebuild on a `tests` message, and append to the `<pre>` on an `output` message, the same way the live log appends. Keep focus through `data-key`, as the rest of the page does.

- [ ] **Step 1: Implement.** **Step 2: Checks:** `node --check`, `dotnet build src/Precept.Dashboard`, and `class:*Dashboard*`.

The controller checks it by hand in a real dashboard against `samples/Precept.Sample.Tests`:
- open, list, the suites and tests;
- the filter;
- the environment picker;
- a narrow width;
- a forced build failure: add a syntax error in a scratch copy, never in the repo's sample.

- [ ] **Step 3: Commit**

```bash
git add src/Precept.Dashboard/wwwroot
git commit -m "feat: dashboard project view shows suites, tests, environments and build output"
```

---

## Delivery step 4: running

### Task 10: `RunLauncher`: run, stop, link, output

**Files:**
- Create: `src/Precept.Dashboard/Projects/RunLauncher.cs`
- Modify: `src/Precept.Dashboard/Projects/ProjectsHub.cs`, `src/Precept.Dashboard/RunEndpoint.cs` (tell the launcher when a `hello` carries a `launchId`), and `src/Precept.Dashboard/DashboardServer.cs` (stop launches on dispose)
- Test: `tests/Precept.Tests/RunLauncherTests.cs` (new)

**Interfaces:**
- Consumes: `IProcessRunner` (Task 8), `TestLister` (Task 8, for the build step), `ProjectCatalog.Find` (Task 5), and the cached `TestListing` (Task 8).
- Produces:

```csharp
internal sealed record RunRequest(string ProjectId, string? Environment, string Scope, string? ClassName, IReadOnlyList<string>? TestIds);
// Scope: "all" | "suite" | "tests"

internal sealed record LaunchView(string Id, string ProjectId, string State, string? RunId, int? ExitCode, string? Reason, DateTimeOffset StartedAt);
// State: "building" | "running" | "finished" | "failed" | "stopped"

internal sealed class RunLauncher
{
    public RunLauncher(IProcessRunner runner, string addressFile, Func<string, ProjectView?> findProject,
        Func<string, TestListing?> listingFor, Action<LaunchView> changed, Action<string, IReadOnlyList<string>, bool> output);

    public string? Start(RunRequest request);          // returns a refusal reason, or null when started
    public void Stop(string projectId);
    public void OnRunConnected(string launchId, string runId);
    public LaunchView? Current(string projectId);
    public void StopAll();                              // dashboard shutdown
}
```

- **Page commands:**
  - `{"kind":"run","id":"<project>","environment":"staging"|null,"scope":"all"|"suite"|"tests","className":"…"|null,"testIds":["…"]|null}`
  - `{"kind":"stop","id":"<project>"}`
- **Page messages:**
  - `{"kind":"launch","id":"<project>","launch":<LaunchView>}`
  - `{"kind":"launchRefused","id":"<project>","reason":"…"}`
  - output goes through the Task 8 `output` message, with `reset:true` at the start of a launch

**Validation:** `Start` refuses, and starts nothing, when:
- the project is unknown or not `ready`;
- the project already has a launch in `building` or `running`;
- `Environment` is not null and not in `facts.Environments`;
- `Scope == "suite"` and `ClassName` is not the `ClassName` of any test in the listing;
- `Scope == "tests"` and `TestIds` is empty, or has an ID that is not in the listing;
- the scope is anything else.

**Steps:**
1. Make a launch ID: 16 random hex characters. Set the state to `building`, and reset the output.
2. Build with `dotnet build <project> -nologo -v q`, with output streamed. On a non-zero exit, set `failed` with `Reason="The build failed."` and stop.
3. Build the arguments:
   - `[<TargetPath>]`;
   - `--precept-environment <env>` when the environment differs from the default;
   - for `suite`, `--precept-filter "class:<ClassName>"`. Pass it as one argument. `ArgumentList` quotes it, so do not add quotes yourself;
   - for `tests`, `--precept-tests <tempfile>`, the IDs written one per line;
   - `--results-directory <projectDir>/TestResults`.
4. Start `dotnet` with those arguments, in the project folder, with the environment `PRECEPT_DASHBOARD_LAUNCH=<launchId>` and `PRECEPT_DASHBOARD_FILE=<addressFile>`. Set the state to `running`, and stream the output.
5. When the process exits:
   - if it was stopped, the state becomes `stopped`;
   - otherwise it becomes `finished`, with `ExitCode`. Precept's exit code for failed tests is still `finished`: the page reads the per-test results from the run.

   Delete the temp file.
6. `Stop(projectId)` kills the current process, which is the build or the app, and sets `stopped` once it has exited.
7. `OnRunConnected(launchId, runId)` sets `RunId` on the matching launch and raises `changed`. The page then follows that run's session.
8. `StopAll()` kills every launch. `DashboardServer.DisposeAsync` calls it before stopping Kestrel and writes one line to the console: "Stopped n runs started from the dashboard."

- [ ] **Step 1: Write the failing tests** (`RunLauncherTests.cs`)

These use a scripted fake `IProcessRunner`, like `TestListerTests`', whose processes can be held open with a `TaskCompletionSource` exit, plus a fake listing and project:

```csharp
using Precept.Dashboard.Projects;

namespace Precept.Tests;

[TestSuite("Run launcher")]
[TestCategory("unit")]
public class RunLauncherTests
{
    private sealed class HeldRunner : IProcessRunner
    {
        public List<(ProcessSpec Spec, Held Process)> Started { get; } = [];

        public IRunningProcess Start(ProcessSpec spec, Action<string> onLine)
        {
            var process = new Held(spec.Arguments.FirstOrDefault() == "build");
            Started.Add((spec, process));
            return process;
        }

        public sealed class Held(bool isBuild) : IRunningProcess
        {
            private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public bool IsBuild { get; } = isBuild;

            public bool Killed { get; private set; }

            public Task<int> Exited => _exit.Task;

            public void Exit(int code) => _exit.TrySetResult(code);

            public void Kill()
            {
                Killed = true;
                _exit.TrySetResult(-1);
            }
        }
    }

    private static readonly ProjectView Ready = new("p1", "/src/Acme/Acme.Tests.csproj", ProjectSource.Folder, "ready", null,
        new ProjectFacts("Acme.Tests", "0.13.0", "local", "default", ["local", "staging"], "/src/Acme/bin/Debug/net10.0/Acme.Tests.dll", ["net10.0"]), null, 2);

    private static readonly TestListing Listing = new(
        [new("t1", "Pays", "Checkout", "Acme.Checkout", [], null, null, 1), new("t2", "Refunds", "Checkout", "Acme.Checkout", [], null, null, 1)],
        "0.13.0", false, false, null, DateTimeOffset.UtcNow);

    private static (RunLauncher Launcher, HeldRunner Runner, List<LaunchView> Changes) Launcher()
    {
        var runner = new HeldRunner();
        var changes = new List<LaunchView>();
        var launcher = new RunLauncher(runner, "/home/me/.precept/dashboard.json",
            id => id == "p1" ? Ready : null, id => id == "p1" ? Listing : null,
            v => { lock (changes) { changes.Add(v); } }, (_, _, _) => { });
        return (launcher, runner, changes);
    }

    [Test("A suite run builds, then starts the app with a class filter, the environment and the launch id")]
    public async Task SuiteRun()
    {
        var (launcher, runner, changes) = Launcher();

        Check.True(launcher.Start(new RunRequest("p1", "staging", "suite", "Acme.Checkout", null)) is null, "accepted");
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "the app started");

        var app = runner.Started[1].Spec;
        Check.Equal(Ready.Facts!.TargetPath, app.Arguments[0], "the built app");
        Check.True(Pair(app, "--precept-environment", "staging"), "the picked environment");
        Check.True(Pair(app, "--precept-filter", "class:Acme.Checkout"), "the suite");
        Check.True(app.Environment.TryGetValue("PRECEPT_DASHBOARD_LAUNCH", out var launch) && launch.Length == 16, "the launch id");
        Check.Equal("/home/me/.precept/dashboard.json", app.Environment["PRECEPT_DASHBOARD_FILE"], "this dashboard, not another");
        Check.Equal("/src/Acme", app.WorkingDirectory, "in the project folder");
        Check.True(changes.Any(c => c.State == "running"), "the page is told it runs");
    }

    [Test("The default environment is not passed, so the run resolves it the way a terminal run would")]
    public async Task DefaultEnvironmentNotPassed()
    {
        var (launcher, runner, _) = Launcher();

        launcher.Start(new RunRequest("p1", "local", "all", null, null));
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "running");

        Check.False(runner.Started[1].Spec.Arguments.Contains("--precept-environment"), "no override");
        Check.False(runner.Started[1].Spec.Arguments.Contains("--precept-filter"), "and no filter for all tests");
    }

    [Test("One test runs through an ids file")]
    public async Task OneTestRun()
    {
        var (launcher, runner, _) = Launcher();

        launcher.Start(new RunRequest("p1", null, "tests", null, ["t2"]));
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "running");

        var args = runner.Started[1].Spec.Arguments.ToList();
        var file = args[args.IndexOf("--precept-tests") + 1];
        Check.Equal("t2", File.ReadAllText(file).Trim(), "exactly that test");
    }

    [Test("Anything not in the catalog or the listing is refused, and nothing starts")]
    public void Refusals()
    {
        var (launcher, runner, _) = Launcher();

        Check.True(launcher.Start(new RunRequest("nope", null, "all", null, null)) is not null, "unknown project");
        Check.True(launcher.Start(new RunRequest("p1", "prod", "all", null, null)) is not null, "unknown environment");
        Check.True(launcher.Start(new RunRequest("p1", null, "suite", "Evil.Class", null)) is not null, "unknown class");
        Check.True(launcher.Start(new RunRequest("p1", null, "tests", null, ["t9"])) is not null, "unknown test");
        Check.True(launcher.Start(new RunRequest("p1", null, "tests", null, [])) is not null, "no tests");
        Check.True(launcher.Start(new RunRequest("p1", null, "rm -rf", null, null)) is not null, "unknown scope");
        Check.Equal(0, runner.Started.Count, "nothing was started");
    }

    [Test("A project runs one launch at a time")]
    public async Task OnePerProject()
    {
        var (launcher, runner, _) = Launcher();

        launcher.Start(new RunRequest("p1", null, "all", null, null));
        await Eventually.Until(() => runner.Started.Count == 1, "building");

        Check.True(launcher.Start(new RunRequest("p1", null, "all", null, null)) is not null, "a second run is refused");
    }

    [Test("Stop during the build ends it, and the project can run again")]
    public async Task StopDuringBuild()
    {
        var (launcher, runner, changes) = Launcher();
        launcher.Start(new RunRequest("p1", null, "all", null, null));
        await Eventually.Until(() => runner.Started.Count == 1, "building");

        launcher.Stop("p1");

        await Eventually.Until(() => changes.Any(c => c.State == "stopped"), "stopped");
        Check.True(runner.Started[0].Process.Killed, "the build was killed");
        Check.Equal(1, runner.Started.Count, "and the app never started");
        Check.True(launcher.Start(new RunRequest("p1", null, "all", null, null)) is null, "a new run is accepted");
    }

    [Test("A connecting run is linked to its launch")]
    public async Task RunLinked()
    {
        var (launcher, runner, changes) = Launcher();
        launcher.Start(new RunRequest("p1", null, "all", null, null));
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "running");
        var launchId = runner.Started[1].Spec.Environment["PRECEPT_DASHBOARD_LAUNCH"];

        launcher.OnRunConnected(launchId, "run-42");

        Check.Equal("run-42", launcher.Current("p1")!.RunId!, "the page can follow the run");
    }

    [Test("Closing the dashboard stops what it started")]
    public async Task StopAllOnShutdown()
    {
        var (launcher, runner, _) = Launcher();
        launcher.Start(new RunRequest("p1", null, "all", null, null));
        await Eventually.Until(() => runner.Started.Count == 1, "building");

        launcher.StopAll();

        Check.True(runner.Started[0].Process.Killed, "killed");
    }

    private static bool Pair(ProcessSpec spec, string option, string value)
    {
        var args = spec.Arguments.ToList();
        var at = args.IndexOf(option);
        return at >= 0 && at + 1 < args.Count && args[at + 1] == value;
    }
}
```

The launcher builds with `IProcessRunner` directly, as `TestLister` does. Do not call `TestLister`, which would also list; factor the build step into a small shared helper in `Projects/` if both need it.

- [ ] **Step 2: Run to verify they fail.** Then **Step 3: implement**, and wire the commands and `OnRunConnected` from `RunEndpoint`'s `hello` handling (when `hello.LaunchId` is not empty). Also wire `StopAll` into `DashboardServer.DisposeAsync`.

- [ ] **Step 4: Run** `class:*RunLauncherTests` 3 times, `class:*Dashboard*`, and the full suite.

- [ ] **Step 5: Commit**

```bash
git add src/Precept.Dashboard tests/Precept.Tests/RunLauncherTests.cs
git commit -m "feat: dashboard runs a project's tests, one test, a suite or all, and can stop them"
```

---

### Task 11: The page runs and follows

**Files:**
- Modify: `src/Precept.Dashboard/wwwroot/projects.js` and `app.css`

**Interfaces:**
- Consumes: the `launch`, `launchRefused` and `output` messages and the `run`/`stop` commands (Task 10), and the live run data already in `app.js`'s `state.sessions` (Live runs), found by `launch.runId`.
- Produces: in `projects.js`, `launches: Map<projectId, LaunchView>`, and `statusOf(projectId, testId)`, which returns `"running" | "passed" | "failed" | "skipped" | "stopped" | "idle"`.

**Behaviour:**
- **Run buttons.**
  - **Run all** sends `{kind:"run", scope:"all"}`.
  - A suite's ▶ and **Run suite** send `scope:"suite"` with `className` set to the suite's class name. When a suite has several class names, which a suite name can span, run the first and show the class in the button's `title`; this is rare.
  - A test's ▶ sends `scope:"tests"` with `testIds:[id]`.
  - Every run sends the environment `<select>`'s value, or `null` when the default is picked.
- **While a launch is `building` or `running`:**
  - **Run all** becomes **Stop**, which sends `stop`, and every ▶ is disabled.
  - The card shows "running n/m", where n is the finished tests of the linked run and m is the tests selected: all, the suite's count, or 1.
  - The Live runs tab count updates as now.
- **Live status.** Once `launch.runId` is set, each row's dot comes from `state.sessions.get(runId).tests.get(testId)`:
  - `running` is blue and pulses, as in the live view;
  - otherwise it takes the outcome's colour.
  - A row that ran shows its duration and a "Log →" link to `#/live`, which also sets `state.selectedSession = runId` and `state.selectedTest = testId`.
  - Suites show the worst status of their tests.
- **After the run.** When the launch ends, the statuses stay until the next launch of that project. A test that was running at a `stopped` launch shows "stopped" (grey, with a slash).
- **No live status.** If a launch reaches `running` and no `runId` arrives within 10 seconds, the view shows "Live status is unavailable. The run may use an older Precept, or have `Dashboard:Enabled` set to false. Output shows everything." The Output panel keeps working.
- **Output** opens by itself when the launch is `failed`, or `finished` with a non-zero exit and no failed tests in the linked run.
- **`launchRefused`** appears as a notice in the project view, with its reason.
- **Last run.** It is updated by the dashboard from `runFinished` (Task 6). The card shows it when the page goes back to the grid.

- [ ] **Step 1: Implement.** **Step 2: Checks:** `node --check`, `dotnet build src/Precept.Dashboard`, and `class:*Dashboard*`.

The controller checks, by hand against `samples/Precept.Sample.Tests`:
- run one test, a suite, and all;
- stop during the build, and during the run (browsers close);
- the environment picker changes the environment the run reports in Live runs;
- statuses and durations update live;
- "Log →" opens the right test;
- the card's last run updates.

- [ ] **Step 3: Commit**

```bash
git add src/Precept.Dashboard/wwwroot
git commit -m "feat: dashboard project view runs tests and shows their status live"
```

---

### Task 12: Documentation

**Files:**
- Modify: `docs/site/dashboard.md`, `docs/site/filtering.md`, `docs/packages/Precept.Dashboard.md`, `docs/superpowers/specs/2026-09-23-dashboard-projects-design.md` (status line), `.claude/CLAUDE.md`, `.github/skills/precept-running/SKILL.md`, and `src/Precept.Dashboard/Precept.Dashboard.csproj` (`Description`)

- [ ] **Step 1: `docs/site/dashboard.md`.** Keep the existing headings. Add a `## Projects` section after "What you see":
  - What it is, in one sentence.
  - **Adding projects:** folders with **+ Folder**, and projects that run while the dashboard is open.
  - **What a card shows,** as a small table.
  - **Opening a project:** it is built, then its tests are listed; the first open takes a few seconds.
  - **Running:** one test, a suite, or all; the environment picker; Stop; Output; "Log →".
  - **One run per project.**
  - **Where it keeps the list:** `~/.precept/dashboard-projects.json`.
  - **What happens when you close the dashboard:** runs it started stop.

  In **Start it**, say that the dashboard opens a link with a key, and that a second start prints the link. In **Security**, add the page key, and the note that the dashboard builds and runs projects only when you open them or press Run. In the troubleshooting table, add these rows:
  - "Open the link precept-dashboard printed": use the full link, key included.
  - "Update Precept to see suites and tags": the project uses an older Precept.
  - "Live status is unavailable": an older Precept, or `Dashboard:Enabled` false.

- [ ] **Step 2: `docs/site/filtering.md`.** Under `## Selecting from the command line`, add `--precept-tests <file>` (the IDs, one per line, combining with `--precept-filter`) and `--precept-list-json <file>` (with `--list-tests`: writes the listed tests as JSON, used by the dashboard). Keep it to a few lines, with one example each.

- [ ] **Step 3: The package README and the csproj `Description`** mention running tests from the dashboard. Links use the full site address.

- [ ] **Step 4: The spec's status line:** `Status: Built on feat/live-dashboard. Date: 2026-09-23.`

- [ ] **Step 5: `.claude/CLAUDE.md`.** Add a bullet under Architecture:

> **The dashboard runs projects, so its page needs a key.** `precept-dashboard` opens `/?key=…`, which becomes an `HttpOnly`, `SameSite=Strict` cookie that `/ui` and `/api` require — loopback is reachable by every account on the machine, and the dashboard now builds and runs code as its user. `Precept.Tooling` holds the project-reading code both tools use (moved out of `Precept.Mcp`); it is never packed on its own, and each tool package carries its dll. A run the dashboard starts gets `PRECEPT_DASHBOARD_LAUNCH`, and its `hello` carries that `launchId` and its `projectPath` (the `Precept.ProjectPath` runtime property, else a walk up from its output folder), which is how the project view follows the run it asked for and how a run is learned as a project. Commands from the page never carry a command line: the server builds every argument from the catalog and the project's own listing.

Also add `Precept.Tooling` to the architecture paragraph's list of projects, in one clause.

- [ ] **Step 6: The skill.** One paragraph: the dashboard's Projects tab lists local projects and runs a test, a suite or all in a chosen environment; `--precept-tests` and `--precept-list-json` exist.

- [ ] **Step 7: Build the docs:** `dotnet run --project eng/DocsBuilder`.

- [ ] **Step 8: Commit**

```bash
git add docs .claude/CLAUDE.md .github/skills src/Precept.Dashboard/Precept.Dashboard.csproj
git commit -m "docs: dashboard projects, the page key, and the two new runner options"
```

---

## Finishing

1. The full suite.
2. `eng/schema.sh --check`, `eng/set-version.sh --check` and `eng/release-notes.sh --check`.
3. `eng/verify-packages.sh`. Both tools install and start.
4. The controller's full walk-through in a real dashboard:
   - add `samples`;
   - open the sample;
   - run a test, then a suite, then all, in `staging`;
   - stop;
   - reload the page and check it is still in the project;
   - open it in a narrow width;
   - open it without the key and check it is refused.
5. Push only when the user asks.

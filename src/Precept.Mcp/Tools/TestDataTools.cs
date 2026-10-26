using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using Precept.Mcp.Projects;
using Precept.Tooling.Projects;

namespace Precept.Mcp.Tools;

/// <summary>
/// How a suite's data is written and read. Almost none of this is discoverable from the project:
/// the set a type reads is a naming convention, the overlay that loads is chosen by an environment
/// resolved five sources deep, and the data files are the one kind of Precept file that the build
/// does not copy to the output directory for you.
/// </summary>
[McpServerToolType]
internal static partial class TestDataTools
{
    [McpServerTool(Name = "precept_explain_testdata")]
    [Description("""
        Explains how to use the Precept.TestData package — data files and their environment overlays,
        the {{token}} generators that keep a rerun from colliding with itself, the type-to-set naming
        convention, factories that create records in the system under test and clean them up, and
        pools that lease a scarce record to one test at a time — and reports what a given project
        already has.

        Call this before writing or changing test data in a Precept project, before hard-coding a
        user or a client in a step definition, and when a lookup reports no item at a path. Given a
        project it also checks the failure that does not announce itself: data files are not copied
        to the output directory by Precept's targets, and a file left behind in the project directory
        reads exactly like a data set with the wrong keys in it.
        """)]
    public static async Task<string> ExplainTestData(
        [Description("Path to the test project's .csproj, or a directory containing exactly one. Omit for the guide alone.")]
        string? projectPath = null,
        [Description("A type name to resolve to the data set it reads, for example \"VehicleDto\" or \"TestUser\".")]
        string? typeName = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            return Render(context: null, typeName);
        }

        try
        {
            return Render(await ProjectContext.LoadAsync(projectPath, cancellationToken), typeName);
        }
        catch (ArgumentException ex)
        {
            return $"Could not inspect '{projectPath}': {ex.Message}";
        }
    }

    /// <summary>The body of <see cref="ExplainTestData"/>, once the project has been loaded.</summary>
    /// <param name="context">The project, or <see langword="null"/> for the guide on its own.</param>
    /// <param name="typeName">A type name to resolve to its set.</param>
    /// <param name="variable">Environment-variable lookup; the server's own process by default.</param>
    internal static string Render(ProjectContext? context, string? typeName = null, Func<string, string?>? variable = null)
    {
        var text = new StringBuilder();
        text.AppendLine(context is null
            ? "# Test data (Precept.TestData)"
            : $"# Test data for {context.ProjectFile.Name}");
        text.AppendLine();

        if (!string.IsNullOrWhiteSpace(typeName))
        {
            AppendSetName(text, typeName.Trim());
        }

        if (context is not null)
        {
            AppendProject(text, context, variable ?? System.Environment.GetEnvironmentVariable);
        }

        AppendGuide(text);

        text.AppendLine();
        text.AppendLine(context is null
            ? $"Note: written against the Precept {PreceptVersions.Server} this server carries."
            : $"Note: {PreceptVersions.Provenance(context)}");

        foreach (var note in context?.Notes ?? [])
        {
            text.AppendLine($"Note: {note}");
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>
    /// Which set a type reads, run through the module's own convention rather than described from
    /// memory. A name is all this server has, so the two overrides it cannot see are named too.
    /// </summary>
    private static void AppendSetName(StringBuilder text, string typeName)
    {
        var set = TestDataStore.ConventionalSetName(typeName);

        text.AppendLine($"## The set `{typeName}` reads");
        text.AppendLine();
        text.AppendLine($"`TestData.Get<{typeName}>(\"admin\")` reads **{set.ToLowerInvariant()}:admin**, and " +
                        $"`TestData.All<{typeName}>()` reads every item of **{set.ToLowerInvariant()}**.");
        text.AppendLine();
        text.AppendLine($"The convention drops a `Precept` or `Test` prefix and a `TestData`, `Data`, `Fixture`, " +
                        $"`Dto`, `Model` or `Record` suffix, then pluralises what is left: `{typeName}` gives " +
                        $"`{set}`. Lookups are case-insensitive, so a file written in lower case matches.");
        text.AppendLine();
        text.AppendLine("Two things override that, and neither is visible from the type's name alone: " +
                        $"`[TestDataSet(\"...\")]` on the type, and `data.Map<{typeName}>(\"...\")` at " +
                        "registration. A full path passed to `Get` — `\"vehicles:van\"` — bypasses the set " +
                        "entirely.");
        text.AppendLine();
    }

    private static void AppendProject(StringBuilder text, ProjectContext context, Func<string, string?> variable)
    {
        var environment = EnvironmentResolution.Resolve(context, requested: null, variable);
        var layout = TestDataLayout.For(context, environment.Value!);

        text.AppendLine("## What this project has");
        text.AppendLine();

        // A PackageReference is not the only way in: Precept's own samples reach the module by
        // ProjectReference, which the evaluated package identities do not list. A registration call
        // that compiles is the stronger evidence of the two, so it settles the question first.
        text.AppendLine(layout.Registrations.Count > 0 || context.References("Precept.TestData")
            ? "Package      : Precept.TestData is referenced."
            : context.Evaluated
                ? "Package      : Precept.TestData is NOT referenced — add " +
                  "<PackageReference Include=\"Precept.TestData\" /> before any of the below compiles."
                : "Package      : could not be told, because the project did not evaluate.");

        text.AppendLine(layout.Registrations.Count > 0
            ? $"Registration : services.AddPreceptTestData() in {string.Join(", ", layout.Registrations)}."
            : "Registration : services.AddPreceptTestData() is not called anywhere in this project. " +
              "The first TestData call throws saying so — loud rather than silent, but nothing works until it is added.");

        text.AppendLine($"Environment  : '{environment.Value}', from {environment.Source} — " +
                        (layout.Settings.EnvironmentOverlay
                            ? $"each data file also loads its .{environment.Value}.json overlay."
                            : $"{TestDataLayout.Section}:EnvironmentOverlay is false, so no overlay is loaded for any of them."));

        text.AppendLine();
        text.AppendLine(layout.Configured
            ? $"Data files, from the {TestDataLayout.Section} section of {PreceptSettings.BaseFileName}:"
            : $"Data files (the default — the {TestDataLayout.Section} section of {PreceptSettings.BaseFileName} names none):");
        text.AppendLine();

        foreach (var file in layout.Files)
        {
            text.AppendLine($"  {file.Name,-32} {Status(file)}");
        }

        AppendCopyWarning(text, context, layout);
        AppendSets(text, context, layout);

        text.AppendLine();
    }

    private static string Status(TestDataFile file) => (file.InProject, file.InOutput) switch
    {
        (true, true) => "in the project, in the output directory — loaded",
        (true, false) => "in the project, NOT in the output directory — see below",
        (false, true) => "in the output directory only — stale, or copied from elsewhere",
        (false, false) => "not found — a missing data file is not an error; it simply adds nothing",
    };

    /// <summary>
    /// The one failure here that is genuinely silent. Reported only once something has been built:
    /// on a fresh clone nothing is in the output directory yet, and saying so every time would be
    /// noise on the run where it is expected.
    /// </summary>
    private static void AppendCopyWarning(StringBuilder text, ProjectContext context, TestDataLayout layout)
    {
        if (!System.IO.Directory.Exists(context.OutputDirectory))
        {
            text.AppendLine();
            text.AppendLine("(The project has not been built, so whether these reach the output directory — " +
                            "which is where they are read from — could not be checked.)");
            return;
        }

        var missing = layout.NotCopied;

        if (missing.Count == 0)
        {
            return;
        }

        text.AppendLine();
        text.AppendLine($"{missing.Count} data file(s) are in the project and NOT in {layout.DataDirectory}, " +
                        "which is where the run reads them from. Every lookup into them fails with 'no item at " +
                        "...', which reads like a data set with the wrong keys rather than a file that was " +
                        "never there.");
        text.AppendLine();
        text.AppendLine("Precept.TestPlatform's targets copy precept*.json for you. They deliberately do not " +
                        "copy data files: the file names are yours to choose, and a glob broad enough to catch " +
                        "them would catch a consumer's own JSON too.");
        text.AppendLine();
        text.AppendLine("Fix: add to the project, then rebuild —");
        text.AppendLine();
        text.AppendLine("  <ItemGroup>");
        text.AppendLine("    <None Update=\"testdata*.json\" CopyToOutputDirectory=\"PreserveNewest\" />");
        text.AppendLine("  </ItemGroup>");
    }

    /// <summary>What is actually in the data files: the sets, which of them are pools, and the tokens used.</summary>
    private static void AppendSets(StringBuilder text, ProjectContext context, TestDataLayout layout)
    {
        foreach (var file in layout.Files.Where(file => file.InProject))
        {
            using var document = ReadJson(file.ProjectPath!);

            if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            text.AppendLine();
            text.AppendLine($"Sets in {file.Name}:");
            text.AppendLine();

            foreach (var set in document.RootElement.EnumerateObject())
            {
                text.AppendLine($"  {set.Name,-24} {Describe(set.Value)}");
            }

            AppendTokens(text, context, file.ProjectPath!);
        }
    }

    private static string Describe(JsonElement set) => set.ValueKind switch
    {
        JsonValueKind.Object => Keys(set),
        JsonValueKind.Array =>
            $"array of {set.GetArrayLength()} — a candidate for a pool: data.Pool<T>(\"...\") and TestData.LeaseAsync<T>(\"...\")",
        _ => "a single value",
    };

    /// <summary>
    /// The items of a set, named. Long sets are cut short: the reader is a model with a context
    /// window, and the hundredth key tells it nothing the first twelve did not.
    /// </summary>
    private static string Keys(JsonElement set)
    {
        var names = set.EnumerateObject().Select(item => item.Name).ToArray();

        if (names.Length == 0)
        {
            return "empty";
        }

        var shown = string.Join(", ", names.Take(12));

        return names.Length > 12
            ? $"{names.Length} item(s): {shown}, and {names.Length - 12} more"
            : $"{names.Length} item(s): {shown}";
    }

    /// <summary>
    /// The tokens a data file uses, and whether anything will expand them. An unknown token is not
    /// caught at load time — the throw comes when a test reads that one value, which can be a long
    /// way from the file that has the typo in it.
    /// </summary>
    private static void AppendTokens(StringBuilder text, ProjectContext context, string path)
    {
        string content;

        try
        {
            content = File.ReadAllText(path);
        }
        catch (IOException)
        {
            return;
        }

        var used = TokenPattern()
            .Matches(content)
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (used.Length == 0)
        {
            return;
        }

        var known = new TestDataTokens();

        text.AppendLine();
        text.AppendLine($"  Tokens used: {string.Join(", ", used.Select(token => $"{{{{{token}}}}}"))}");

        foreach (var token in used.Where(token => !known.Contains(token)))
        {
            var registered = context.SourceFiles.Any(file => TestDataLayout.Mentions(file, $"AddToken(\"{token}\""));

            text.AppendLine(registered
                ? $"  {{{{{token}}}}} is not built in; this project registers it with data.AddToken(\"{token}\", ...)."
                : $"  {{{{{token}}}}} is not a built-in token and nothing in this project registers one. Reading " +
                  "that value throws — at the moment a test asks for it, not when the file is loaded.");
        }
    }

    private static void AppendGuide(StringBuilder text)
    {
        var defaults = new TestDataSettings();

        text.AppendLine($$$"""
            ## Registering it

            ```csharp
            public void ConfigureServices(IServiceCollection services, PreceptSettings settings) =>
                services.AddPreceptTestData();
            ```

            Everything below has a default, so a suite whose data is plain JSON needs no callback at
            all. The module's types live in the `Precept` namespace, so a step definition that already
            uses Precept needs no further `using`.

            ## Reading data

            ```json
            // {{{defaults.Files[0]}}}, beside the test binary
            {
              "users":   { "admin": { "username": "admin@acme.test", "password": "{{env:ADMIN_PASSWORD}}" } },
              "clients": { "new":   { "name": "Acme {{unique}}", "email": "acme-{{unique}}@acme.test" } }
            }
            ```

            ```csharp
            var admin = TestData.Get<TestUser>("admin");        // users:admin
            var van = TestData.Get<Vehicle>("vehicles:van");    // or by full path
            var password = TestData.Value("users:admin:password");
            var everyone = TestData.All<TestUser>();
            ```

            `TestUser` reads `users`, `Vehicle` reads `vehicles`, `Company` reads `companies`: the set
            is the plural of the type name with a `Test` prefix and a `Data`/`Dto`/`Model` suffix
            dropped. Name it yourself with `[TestDataSet("people")]` on the type, or
            `data.Map<Person>("users")` at registration.

            **Data files must be copied to the output directory.** They are read from beside the test
            binary, and Precept's targets copy `precept*.json` but not these:

            ```xml
            <None Update="testdata*.json" CopyToOutputDirectory="PreserveNewest" />
            ```

            `Get<T>` is stable within one test: asking twice returns the same item, so the `{{unique}}`
            in a name and the one in an email agree and every step sees what the first one built.
            `New<T>` deliberately breaks that and reads another one with fresh values, which is how a
            scenario gets two different customers. A retry generates fresh values too — a test that
            failed on a duplicate key needs its rerun to stop colliding with what it already inserted.

            ## Environments and secrets

            `{{{defaults.Files[0]}}}` is overlaid by `testdata.{environment}.json` and then by
            `PRECEPT_TESTDATA__*` environment variables — the same order and the same environment
            Precept uses for settings (`precept_explain_environment` says which of the five sources
            picks it). An overlay only carries what differs:

            ```json
            // testdata.staging.json
            { "users": { "admin": { "username": "admin@staging.acme" } } }
            ```

            A password is what the environment variables are for:

            ```bash
            PRECEPT_TESTDATA__USERS__ADMIN__PASSWORD='...'
            ```

            `__` becomes the `:` separator, so that sets `users:admin:password` without it ever being
            written down in the repository. A data file that does not exist is not an error, which is
            what lets one environment carry data another does not have.

            ## Dynamic values

            Any value may carry `{{token}}` placeholders, expanded when the value is read rather than
            when the file is loaded — which is what stops a suite that inserts the same email address
            failing on its second run.

            | Token | Gives |
            | --- | --- |
            | `{{unique}}`, `{{unique:buyer}}` | A short id, stable within one test; a named one for when a scenario needs two. |
            | `{{run}}` | A short id that is the same for the whole run, for finding and deleting everything a run created. |
            | `{{guid}}`, `{{guid:N}}` | A GUID, optionally in a .NET format. |
            | `{{now}}`, `{{now:yyyy-MM-dd}}`, `{{now:+2d:HH:mm}}`, `{{today}}`, `{{yesterday}}`, `{{tomorrow}}` | A UTC timestamp, optionally shifted by `s`, `m`, `h`, `d`, `w`, `M` (months) or `y`, and formatted. Months and years go through the calendar. |
            | `{{date:-80y:-18y}}`, `{{date:2024-01-01:2024-12-31:dd/MM/yyyy}}` | A date between two bounds, each an offset or a yyyy-MM-dd date. |
            | `{{random}}`, `{{random:1000-9999}}` | A whole number, optionally in an inclusive range. |
            | `{{decimal:1.00-99.99}}` | A decimal in an inclusive range, with as many places as the bounds have. |
            | `{{bool}}` | `true` or `false`. |
            | `{{pick:red|green|blue}}` | One of the listed values. |
            | `{{digits:6}}`, `{{letters:8}}`, `{{alphanumeric:10}}`, `{{hex:16}}` | Random text of that length (eight by default); `:upper` for upper case. |
            | `{{env:BUILD_ID}}`, `{{env:BUILD_ID|local}}` | An environment variable, with an optional fallback. |
            | `{{setting:Api:BaseUrl}}` | A value from `{{{PreceptSettings.BaseFileName}}}`. |
            | `{{ref:users:admin:username}}` | Another test data value, so two records agree. |

            Only `{{unique}}` and `{{run}}` are stable on their own; every other generator is drawn
            afresh each time it is expanded, so `"Autotest_{{alphanumeric:5}}"` written in a When and
            again in a Then is two different names — use `{{unique}}` for that. A `#name` after any
            token remembers its value for the rest of the scope: `{{digits:6#code}}` agrees with itself
            wherever it appears. A literal `{{` is written `\{{`.

            Add one for whatever the domain needs — a VIN with a valid check digit, an IBAN:

            ```csharp
            services.AddPreceptTestData(data => data.AddToken("vin", c => Vin.Generate(c.Argument)));
            ```

            `TestData.Resolve("buyer-{{unique}}@acme.test")` expands tokens in a string that came from
            the feature file rather than from a data file; `TestData.Resolve<DateOnly>("{{today:-18y}}")`
            reads the result as a typed value, invariantly, and `TestData.Value<int>("orders:new:quantity")`
            does the same for a path. A step argument is never expanded on the step's behalf: the step
            definition calls `Resolve` on the arguments it wants resolved. A custom token memoises a
            run-wide value with `c.Store.RunScope.Value(name, generate)`.

            ## Data the tests have to create

            A template only goes so far — most data has to exist in the system under test. A factory
            says how to put it there and how to take it away:

            ```csharp
            services.AddPreceptTestData(data => data.Factory<Client>(
                create: async (_, client) => (await Rest.Post("/clients").WithJsonBody(client).SendAsync()).Json<Client>(),
                delete: (_, client) => Rest.Delete($"/clients/{client.Id}").SendAsync()));
            ```

            ```csharp
            var client = await TestData.CreateAsync<Client>("new");
            ```

            The template comes from `clients:new`, the factory creates it through whatever the suite
            already uses, and the delete runs when the test ends — after `[AfterTest]`, whatever the
            verdict was.

            | Call | Lifetime |
            | --- | --- |
            | `CreateAsync<T>(key)` | One per call, removed when the test ends. |
            | `GetOrCreateAsync<T>(key)` | One per test, however many steps ask for it. |
            | `SharedAsync<T>(key)` | One per run, removed when the run ends. Read-only: parallel tests share it. |

            ## Pooled data

            Some data can be neither generated nor shared: three pre-provisioned accounts on a partner
            system, a handful of licensed vehicles. A set written as an array is a pool, and a test
            takes one for its own:

            ```json
            { "drivers": [ { "username": "driver-one" }, { "username": "driver-two" } ] }
            ```

            ```csharp
            var driver = await TestData.LeaseAsync<TestUser>("drivers");
            await signIn.SignInAsync(driver.Value.Username, driver.Value.Password);
            ```

            Nothing else holds that item until the lease is released, which happens when the test ends
            — a scenario that throws does not take an account down with it. Dispose the lease to give
            it back sooner. When every item is in use the next test waits, and gives up after
            `{{{TestDataLayout.Section}}}:LeaseTimeoutMilliseconds` (default {{{defaults.LeaseTimeoutMilliseconds}}})
            with an **inconclusive** verdict rather than a failure: running out of accounts is an
            environment problem, not a defect in the code under test.

            ## From Gherkin

            Steps name the data, so the feature file says what the scenario means rather than what the
            credentials are:

            ```gherkin
            Given I am signed in as the "admin" user
            ```

            ```csharp
            [Given("I am signed in as the {string} user")]
            public Task SignIn(string key)
            {
                var user = TestData.Get<TestUser>(key);
                return signIn.SignInAsync(user.Username, user.Password);
            }
            ```

            ## Settings

            The `{{{TestDataLayout.Section}}}` section of `{{{PreceptSettings.BaseFileName}}}` configures the module.
            The data itself lives in its own files, so a data set can be replaced per environment
            without touching run settings, and a large body of fixtures does not drown the handful of
            knobs in the settings file.

            ```json
            {
              "{{{TestDataLayout.Section}}}": {
                "Directory": "{{{defaults.Directory}}}",
                "Files": [ "{{{defaults.Files[0]}}}", "vehicles.json" ],
                "EnvironmentOverlay": {{{(defaults.EnvironmentOverlay ? "true" : "false")}}},
                "LeaseTimeoutMilliseconds": {{{defaults.LeaseTimeoutMilliseconds}}}
              }
            }
            ```

            `Directory` is relative to the test binary. `Files` are applied in order, each followed by
            its own overlay, so a later file wins over an earlier one; `data.AddJsonFile("vehicles.json")`
            at registration does the same from code.
            """);
    }


    private static JsonDocument? ReadJson(string path)
    {
        try
        {
            return JsonDocument.Parse(
                File.ReadAllText(path),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>The name of a <c>{{token}}</c>, up to the colon that starts its argument.</summary>
    // A backslash before the braces is the escape for a literal {{, so what follows is text the
    // system under test will see, not a token anybody has to expand.
    [GeneratedRegex(@"(?<!\\)\{\{\s*([A-Za-z0-9_.-]+)")]
    private static partial Regex TokenPattern();
}

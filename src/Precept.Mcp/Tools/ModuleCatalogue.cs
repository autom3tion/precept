namespace Precept.Mcp.Tools;

internal static class ModuleCatalogue
{
    /// <summary>One module, as the server knows it.</summary>
    /// <param name="Package">The package id, which is also how it is named in the answer.</param>
    /// <param name="Summary">What it is for, in a sentence.</param>
    /// <param name="Registration">The line that takes it up, or <see langword="null"/> if there is none.</param>
    /// <param name="Call">The method name to search a project's sources for.</param>
    /// <param name="EntryPoint">The static type tests reach it through.</param>
    /// <param name="Settings">Its settings type, whose real defaults are reported.</param>
    /// <param name="Section">An explicit section name, for the two that are not the type's own.</param>
    /// <param name="Assertions">A type in the assembly whose assertions should be listed.</param>
    /// <param name="Example">A worked example, kept short enough to read whole.</param>
    /// <param name="Gotcha">The thing about this module that costs someone an afternoon.</param>
    /// <param name="Docs">The page of the documentation site with the full story.</param>
    /// <param name="Installable">False for the packages a project does not add by hand.</param>
    /// <param name="Screenplay">
    /// Any type from the assembly whose screenplay surface should be listed, or
    /// <see langword="null"/> for a module that has none.
    /// </param>
    internal sealed record Module(
        string Package,
        string Summary,
        string? Registration,
        string? Call,
        Type? EntryPoint,
        Type? Settings,
        string? Section,
        Type? Assertions,
        string Example,
        string Gotcha,
        string Docs,
        bool Installable = true,
        Type? Screenplay = null)
    {
        /// <summary>Whether a name the caller typed means this module.</summary>
        public bool Matches(string name)
        {
            var wanted = name.Trim().Replace("Precept.", string.Empty, StringComparison.OrdinalIgnoreCase);

            return Package.Contains(wanted, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Stands in for a section name where the settings are the file's top level.</summary>
    internal const string Root = "(root)";

    /// <summary>
    /// Every settings section Precept ships: the configuration path it binds to —
    /// <see langword="null"/> for the file's top level — and the type that declares its keys.
    /// </summary>
    /// <remarks>
    /// The catalogue below is the repository's one list of "every section of precept.json", and it
    /// is kept honest by the module descriptions being read out of the same entries. The JSON schema
    /// published for precept.json is generated from this, rather than from a list of its own, so the
    /// release that adds a setting cannot ship a schema that warns about it.
    /// </remarks>
    internal static IEnumerable<(string? Section, Type Settings)> SettingsSections =>
        Entries
            .Where(entry => entry.Settings is not null)
            .Select(entry => (
                Section: entry.Section == Root
                    ? null
                    : entry.Section ?? PreceptSettings.SectionNameFor(entry.Settings!),
                Settings: entry.Settings!));

    private const string Site = "https://autom3tion.github.io/precept-docs/";

    internal static IReadOnlyList<Module> Entries { get; } =
    [
        new(
            "Precept.TestPlatform",
            "The runner: the ITestFramework implementation that discovers and executes a suite on " +
            "Microsoft.Testing.Platform. Every test project references this one, and it brings Core with it.",
            null,
            null,
            null,
            typeof(PreceptSettings),
            Root,
            null,
            """
            ```csharp
            // Any file of the test project. The run finds the class by itself, and there is at most one.
            public sealed class Startup : IPreceptStartup
            {
                public void ConfigureServices(IServiceCollection services, PreceptSettings settings) =>
                    services.AddPreceptApi();   // one line for each module the suite uses
            }
            ```
            """,
            "The package generates the entry point, so do not write a Program.cs. " +
            "`dotnet test` needs the platform runner declared — a global.json with " +
            "{\"test\": {\"runner\": \"Microsoft.Testing.Platform\"}} — or it fails outright on the .NET 10 " +
            "SDK. From a `.runsettings` file only the environment variables can be used, by passing it with " +
            "--precept-variables. precept_diagnose_project " +
            "checks both.",
            $"{Site}running.html"),

        new(
            "Precept.Core",
            "Attributes, PreceptTestContext, settings and the assertion engine. Everything a test " +
            "project sees that is not a module. It arrives with Precept.TestPlatform; reference it " +
            "directly only for a shared step library or a reporter of your own.",
            null,
            null,
            null,
            null,
            null,
            typeof(Assert),
            """
            ```csharp
            [TestSuite("Checkout")]
            public class CheckoutTests
            {
                [Test("A basket totals its lines")]
                public async Task Totals() => await Assert.That(Basket.Total).ToBeEqualAsync(42.00m);
            }
            ```
            """,
            "Assertions are always `await Assert.That(x).ToBeSomethingAsync(y)` — never a `.Should()` " +
            "on the value and never a synchronous overload, so that a waiting assertion and an " +
            "immediate one read the same. `Assert.Eventually` polls; `Assert.MultipleAsync` collects.",
            $"{Site}assertions.html",
            Installable: false),

        new(
            "Precept.Api",
            "HTTP for tests: a fluent request builder over one HttpClient per run, with the response " +
            "as an assertable subject.",
            "services.AddPreceptApi();",
            "AddPreceptApi",
            typeof(Rest),
            typeof(PreceptApiSettings),
            null,
            typeof(Rest),
            """
            ```csharp
            var response = await Rest.Post("/orders")
                .WithJsonBody(new { sku = "A1", quantity = 2 })
                .SendAsync();

            await Assert.That(response).ToHaveStatusAsync(HttpStatusCode.Created);
            await Assert.That(response).ToHaveJsonValueAsync("status", "pending");
            ```
            """,
            "A path is resolved against Api:BaseUrl, so a suite pointed at the wrong environment " +
            "sends perfectly good requests to the wrong host. precept_explain_environment says which " +
            "overlay supplied it.",
            $"{Site}assertions.html#on-a-response"),

        new(
            "Precept.Web",
            "Playwright for tests: one browser session per test — or several, one per signed-in user " +
            "— page objects by injection, and assertions that push waiting down into Playwright " +
            "rather than retrying on top of it.",
            "services.AddPreceptWeb();",
            "AddPreceptWeb",
            typeof(Browser),
            typeof(PreceptWebSettings),
            null,
            typeof(Browser),
            """
            ```csharp
            var page = await Browser.PageAsync();
            await page.GotoAsync("/checkout");

            await Assert.That(page.GetByRole(AriaRole.Button, new() { Name = "Pay" })).ToBeEnabledAsync();
            ```
            """,
            "The browsers are not in the package, so the first launch installs the one Web:Browser " +
            "names and launches again; Web:InstallBrowsers set to Never fails instead, in Playwright's " +
            "own words. Web:Browser takes a channel as well as an engine — 'edge' and 'chrome' drive " +
            "the machine's own installation rather than Playwright's Chromium. A test that reaches " +
            "context.Page without having started a session fails saying so — [BeforeTest] " +
            "Browser.StartAsync(), or call Browser.PageAsync(). Signing in once for the whole run is " +
            "BrowserFactory.NewSessionAsync() plus SaveStorageStateAsync() from IPreceptStartup." +
            "BeforeRunAsync — Browser itself needs a test, which a run-level hook has not got. This " +
            "package is page objects only: driving the browser as an actor is Precept.Screenplay, a " +
            "separate package a page-object suite never installs — ask about that one for it.",
            $"{Site}browsers.html"),

        new(
            "Precept.Screenplay",
            "The screenplay pattern: actors who hold abilities, interactions that read as intent " +
            "rather than as clicks, and questions an actor is asked about what they can see. It " +
            "brings Precept.Web with it, which is what the browser interactions are carried out " +
            "through.",
            null,
            null,
            typeof(Actor),
            null,
            null,
            null,
            """
            ```csharp
            var alice = await Actor.Named("alice").WhoCanBrowseTheWebAsync();

            await alice.AttemptsToAsync(
                Navigate.To("/login"),
                Enter.The("ada@example.com").Into(SignInPage.Email),
                Click.On(SignInPage.Submit));

            await Assert.That(alice.Sees(Dashboard.Greeting)).ToHaveTextAsync("Hello, Ada");
            ```
            """,
            "There is nothing to register: an actor is created by Actor.Named inside a test, and " +
            "outside one — a run-level hook — it throws, because an actor's lifetime is a test's. A " +
            "retry is a new test context and therefore a new cast, deliberately. The browser types " +
            "live in Precept.Screenplay.Web and the actor types in Precept.Screenplay — neither in " +
            "the root Precept namespace the rest of the framework uses; an " +
            "element there is a Target, resolved against whichever actor is looking, and " +
            "actor.Sees(target) hands back the locator so Precept.Web's page assertions still apply. " +
            "A step that says 'the user' rather than a name uses Actor.Current — whoever Actor.Named " +
            "last brought on, which is how a scenario that names its subject once in the Given is " +
            "bound without every later step taking a name it has not got. " +
            "Every browser interaction takes Playwright's own options through .With(...) — " +
            "Click.On(x).With(new() { Button = MouseButton.Right }) — and anything the package has " +
            "not named is Do.OnThePage(description, page => ...), Do.On(target, description, el => ...) " +
            "or, for a value, Ask.OnThePage/Ask.About; there is one interaction per Playwright method " +
            "and no wait for a fixed length of time.",
            $"{Site}screenplay.html",
            Screenplay: typeof(BrowseTheWeb)),

        new(
            "Precept.Data",
            "The database as a test fixture: connections by name, scalar and row queries, and work " +
            "inside a transaction that is rolled back afterwards.",
            "services.AddPreceptData(cs => new NpgsqlConnection(cs));",
            "AddPreceptData",
            typeof(Db),
            null,
            null,
            null,
            """
            ```csharp
            services.AddPreceptData(cs => new NpgsqlConnection(cs));   // in ConfigureServices

            var orders = await Db.ScalarAsync<long>("select count(*) from orders where sku = @sku", ("sku", "A1"));
            await Assert.That(orders).ToBeEqualAsync(1);
            ```
            """,
            "The module has no settings section of its own: it is handed a factory, and the " +
            "connection strings come from wherever that factory reads them — normally your own " +
            "settings type bound from precept.json. Db still carries the older ShouldReturnRowCountAsync " +
            "helper that throws on its own rather than a Subject<T> assertion.",
            $"{Site}Precept.Data.html"),

        new(
            "Precept.Grpc",
            "gRPC for tests: channels and typed clients by address, call options with deadlines and " +
            "metadata, and helpers for the failure cases.",
            "services.AddPreceptGrpc();",
            "AddPreceptGrpc",
            typeof(Rpc),
            typeof(PreceptGrpcSettings),
            null,
            typeof(Rpc),
            """
            ```csharp
            var greeter = Rpc.Client<Greeter.GreeterClient>();
            var reply = await greeter.SayHelloAsync(new HelloRequest { Name = "Ada" }, Rpc.Options());

            await Assert.That(reply.Message).ToContainAsync("Ada");
            ```
            """,
            "Rpc.ShouldFailAsync and the Status helpers throw on their own rather than going through " +
            "Assert.That — this module has not moved onto Subject<T> yet.",
            $"{Site}Precept.Grpc.html"),

        new(
            "Precept.Containers",
            "Testcontainers for a suite: a dependency started once per run, with its address handed " +
            "to the tests — and an override so the same suite runs against a deployed environment.",
            "services.AddPreceptContainers(host => host.Register(...));",
            "AddPreceptContainers",
            null,
            null,
            null,
            null,
            """
            ```csharp
            services.AddPreceptContainers(host => host.Register(
                "greeter",
                "my/greeter:latest",
                c => c.WithPortBinding(5000, true)
                      .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(5000)),
                addressOverride: settings.Configuration["Greeter:Address"]));
            ```
            """,
            "addressOverride is what keeps the suite honest in CI: when it is set the container is " +
            "never started and the tests talk to the deployed thing, so a run that quietly did not " +
            "need Docker looks identical to one that did.",
            $"{Site}containers.html"),

        new(
            "Precept.TestData",
            "The users, clients and vehicles a scenario needs: data sets per environment, dynamic " +
            "{{token}} values, factories that create and clean up records, pools leased to one test " +
            "at a time. precept_explain_testdata covers this module in full.",
            "services.AddPreceptTestData();",
            "AddPreceptTestData",
            typeof(TestData),
            typeof(TestDataSettings),
            null,
            null,
            """
            ```csharp
            var admin = TestData.Get<TestUser>("admin");        // users:admin from testdata.json
            var client = await TestData.CreateAsync<Client>("new");
            ```
            """,
            "Data files are read from beside the test binary and Precept's targets do not copy them " +
            "— a testdata.json left in the project directory loads nothing and every lookup fails as " +
            "though the keys were wrong. precept_diagnose_project reports it as PMCP009.",
            $"{Site}test-data.html"),

        new(
            "Precept.Files",
            "Excel, CSV, JSON and XML files: a workbook or a CSV written from a Gherkin table or a " +
            "query result, a row appended to what the system under test already has, a file read " +
            "back as rows, and JSON and XML built, queried, changed in place and asserted on — a " +
            "sheet, a CSV and a JSON array sharing one model and one set of row assertions.",
            "services.AddPreceptFiles();",
            "AddPreceptFiles",
            typeof(Excel),
            typeof(PreceptFilesSettings),
            null,
            typeof(Excel),
            """
            ```csharp
            var path = await Excel.WriteAsync("clients.xlsx", table.Rows, sheet: "Clients");   // table is a Reqnroll DataTable

            await Excel.Open("export.xlsx").Sheet("Clients").AddRow(new { Name = "Acme", Email = "acme@example.test" }).SaveAsync();
            await Assert.That(Excel.Open("export.xlsx").Sheet("Clients")).ToContainRowsAsync(table.Rows);

            var order = Json.New().Set("customer.id", 42).Set("lines", Json.Array(table.Rows));
            await Assert.That(Json.Parse(body).At("lines")).ToContainRowsAsync(table.Rows);

            var shipment = Xml.Load("shipment.xml").WithDefaultNamespace("s");
            await Assert.That(shipment).ToHaveValueAsync("/s:shipment/s:status", "accepted");
            ```
            """,
            "Rows are anything dictionary-shaped — table.Rows, a Db.QueryAsync result, dictionaries " +
            "— or objects, one column per property, and the package never references Reqnroll. A bare " +
            "file name is written into the running test's artifact directory, not the working " +
            "directory, and attached to the test: the path SaveAsync returns is the one to hand to an " +
            "upload. Rows land under the column whose name matches theirs, loosely, and a name the " +
            "header lacks becomes a new column on the right rather than an error — so a typo in a " +
            "table header adds a column. A row's cells are inferred into numbers, booleans and dates " +
            "(Files:InferCellTypes) because a table has only text; a value set directly — " +
            "json.Set(\"id\", \"42\") — is written as the type it has. JSON paths are " +
            "Precept.Api's: data.items[0].name, or data.items.0.name. An XPath cannot see a default " +
            "namespace: bind one with WithDefaultNamespace(\"x\") and write /x:order, or the query " +
            "finds nothing and the assertion says why. Xml.Elements(name, rows) and Json.Array(rows) " +
            "are the data-table-to-document shapes; CSV has no types, so every cell reads as text.",
            $"{Site}files.html"),

        new(
            "Precept.Reporting.ReportPortal",
            "Reports each run to ReportPortal: a launch, a test item per test, logs and attachments.",
            "services.AddPreceptReportPortalReporting();",
            "AddPreceptReportPortalReporting",
            null,
            typeof(PreceptReportPortalSettings),
            "Reporting:ReportPortal",
            null,
            """
            ```json
            {
              "Reporting": {
                "ReportPortal": { "Endpoint": "https://rp.example.com", "Project": "acme", "ApiKey": "..." }
              }
            }
            ```
            """,
            "CiOnly defaults to true, and the dispatcher drops a CiOnly reporter before starting it " +
            "when the run is not CI — so a laptop run posts nothing and, deliberately, does not " +
            "complain about the key that machine was never given. Set PRECEPT_ISCONTINUOUSINTEGRATION=true " +
            "to exercise it locally.",
            $"{Site}reporting.html"),

        new(
            "Precept.Reporting.Teams",
            "Posts a run summary to a Teams channel as an Adaptive Card, in one of four layouts.",
            "services.AddPreceptTeamsReporting();",
            "AddPreceptTeamsReporting",
            null,
            typeof(PreceptTeamsSettings),
            "Reporting:Teams",
            null,
            """
            ```json
            { "Reporting": { "Teams": { "WebhookUrl": "https://...", "Variant": "Summary" } } }
            ```
            """,
            "Same CI gate as the other reporters: configured and silent on a developer machine is the " +
            "designed behaviour, not a fault. precept_diagnose_project reports it as PMCP007.",
            $"{Site}reporting.html"),

        new(
            "Precept.Reporting.AzureDevOps",
            "Files the results as an Azure DevOps test run, linked to the Test Case work items the " +
            "scenarios name.",
            "services.AddPreceptAzureDevOpsReporting();",
            "AddPreceptAzureDevOpsReporting",
            null,
            typeof(PreceptAzureDevOpsSettings),
            "Reporting:AzureDevOps",
            null,
            """
            ```json
            {
              "Reporting": {
                "AzureDevOps": { "OrganizationUrl": "https://dev.azure.com/acme", "Project": "web", "PersonalAccessToken": "..." }
              }
            }
            ```
            """,
            "Same CI gate as the other reporters. A scenario reaches a Test Case by its tag, so a " +
            "renamed tag files results against nothing without failing.",
            $"{Site}reporting.html"),

        new(
            "Precept.Reqnroll",
            "Gherkin: the generator plugin that turns .feature files into [TestSuite] classes at " +
            "build time, plus the runtime plugin that routes Reqnroll's step trace into the test's log. " +
            "Reqnroll is configured from the Reqnroll section of precept.json, read by the plugins " +
            "themselves — there is no registration call, and no reqnroll.json to keep.",
            null,
            null,
            null,
            typeof(PreceptReqnrollSettings),
            null,
            null,
            """
            ```xml
            <PackageReference Include="Precept.Reqnroll" />
            ```
            ```gherkin
            Feature: Checkout
              Scenario: A customer checks out
                Given I have a basket
                When I check out
                Then the order should be confirmed
            ```
            """,
            "The generator runs in MSBuild, so nothing here is referenced at runtime — and when its " +
            "targets do not reach the project the feature files compile to nothing: green build, " +
            "green run, empty suite. Reqnroll also caches code-behind against the feature file, so " +
            "changing the generator regenerates nothing until **/*.feature.cs is deleted. " +
            "precept_diagnose_project reports both as PMCP001 and PMCP002.",
            $"{Site}writing-tests.html#gherkin"),
    ];
}

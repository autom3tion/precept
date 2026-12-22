using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Server;
using Precept.Api;
using Precept.Assertions;
using Precept.Data;
using Precept.Files;
using Precept.Grpc;
using Precept.Mcp.Projects;
using Precept.Reporting.AzureDevOps;
using Precept.Reporting.ReportPortal;
using Precept.Reporting.Teams;
using Precept.Reqnroll;
using Precept.Screenplay;
using Precept.Screenplay.Web;
using Precept.Tooling.Projects;
using Precept.Web;

namespace Precept.Mcp.Tools;

/// <summary>
/// What each Precept module offers and how a test project takes it up.
/// </summary>
/// <remarks>
/// The server references every module rather than describing them, so the settings sections, their
/// defaults, the entry points and the assertions listed here are read out of the assemblies that
/// implement them. A hand-written list of any of those is wrong one release later, and wrong in the
/// way that costs the most: confidently, in an answer an agent will write code against.
/// </remarks>
[McpServerToolType]
internal static class ModuleTools
{
    [McpServerTool(Name = "precept_explain_module")]
    [Description("""
        Describes a Precept module — what it does, the package, the one-line registration, its entry
        point and settings section with real defaults, the assertions it adds, and the thing about it
        that catches people out. Given a project it also reports which modules that project already
        references, registers and configures.

        Call this before adding a capability to a Precept test project — HTTP calls, a browser, a
        database, gRPC, containers, test data, Excel, CSV, JSON or XML files, reporting — and before writing an assertion, to see
        what that module actually offers rather than guessing at a method name. Called with no
        module, it lists all of them; that is the fastest way to see what a project is not yet using.
        """)]
    public static async Task<string> ExplainModule(
        [Description("Module or package name, for example \"Web\", \"Precept.Api\" or \"reportportal\". Omit to list every module.")]
        string? module = null,
        [Description("Path to the test project's .csproj, or a directory containing exactly one. Omit for the description alone.")]
        string? projectPath = null,
        CancellationToken cancellationToken = default)
    {
        ProjectContext? context = null;

        if (!string.IsNullOrWhiteSpace(projectPath))
        {
            try
            {
                context = await ProjectContext.LoadAsync(projectPath, cancellationToken);
            }
            catch (ArgumentException ex)
            {
                return $"Could not inspect '{projectPath}': {ex.Message}";
            }
        }

        return Render(module, context);
    }

    /// <summary>The body of <see cref="ExplainModule"/>, once the project has been loaded.</summary>
    /// <param name="module">The module asked about, or <see langword="null"/> to list them all.</param>
    /// <param name="context">The project, or <see langword="null"/> for the description alone.</param>
    internal static string Render(string? module, ProjectContext? context)
    {
        if (string.IsNullOrWhiteSpace(module))
        {
            return RenderCatalogue(context);
        }

        var matches = Catalogue.Where(entry => entry.Matches(module)).ToArray();

        if (matches.Length == 0)
        {
            return $"""
                No Precept module matches '{module}'.

                {string.Join('\n', Catalogue.Select(entry => $"  {entry.Package}"))}
                """;
        }

        return string.Join("\n\n", matches.Select(match => RenderModule(match, context)));
    }

    private static string RenderCatalogue(ProjectContext? context)
    {
        var text = new StringBuilder();
        text.AppendLine(context is null
            ? "# Precept modules"
            : $"# Precept modules in {context.ProjectFile.Name}");
        text.AppendLine();
        text.AppendLine("A module is taken up by one line in IPreceptStartup.ConfigureServices — bar " +
                        "Precept.Screenplay, which is a way of writing tests rather than something to " +
                        "register. Ask about any of them by name for the settings, the entry point and " +
                        "the assertions it adds.");
        text.AppendLine();

        foreach (var entry in Catalogue)
        {
            text.AppendLine($"## {entry.Package}");
            text.AppendLine();
            text.AppendLine(entry.Summary);

            if (entry.Registration is { } registration)
            {
                text.AppendLine();
                text.AppendLine($"    {registration}");
            }

            if (context is not null)
            {
                text.AppendLine();
                text.AppendLine(Status(entry, context));
            }

            text.AppendLine();
        }

        if (context is not null)
        {
            text.AppendLine($"Note: {PreceptVersions.Provenance(context)}");
        }

        return text.ToString().TrimEnd();
    }

    private static string RenderModule(Module entry, ProjectContext? context)
    {
        var text = new StringBuilder();
        text.AppendLine($"# {entry.Package}");
        text.AppendLine();
        text.AppendLine(entry.Summary);
        text.AppendLine();

        if (entry.Installable)
        {
            text.AppendLine($"Install     : dotnet add package {entry.Package}");
        }

        if (entry.Registration is { } registration)
        {
            text.AppendLine($"Register    : {registration}");
        }

        if (entry.EntryPoint is { } entryPoint)
        {
            var api = StaticMethods(entryPoint);

            text.AppendLine($"Entry point : {entryPoint.Name}" +
                            (api.Length > 0 ? $" — {string.Join(", ", api)}" : string.Empty));
        }

        AppendSettings(text, entry);
        AppendAssertions(text, entry);
        AppendScreenplay(text, entry);

        text.AppendLine();
        text.AppendLine("Example:");
        text.AppendLine();
        text.AppendLine(entry.Example.TrimEnd());
        text.AppendLine();
        text.AppendLine($"Watch out: {entry.Gotcha}");

        if (context is not null)
        {
            text.AppendLine();
            text.AppendLine($"In this project: {Status(entry, context)}");
        }

        text.AppendLine();
        text.AppendLine($"Full documentation: {entry.Docs}");
        text.AppendLine(context is null
            ? $"Note: read out of the Precept {PreceptVersions.Server} this server carries."
            : $"Note: {PreceptVersions.Provenance(context)}");

        return text.ToString().TrimEnd();
    }

    /// <summary>The module's settings section, its keys and their defaults, from the settings type itself.</summary>
    private static void AppendSettings(StringBuilder text, Module entry)
    {
        if (entry.Settings is not { } type)
        {
            text.AppendLine("Settings    : none — this module is configured in code, at registration.");
            return;
        }

        var section = entry.Section ?? PreceptSettings.SectionNameFor(type);

        text.AppendLine(section == Root
            ? $"Settings    : the top level of {PreceptSettings.BaseFileName}, overridable as PRECEPT_<KEY>"
            : $"Settings    : \"{section}\" section of {PreceptSettings.BaseFileName}, " +
              $"overridable as PRECEPT_{section.Replace(':', '_').ToUpperInvariant()}__<KEY>");

        object? defaults;

        try
        {
            defaults = Activator.CreateInstance(type);
        }
        catch (MissingMethodException)
        {
            return;
        }

        // A public setter is what makes a property bindable, and it is also what separates a setting
        // from a value the run computes: PreceptSettings.BasePath and .Configuration are read-only
        // and belong to whichever process is asking — this one, whose paths mean nothing here.
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(property => property is { CanRead: true, SetMethod.IsPublic: true }))
        {
            text.AppendLine($"                {property.Name,-28} {Value(property, defaults)}");
        }
    }

    /// <summary>A default, rendered as the settings file would carry it.</summary>
    private static string Value(PropertyInfo property, object? defaults)
    {
        // A nested settings object is a section of its own, and printing its ToString() would be a
        // type name pretending to be a value. The key is the *property* name: the root object is
        // bound whole, so PreceptAssertionSettings arrives under "Assertions" here even though
        // SectionNameFor calls it "Assertion" when it is read on its own.
        if (property.PropertyType.Namespace == typeof(PreceptSettings).Namespace &&
            property.PropertyType.Name.EndsWith("Settings", StringComparison.Ordinal))
        {
            return $"(the \"{property.Name}\" sub-section)";
        }

        object? value;

        try
        {
            value = defaults is null ? null : property.GetValue(defaults);
        }
        catch (TargetInvocationException)
        {
            return "(computed)";
        }

        return value switch
        {
            null => "(unset)",
            string { Length: 0 } => "(empty)",
            string text => $"\"{text}\"",
            bool flag => flag ? "true" : "false",
            System.Collections.IEnumerable items and not string => items.Cast<object?>().ToArray() switch
            {
                { Length: 0 } => "(none)",
                var entries => $"[ {string.Join(", ", entries.Select(entry => $"\"{entry}\""))} ]",
            },
            _ => value.ToString() ?? "(unset)",
        };
    }

    /// <summary>
    /// The assertions a module adds, found by their shape: an extension method whose subject is a
    /// <see cref="Subject{T}"/>. Everything cross-cutting lives in the runner, so this is the whole
    /// surface a module contributes.
    /// </summary>
    private static void AppendAssertions(StringBuilder text, Module entry)
    {
        if (entry.Assertions is not { } marker)
        {
            return;
        }

        var groups = Types(marker.Assembly)
            .Where(type => type is { IsAbstract: true, IsSealed: true, IsPublic: true })
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(method => method.IsDefined(typeof(ExtensionAttribute), inherit: false))
            .Select(method => (Method: method, Subject: SubjectOf(method)))
            .Where(pair => pair.Subject is not null)
            .GroupBy(pair => pair.Subject!.Name, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .ToArray();

        foreach (var group in groups)
        {
            var names = group
                .Select(pair => pair.Method.Name)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal);

            text.AppendLine($"Assertions  : on Subject<{group.Key}> — {string.Join(", ", names)}");
        }
    }

    /// <summary>
    /// The screenplay surface a module adds, found by shape: what an actor can be granted, what they
    /// can be asked to do, what they can be asked about, and what the module hangs off
    /// <see cref="Actor"/> itself.
    /// </summary>
    /// <remarks>
    /// Read out of the assembly for the same reason the assertions are. A module's interactions are
    /// exactly the kind of list that grows a release at a time, and an agent writing a step against
    /// a remembered one gets a compile error at best.
    /// </remarks>
    private static void AppendScreenplay(StringBuilder text, Module entry)
    {
        if (entry.Screenplay is not { } marker)
        {
            return;
        }

        var types = Types(marker.Assembly).Where(type => type.IsPublic).ToArray();

        AppendScreenplayTypes(text, "Abilities   ", types.Where(type => Implements(type, typeof(IAbility))));
        AppendScreenplayTypes(text, "Interactions", types.Where(type => Implements(type, typeof(IInteraction))));
        AppendScreenplayTypes(text, "Questions   ", types.Where(Asks));

        var onActor = types
            .Where(type => type is { IsAbstract: true, IsSealed: true })
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(method => method.IsDefined(typeof(ExtensionAttribute), inherit: false))
            .Where(method => method.GetParameters().FirstOrDefault()?.ParameterType == typeof(Actor))
            .Select(method => method.Name)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        if (onActor.Length > 0)
        {
            text.AppendLine($"On an actor : {string.Join(", ", onActor)}");
        }
    }

    /// <summary>One line of screenplay types, each with the members it is reached through.</summary>
    private static void AppendScreenplayTypes(StringBuilder text, string label, IEnumerable<Type> types)
    {
        var rendered = types
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .Select(type => StaticSurface(type) switch
            {
                { Length: 0 } => type.Name,
                var members => $"{type.Name}.{string.Join("/", members)}",
            })
            .ToArray();

        if (rendered.Length > 0)
        {
            text.AppendLine($"{label}: {string.Join(", ", rendered)}");
        }
    }

    private static bool Implements(Type type, Type contract) =>
        type is { IsAbstract: false, IsInterface: false } && contract.IsAssignableFrom(type);

    /// <summary>Whether the type answers a question, whatever it answers with.</summary>
    private static bool Asks(Type type) =>
        type is { IsAbstract: false, IsInterface: false } &&
        type.GetInterfaces().Any(contract =>
            contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IQuestion<>));

    /// <summary>
    /// What a screenplay type is reached through — its static factories, and the single instance a
    /// parameterless interaction exposes instead of one.
    /// </summary>
    private static string[] StaticSurface(Type type) =>
        [
            .. type.GetMembers(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(member => member is MethodInfo { IsSpecialName: false } or PropertyInfo or FieldInfo)
                .Select(member => member.Name)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];

    /// <summary>The <c>T</c> of a <c>Subject&lt;T&gt;</c> first parameter, or <see langword="null"/>.</summary>
    private static Type? SubjectOf(MethodInfo method) =>
        method.GetParameters().FirstOrDefault()?.ParameterType is { IsGenericType: true } parameter &&
        parameter.GetGenericTypeDefinition() == typeof(Subject<>)
            ? parameter.GetGenericArguments()[0]
            : null;

    private static string[] StaticMethods(Type type) =>
        [
            .. type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(method => !method.IsSpecialName)
                .Where(method => !method.IsDefined(typeof(ExtensionAttribute), inherit: false))
                .Select(method => method.Name)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];

    /// <summary>
    /// An assembly's types, tolerating the ones that will not load. A module whose optional
    /// dependency is absent should cost the answer that module's assertions, not the whole tool.
    /// </summary>
    private static IEnumerable<Type> Types(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.OfType<Type>();
        }
    }

    /// <summary>Whether the project references, registers and configures this module.</summary>
    private static string Status(Module entry, ProjectContext context)
    {
        // Core is not something a project adds: it arrives under the runner. Reporting it as "NOT
        // referenced" would be true of the package list and false of the project, which has every
        // one of its types.
        if (!entry.Installable)
        {
            return "arrives with Precept.TestPlatform, so it is already here.";
        }

        var registered = entry.Call is { } call
            ? context.SourceFiles
                .Where(file => TestDataLayout.Mentions(file, call))
                .Select(file => Path.GetRelativePath(context.Directory.FullName, file))
                .ToArray()
            : [];

        List<string> parts =
        [
            registered.Length > 0 || context.References(entry.Package)
                ? "referenced"
                : context.Evaluated
                    ? "NOT referenced"
                    : "reference unknown (the project did not evaluate)",
        ];

        if (entry.Call is not null)
        {
            parts.Add(registered.Length > 0
                ? $"registered in {string.Join(", ", registered)}"
                : "not registered");
        }

        // The root is not a section a project can be missing, so there is nothing to report about it.
        if (entry.Settings is { } settings && entry.Section != Root)
        {
            var section = entry.Section ?? PreceptSettings.SectionNameFor(settings);
            var configured = HasSection(context, section);

            parts.Add(configured
                ? $"\"{section}\" section present in {PreceptSettings.BaseFileName}"
                : $"no \"{section}\" section in {PreceptSettings.BaseFileName}");

            // Settings bound by a module nobody registered are read by nothing, and nothing says so.
            if (configured && entry.Call is not null && registered.Length == 0)
            {
                parts.Add($"**the section is configured and {entry.Call} is never called, so none of it is read**");
            }
        }

        return string.Join("; ", parts) + ".";
    }

    private static bool HasSection(ProjectContext context, string section)
    {
        using var document = context.ReadSettings(PreceptSettings.BaseFileName);

        if (document?.RootElement is not { ValueKind: JsonValueKind.Object } root)
        {
            return false;
        }

        // A reporter's section is nested under Reporting, which is where its settings are bound from.
        var path = section.Split(':');
        var element = root;

        foreach (var step in path)
        {
            var next = element.EnumerateObject()
                .Where(property => string.Equals(property.Name, step, StringComparison.OrdinalIgnoreCase))
                .Select(property => (JsonElement?)property.Value)
                .FirstOrDefault();

            if (next is not { } found)
            {
                return false;
            }

            element = found;
        }

        return true;
    }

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
    /// <param name="Docs">The README anchor with the full story.</param>
    /// <param name="Installable">False for the packages a project does not add by hand.</param>
    /// <param name="Screenplay">
    /// Any type from the assembly whose screenplay surface should be listed, or
    /// <see langword="null"/> for a module that has none.
    /// </param>
    private sealed record Module(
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
    private const string Root = "(root)";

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
        Catalogue
            .Where(entry => entry.Settings is not null)
            .Select(entry => (
                Section: entry.Section == Root
                    ? null
                    : entry.Section ?? PreceptSettings.SectionNameFor(entry.Settings!),
                Settings: entry.Settings!));

    private const string Home = "https://github.com/autom3tion/precept";

    private static readonly Module[] Catalogue =
    [
        new(
            "Precept.TestPlatform",
            "The runner: the ITestFramework implementation that discovers and executes a suite on " +
            "Microsoft.Testing.Platform. Every test project references this one, and it brings Core with it.",
            "builder.AddPrecept<MyStartup>();   // in Program.cs",
            "AddPrecept",
            null,
            typeof(PreceptSettings),
            Root,
            null,
            """
            ```csharp
            // Program.cs
            var builder = await TestApplication.CreateBuilderAsync(args);
            builder.AddPrecept<MyStartup>();
            using var app = await builder.BuildAsync();
            return await app.RunAsync();
            ```
            """,
            "`dotnet test` needs the platform runner declared — a global.json with " +
            "{\"test\": {\"runner\": \"Microsoft.Testing.Platform\"}} — or it fails outright on the .NET 10 " +
            "SDK. From a `.runsettings` file only the environment variables can be used, by passing it with " +
            "--precept-variables. precept_diagnose_project " +
            "checks both.",
            $"{Home}#running"),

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
                public async Task Totals() => await Assert.That(Basket.Total).ToBeAsync(42.00m);
            }
            ```
            """,
            "Assertions are always `await Assert.That(x).ToBeSomethingAsync(y)` — never a `.Should()` " +
            "on the value and never a synchronous overload, so that a waiting assertion and an " +
            "immediate one read the same. `Assert.Eventually` polls; `Assert.MultipleAsync` collects.",
            $"{Home}#assertions",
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
            await Assert.That(response).ToHaveJsonValueAsync("$.status", "pending");
            ```
            """,
            "A path is resolved against Api:BaseUrl, so a suite pointed at the wrong environment " +
            "sends perfectly good requests to the wrong host. precept_explain_environment says which " +
            "overlay supplied it.",
            $"{Home}#on-a-response"),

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
            $"{Home}#on-a-page"),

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
            $"{Home}#screenplay",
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
            await Assert.That(orders).ToBeAsync(1);
            ```
            """,
            "The module has no settings section of its own: it is handed a factory, and the " +
            "connection strings come from wherever that factory reads them — normally your own " +
            "settings type bound from precept.json. Db still carries the older ShouldReturnRowCountAsync " +
            "helper that throws on its own rather than a Subject<T> assertion.",
            $"{Home}#dependency-injection"),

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
            $"{Home}#layout"),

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
                      .WithWaitStrategy(Wait.ForUnixContainer().UntilPortIsAvailable(5000)),
                addressOverride: settings.Configuration["Greeter:Address"]));
            ```
            """,
            "addressOverride is what keeps the suite honest in CI: when it is set the container is " +
            "never started and the tests talk to the deployed thing, so a run that quietly did not " +
            "need Docker looks identical to one that did.",
            $"{Home}#containers"),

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
            $"{Home}#test-data"),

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
            $"{Home}#files"),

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
            $"{Home}#reporting"),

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
            { "Reporting": { "Teams": { "WebhookUrl": "https://...", "Layout": "Summary" } } }
            ```
            """,
            "Same CI gate as the other reporters: configured and silent on a developer machine is the " +
            "designed behaviour, not a fault. precept_diagnose_project reports it as PMCP007.",
            $"{Home}#reporting"),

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
                "AzureDevOps": { "Organization": "acme", "Project": "web", "PersonalAccessToken": "..." }
              }
            }
            ```
            """,
            "Same CI gate as the other reporters. A scenario reaches a Test Case by its tag, so a " +
            "renamed tag files results against nothing without failing.",
            $"{Home}#reporting"),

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
            $"{Home}#gherkin"),
    ];
}

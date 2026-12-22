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
    [McpServerTool(Name = "precept_explain_module", ReadOnly = true)]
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

        var matches = ModuleCatalogue.Entries.Where(entry => entry.Matches(module)).ToArray();

        if (matches.Length == 0)
        {
            return $"""
                No Precept module matches '{module}'.

                {string.Join('\n', ModuleCatalogue.Entries.Select(entry => $"  {entry.Package}"))}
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

        foreach (var entry in ModuleCatalogue.Entries)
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

    private static string RenderModule(ModuleCatalogue.Module entry, ProjectContext? context)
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
    private static void AppendSettings(StringBuilder text, ModuleCatalogue.Module entry)
    {
        if (entry.Settings is not { } type)
        {
            text.AppendLine("Settings    : none — this module is configured in code, at registration.");
            return;
        }

        var section = entry.Section ?? PreceptSettings.SectionNameFor(type);

        text.AppendLine(section == ModuleCatalogue.Root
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
    private static void AppendAssertions(StringBuilder text, ModuleCatalogue.Module entry)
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
    private static void AppendScreenplay(StringBuilder text, ModuleCatalogue.Module entry)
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
    private static string Status(ModuleCatalogue.Module entry, ProjectContext context)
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
        if (entry.Settings is { } settings && entry.Section != ModuleCatalogue.Root)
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
}

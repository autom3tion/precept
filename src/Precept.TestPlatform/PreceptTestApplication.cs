using Microsoft.Testing.Platform.Services;

namespace Precept.TestPlatform;

/// <summary>Registers Precept with a Microsoft.Testing.Platform application builder.</summary>
public static class PreceptTestApplicationBuilderExtensions
{
    /// <summary>
    /// Registers Precept as the test framework for <paramref name="builder"/>.
    /// </summary>
    /// <param name="builder">The platform builder.</param>
    /// <param name="testAssembly">
    /// Assembly to scan for tests. Defaults to the entry assembly, which is the test project itself.
    /// </param>
    /// <param name="configure">Optional extra service registrations, applied after <see cref="IPreceptStartup"/>.</param>
    public static ITestApplicationBuilder AddPrecept(
        this ITestApplicationBuilder builder,
        Assembly? testAssembly = null,
        Action<IServiceCollection, PreceptSettings>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var assembly = testAssembly
            ?? Assembly.GetEntryAssembly()
            ?? throw new InvalidOperationException(
                "Precept could not determine the test assembly. Pass it explicitly to AddPrecept().");

        var commandLine = new PreceptCommandLineProvider();
        builder.CommandLine.AddProvider(() => commandLine);

        // Settings and the run's container are built inside the factory rather than here, because
        // --precept-environment decides which precept.{environment}.json is loaded and the command
        // line has not been parsed yet at registration time. The factory runs once, before the
        // session starts, and is the first point where both are available.
        builder.RegisterTestFramework(
            _ => new TestFrameworkCapabilities(new PreceptTrxReportCapability()),
            (capabilities, platformServices) =>
            {
                var options = platformServices.GetCommandLineOptions();

                // First of all, because PRECEPT_ENVIRONMENT may be in the file, and everything read
                // after this — settings, test data, the project's own startup — reads the process.
                var basePath = Path.GetDirectoryName(assembly.Location);
                var requested = PreceptCommandLineProvider.ReadEnvironment(options);
                var variables = commandLine.ReadVariables(options, () => PreceptSettings.ResolveEnvironment(basePath, requested)) is { } file
                    ? RunVariables.Apply(file.Path, file.Content, Environment.GetEnvironmentVariables().Keys.Cast<string>(), Environment.SetEnvironmentVariable)
                    : null;

                var settings = PreceptSettings.Load(basePath, requested);

                var startup = CreateStartup(assembly);

                var services = new ServiceCollection();
                services.AddSingleton(settings);
                services.AddSingleton(new PreceptRunPaths(settings.ArtifactDirectory));
                services.AddSingleton(new PreceptRunLinks());

                // Registered before the project's own services so a module can resolve it from its
                // AddPrecept* call; the feed that uses it is created per run request.
                services.AddSingleton<LiveViewRegistry>();
                // The extension is ambiguous here between Microsoft.Extensions.DependencyInjection and
                // Microsoft.Testing.Platform.Services, both in scope; the qualified call picks the DI one.
                services.AddSingleton<IPreceptLiveView>(provider =>
                    ServiceProviderServiceExtensions.GetRequiredService<LiveViewRegistry>(provider));

                startup?.ConfigureServices(services, settings);
                configure?.Invoke(services, settings);

                return new PreceptTestFramework(
                    assembly,
                    settings,
                    services.BuildServiceProvider(),
                    startup,
                    PreceptCommandLineProvider.ReadFilter(options),
                    PreceptCommandLineProvider.ReadListTestsJson(options),
                    PreceptCommandLineProvider.ReadTestsFile(options),
                    capabilities.Capabilities.OfType<PreceptTrxReportCapability>().SingleOrDefault(),
                    platformServices.GetOutputDevice(),
                    variables);
            });

        return builder;
    }

    /// <summary>
    /// Finds the project's <see cref="IPreceptStartup"/>, if it declares one. More than one is an
    /// error rather than a coin toss.
    /// </summary>
    private static IPreceptStartup? CreateStartup(Assembly assembly)
    {
        // The same strictness as discovery: a startup that did not load is not "no startup".
        var candidates = PreceptTestDiscoverer.LoadTypes(assembly)
            .Where(t => !t.IsAbstract && !t.IsInterface && typeof(IPreceptStartup).IsAssignableFrom(t))
            .ToArray();

        if (candidates.Length == 0)
        {
            return null;
        }

        if (candidates.Length > 1)
        {
            throw new InvalidOperationException(
                $"Assembly '{assembly.GetName().Name}' declares {candidates.Length} IPreceptStartup implementations " +
                $"({string.Join(", ", candidates.Select(t => t.FullName))}). Exactly one is allowed.");
        }

        var startupType = candidates[0];
        if (startupType.GetConstructor(Type.EmptyTypes) is null)
        {
            throw new InvalidOperationException(
                $"IPreceptStartup implementation '{startupType.FullName}' needs a public parameterless constructor.");
        }

        return (IPreceptStartup)Activator.CreateInstance(startupType)!;
    }
}

/// <summary>
/// Discovered automatically by Microsoft.Testing.Platform's generated entry point, so that a test
/// project referencing Precept needs no <c>Main</c> of its own.
/// </summary>
public static class TestingPlatformBuilderHook
{
    /// <summary>Called by the generated entry point to register Precept.</summary>
    public static void AddExtensions(ITestApplicationBuilder builder, string[] args) => builder.AddPrecept();
}

/// <summary>
/// Explicit entry point for projects that would rather own their <c>Main</c> than use the
/// generated one — for example to register services in code.
/// </summary>
/// <example>
/// <code>
/// return await PreceptTestApplication.RunAsync(args, (services, settings) => services.AddSingleton&lt;IClock, SystemClock&gt;());
/// </code>
/// </example>
public static class PreceptTestApplication
{
    /// <summary>Builds and runs the test application, returning the process exit code.</summary>
    /// <param name="args">The command line, as <c>Main</c> received it.</param>
    /// <param name="configure">Optional extra service registrations, applied after <see cref="IPreceptStartup"/>.</param>
    /// <param name="testAssembly">Assembly to scan for tests. Defaults to the one that calls this method.</param>
    // Not async, and never inlined: GetCallingAssembly looks one frame up the stack. In an async method
    // that frame belongs to the runtime, which starts the state machine, and a run then finds no tests.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Task<int> RunAsync(
        string[] args,
        Action<IServiceCollection, PreceptSettings>? configure = null,
        Assembly? testAssembly = null) =>
        RunCoreAsync(args, configure, testAssembly ?? Assembly.GetCallingAssembly());

    private static async Task<int> RunCoreAsync(
        string[] args,
        Action<IServiceCollection, PreceptSettings>? configure,
        Assembly testAssembly)
    {
        ArgumentNullException.ThrowIfNull(args);

        var builder = await TestApplication.CreateBuilderAsync(args).ConfigureAwait(false);
        builder.AddPrecept(testAssembly, configure);

        using var application = await builder.BuildAsync().ConfigureAwait(false);
        return await application.RunAsync().ConfigureAwait(false);
    }
}

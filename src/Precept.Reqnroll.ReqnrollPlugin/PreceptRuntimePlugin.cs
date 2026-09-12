using Microsoft.Extensions.DependencyInjection;
using global::Reqnroll;
using global::Reqnroll.Bindings;
using global::Reqnroll.Infrastructure;
using global::Reqnroll.Plugins;
using global::Reqnroll.Tracing;
using global::Reqnroll.UnitTestProvider;
using Precept.Reqnroll;

[assembly: RuntimePlugin(typeof(PreceptRuntimePlugin))]

namespace Precept.Reqnroll;

/// <summary>
/// Connects Reqnroll's runtime to Precept. Registering the unit test provider is what lets Reqnroll
/// express "this step is pending" or "skip this scenario" in terms Precept's runner understands.
/// </summary>
public class PreceptRuntimePlugin : IRuntimePlugin
{
    /// <summary>The provider name shared with the generator plugin and <c>reqnroll.json</c>.</summary>
    public const string ProviderName = "precept";

    /// <inheritdoc />
    public void Initialize(
        RuntimePluginEvents runtimePluginEvents,
        RuntimePluginParameters runtimePluginParameters,
        UnitTestProviderConfiguration unitTestProviderConfiguration)
    {
        unitTestProviderConfiguration.UseUnitTestProvider(ProviderName);

        // Despite its name, this fires after Reqnroll has loaded reqnroll.json — or its defaults —
        // and hands over that loaded configuration, so what is written here is what Reqnroll runs
        // with, whatever the file said. It is also the last event before the configuration is
        // registered and the first tracer reads it.
        runtimePluginEvents.ConfigurationDefaults += (_, args) =>
            ReadSettings()?.ApplyTo(args.ReqnrollConfiguration);

        // Must be RegisterGlobalDependencies: Reqnroll resolves the runtime provider while building
        // the global container, which is before customization events fire.
        runtimePluginEvents.RegisterGlobalDependencies += (_, args) =>
            args.ObjectContainer.RegisterTypeAs<PreceptUnitTestRuntimeProvider, IUnitTestRuntimeProvider>(ProviderName);

        // Registered on the test thread rather than the scenario: whoever asks for the resolver —
        // the execution engine on the test-thread container, or a binding through the scenario
        // container below it — gets Precept's. Scenario containers inherit from this one.
        runtimePluginEvents.CustomizeTestThreadDependencies += (_, args) =>
        {
            args.ObjectContainer.RegisterTypeAs<PreceptTestObjectResolver, ITestObjectResolver>();

            // The test-thread container is the only one this can be registered on. Reqnroll resolves
            // a trace listener out of the global container while it is still building it — that is
            // what writes the "Loading plugin" lines — and BoDi refuses to re-register an interface
            // it has already resolved, so a global registration throws. Step tracing goes through
            // the test thread's TestTracer, so this is the container that matters anyway.
            args.ObjectContainer.RegisterTypeAs<PreceptTraceListener, ITraceListener>();

            // Step arguments pass through Precept's converter, which expands test data tokens and
            // hands the rest to Reqnroll's own. That one is registered here as itself, because a
            // decorator that asked for the interface would be handed its own constructor by BoDi.
            // The test-thread container is where Reqnroll registers its converter, and what the
            // execution engine resolves it from.
            args.ObjectContainer.RegisterTypeAs<StepArgumentTypeConverter, StepArgumentTypeConverter>();
            args.ObjectContainer.RegisterTypeAs<PreceptStepArgumentTypeConverter, IStepArgumentTypeConverter>();
        };
    }

    /// <summary>
    /// The <c>Reqnroll</c> section of the run's settings, or <see langword="null"/> when Reqnroll's
    /// container is being built outside a Precept test and there is no run to read them from.
    /// </summary>
    /// <remarks>
    /// Reqnroll builds its global container on the first call to <c>TestRunnerManager</c>, which the
    /// generated code-behind makes from its <c>[BeforeTest]</c> hook — inside a test, with the run's
    /// container to hand. A startup that registered the settings type itself, to override a key in
    /// code, is honoured ahead of binding the section afresh.
    /// </remarks>
    private static PreceptReqnrollSettings? ReadSettings() =>
        PreceptTestContext.Current?.Services is { } services ? ReadSettings(services) : null;

    /// <summary>The section out of a run's container — or nothing, in a container that is not a run's.</summary>
    internal static PreceptReqnrollSettings? ReadSettings(IServiceProvider services) =>
        services.GetService<PreceptReqnrollSettings>()
        ?? services.GetService<PreceptSettings>()?.GetSection<PreceptReqnrollSettings>();
}

/// <summary>
/// Translates Reqnroll's verdicts into Precept's control-flow exceptions, and recognises Precept's
/// exceptions on the way back so Reqnroll reports the same verdict the runner will.
/// </summary>
public class PreceptUnitTestRuntimeProvider : IUnitTestRuntimeProvider
{
    /// <summary>Called when a scenario reaches a step with no implementation.</summary>
    public void TestPending(string message) => throw new PreceptPendingException(message);

    /// <summary>Called when a scenario cannot reach a verdict.</summary>
    public void TestInconclusive(string message) => throw new PreceptInconclusiveException(message);

    /// <summary>Called when a scenario is skipped, for example by an <c>@ignore</c> tag.</summary>
    public void TestIgnore(string message) => throw new PreceptIgnoreException(message);

    /// <summary>
    /// Lets Reqnroll classify an exception thrown inside a step. Returning <see langword="null"/>
    /// leaves the exception to be treated as an ordinary test error.
    /// </summary>
    public ScenarioExecutionStatus? DetectExecutionStatus(Exception exception) => exception switch
    {
        PreceptPendingException => ScenarioExecutionStatus.StepDefinitionPending,
        PreceptIgnoreException => ScenarioExecutionStatus.Skipped,
        PreceptInconclusiveException => ScenarioExecutionStatus.BindingError,
        _ => null,
    };
}

using global::Reqnroll;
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
        };
    }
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

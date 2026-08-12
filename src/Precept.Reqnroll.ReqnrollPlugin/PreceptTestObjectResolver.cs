using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using global::Reqnroll;
using global::Reqnroll.BoDi;
using global::Reqnroll.Infrastructure;

namespace Precept.Reqnroll;

/// <summary>
/// Builds Reqnroll binding classes out of Precept's container, so a step class can constructor-inject
/// anything registered in <see cref="IPreceptStartup.ConfigureServices"/> — page objects, clients,
/// fakes — instead of only what Reqnroll's own container knows about.
/// </summary>
/// <remarks>
/// <para>
/// Reqnroll instantiates <c>[Binding]</c> classes through BoDi, which has no view of an
/// <see cref="IServiceCollection"/>. This resolver bridges the two: constructor parameters are taken
/// from Precept's per-scenario scope first, and anything Precept does not know about
/// (<see cref="ScenarioContext"/>, <see cref="FeatureContext"/>, plain context classes shared
/// between bindings) still comes from Reqnroll.
/// </para>
/// <para>
/// Binding instances are cached for the life of the scenario container, matching what BoDi does, so
/// a step class keeps its field state across the steps of one scenario.
/// </para>
/// </remarks>
public sealed class PreceptTestObjectResolver : ITestObjectResolver
{
    // Keyed on the scenario container, so a scenario's bindings are collected with it. Reqnroll
    // gives parallel scenarios separate containers, which is what keeps this table race-free.
    private static readonly ConditionalWeakTable<IObjectContainer, ScenarioBindings> Scenarios = new();

    /// <inheritdoc />
    public object ResolveBindingInstance(Type bindingType, IObjectContainer scenarioContainer)
    {
        ArgumentNullException.ThrowIfNull(bindingType);
        ArgumentNullException.ThrowIfNull(scenarioContainer);

        var services = PreceptTestContext.Current?.Services;

        // Outside a Precept test, or when something has registered this type with Reqnroll
        // explicitly, Reqnroll's container stays in charge and behaves exactly as it did before.
        if (services is null || scenarioContainer.IsRegistered(bindingType))
        {
            return scenarioContainer.Resolve(bindingType);
        }

        var scenario = Scenarios.GetValue(scenarioContainer, static _ => new ScenarioBindings());
        return scenario.GetOrCreate(bindingType, this, services, scenarioContainer);
    }

    /// <summary>The binding instances built for one scenario.</summary>
    private sealed class ScenarioBindings
    {
        private readonly Dictionary<Type, object> _instances = [];
        private readonly HashSet<Type> _underConstruction = [];

        public object GetOrCreate(
            Type bindingType,
            PreceptTestObjectResolver resolver,
            IServiceProvider services,
            IObjectContainer scenarioContainer)
        {
            if (_instances.TryGetValue(bindingType, out var existing))
            {
                return existing;
            }

            // Without this, a dependency cycle between two binding classes would recurse until the
            // process died, rather than saying what is wrong.
            if (!_underConstruction.Add(bindingType))
            {
                throw new InvalidOperationException(
                    $"'{bindingType.FullName}' depends on itself, directly or through another binding class. " +
                    "Break the cycle, or share the state through a type registered in your IPreceptStartup.");
            }

            try
            {
                // A type the project registered itself belongs to the container: the container
                // decides its lifetime and disposes it. Anything else is built here, which is what
                // lets its constructor draw on both containers.
                var instance = services.GetService(bindingType);

                if (instance is null)
                {
                    instance = ActivatorUtilities.CreateInstance(
                        new ScenarioServiceProvider(resolver, services, scenarioContainer), bindingType);

                    if (instance is IDisposable or IAsyncDisposable)
                    {
                        // BoDi disposes what it creates at the end of the scenario; these instances
                        // are ours, so the test context has to.
                        PreceptTestContext.Current?.RegisterForDisposal(instance);
                    }
                }

                _instances[bindingType] = instance;
                return instance;
            }
            finally
            {
                _underConstruction.Remove(bindingType);
            }
        }
    }

    /// <summary>
    /// Resolves constructor parameters from Precept first and Reqnroll second, so a step class can
    /// mix both — a page object from <see cref="IPreceptStartup"/> alongside a
    /// <see cref="ScenarioContext"/>.
    /// </summary>
    private sealed class ScenarioServiceProvider(
        PreceptTestObjectResolver resolver,
        IServiceProvider services,
        IObjectContainer scenarioContainer) : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            if (services.GetService(serviceType) is { } registered)
            {
                return registered;
            }

            // Another binding class: route it back through the resolver rather than letting BoDi
            // build a second copy of a step class the scenario already has.
            if (serviceType.IsDefined(typeof(BindingAttribute), inherit: true))
            {
                return resolver.ResolveBindingInstance(serviceType, scenarioContainer);
            }

            try
            {
                return scenarioContainer.Resolve(serviceType);
            }
            catch (ObjectContainerException)
            {
                // Returning null lets ActivatorUtilities report which parameter it could not fill,
                // which names the offending type more usefully than BoDi's message does.
                return null;
            }
        }
    }
}

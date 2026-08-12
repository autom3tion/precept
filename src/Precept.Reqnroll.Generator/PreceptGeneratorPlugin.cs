using Reqnroll.Generator.Plugins;
using Reqnroll.Generator.UnitTestProvider;
using Reqnroll.Infrastructure;
using Reqnroll.UnitTestProvider;
using Precept.Reqnroll.Generator;

[assembly: GeneratorPlugin(typeof(PreceptGeneratorPlugin))]

namespace Precept.Reqnroll.Generator
{
    /// <summary>
    /// Registers Precept as Reqnroll's unit test provider at code-generation time, so that
    /// <c>.feature</c> files compile into classes the Precept runner can discover.
    /// </summary>
    public class PreceptGeneratorPlugin : IGeneratorPlugin
    {
        /// <summary>The provider name that <c>reqnroll.json</c> refers to.</summary>
        public const string ProviderName = "precept";

        public void Initialize(
            GeneratorPluginEvents generatorPluginEvents,
            GeneratorPluginParameters generatorPluginParameters,
            UnitTestProviderConfiguration unitTestProviderConfiguration)
        {
            // Claim the provider slot: from here on Reqnroll generates Precept-attributed classes
            // rather than xUnit/NUnit/MSTest ones.
            unitTestProviderConfiguration.UseUnitTestProvider(ProviderName);

            // Must be RegisterDependencies rather than CustomizeDependencies: Reqnroll resolves the
            // provider out of the container built by this event, before customization runs.
            generatorPluginEvents.RegisterDependencies += (sender, args) =>
                args.ObjectContainer.RegisterTypeAs<PreceptGeneratorProvider, IUnitTestGeneratorProvider>(ProviderName);
        }
    }
}

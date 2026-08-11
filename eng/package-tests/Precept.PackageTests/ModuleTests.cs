using Microsoft.Extensions.DependencyInjection;
using Precept;

namespace Precept.PackageTests;

/// <summary>
/// Loads a type from every module package. Referencing the types compiles against the lib/ folder,
/// and touching them at run time forces the assemblies — and their package dependencies, such as
/// Playwright, Grpc.Net.Client and Testcontainers — to actually resolve out of the package graph.
/// Behaviour of the modules is covered by the framework's own suite; this is about installability.
/// </summary>
[PreceptFeature("Module packages resolve and load")]
[PreceptCategory("package")]
public class ModuleTests
{
    [PreceptScenario("Every module package loads at run time")]
    [PreceptRow(typeof(Api.Rest))]
    [PreceptRow(typeof(Web.Browser))]
    [PreceptRow(typeof(Data.Db))]
    [PreceptRow(typeof(TestDataStore))]
    [PreceptRow(typeof(Grpc.Rpc))]
    [PreceptRow(typeof(Containers.ContainerHost))]
    public void ModuleTypeLoads(Type moduleType)
    {
        // Forces the assembly to load and its metadata to be read.
        if (moduleType.Assembly.GetName().Name is null)
        {
            throw new PreceptAssertionException($"Could not load the assembly for {moduleType}.");
        }
    }

    [PreceptScenario("Precept.Api reports a clear error when used outside a registered module")]
    public void ApiWithoutStartupFailsClearly()
    {
        // Rest.Get needs AddPreceptApi() in an IPreceptStartup, which this project deliberately has not
        // registered. Reaching the guard proves the packaged Precept.Api is wired to the packaged
        // Precept.Core context rather than to some other copy of it.
        try
        {
            Api.Rest.Get("/health");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("AddPreceptApi"))
        {
            return;
        }

        throw new PreceptAssertionException(
            "Expected Rest.Get to fail with the 'call services.AddPreceptApi()' guard.");
    }

    [PreceptScenario("Precept.TestData resolves against the packaged Precept.Core")]
    public void TestDataWithoutStartupFailsClearly()
    {
        // Same idea as above: the guard can only be reached if the packaged module found the
        // packaged core, rather than a second copy of it from somewhere else in the graph.
        try
        {
            TestData.From(new ServiceCollection().BuildServiceProvider());
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("AddPreceptTestData"))
        {
            return;
        }

        throw new PreceptAssertionException(
            "Expected TestData.From to fail with the 'call services.AddPreceptTestData()' guard.");
    }
}

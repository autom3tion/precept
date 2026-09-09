using Microsoft.Extensions.DependencyInjection;
using Precept;
using Precept.Reporting.AzureDevOps;
using Precept.Reporting.ReportPortal;
using Precept.Reporting.Teams;

namespace Precept.PackageTests;

/// <summary>
/// Loads a type from every module package. Referencing the types compiles against the lib/ folder,
/// and touching them at run time forces the assemblies — and their package dependencies, such as
/// Playwright, Grpc.Net.Client and Testcontainers — to actually resolve out of the package graph.
/// Behaviour of the modules is covered by the framework's own suite; this is about installability.
/// </summary>
[TestSuite("Module packages resolve and load")]
[TestCategory("package")]
public class ModuleTests
{
    [Test("Every module package loads at run time")]
    [TestCase(typeof(Api.Rest))]
    [TestCase(typeof(Web.Browser))]
    [TestCase(typeof(Screenplay.Web.Target))]
    [TestCase(typeof(Data.Db))]
    [TestCase(typeof(TestDataStore))]
    [TestCase(typeof(Files.Excel))]
    [TestCase(typeof(Grpc.Rpc))]
    [TestCase(typeof(Containers.ContainerHost))]
    [TestCase(typeof(Reporting.ReportPortal.ReportPortalReporter))]
    [TestCase(typeof(Reporting.Teams.TeamsReporter))]
    [TestCase(typeof(Reporting.AzureDevOps.AzureDevOpsReporter))]
    public void ModuleTypeLoads(Type moduleType)
    {
        // Forces the assembly to load and its metadata to be read.
        if (moduleType.Assembly.GetName().Name is null)
        {
            throw new PreceptAssertionException($"Could not load the assembly for {moduleType}.");
        }
    }

    [Test("Precept.Api reports a clear error when used outside a registered module")]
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

    [Test("Precept.TestData resolves against the packaged Precept.Core")]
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

    [Test("Every reporting package registers against the packaged Precept.Core")]
    public void ReportersRegister()
    {
        // Registration is what a consumer writes in its IPreceptStartup, and it goes through
        // Precept.Core's AddPreceptSettings and IPreceptReporter — so resolving all three proves the
        // reporting packages found the same Core the runner did, rather than a second copy of it.
        var provider = new ServiceCollection()
            .AddPreceptReportPortalReporting()
            .AddPreceptTeamsReporting()
            .AddPreceptAzureDevOpsReporting()
            .BuildServiceProvider();

        var reporters = provider.GetServices<IPreceptReporter>().Select(r => r.Name).Order().ToArray();

        if (!reporters.SequenceEqual(["AzureDevOps", "ReportPortal", "Teams"]))
        {
            throw new PreceptAssertionException(
                $"Expected all three reporters to resolve, got: {string.Join(", ", reporters)}.");
        }
    }
}

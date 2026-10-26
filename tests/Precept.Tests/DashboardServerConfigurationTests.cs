using Precept.Dashboard;

namespace Precept.Tests;

/// <summary>
/// The dashboard listens where its own code says and nowhere else, whatever the folder it is started
/// in or the environment it inherits.
/// </summary>
/// <remarks>
/// Not parallelizable: it changes the working directory and an environment variable, both of which
/// belong to the whole process.
/// </remarks>
[TestSuite("Dashboard server configuration")]
[TestCategory("unit")]
[NonParallelizable]
public class DashboardServerConfigurationTests
{
    [Test("An appsettings.json or Kestrel variable cannot add a listener to the dashboard")]
    public async Task IgnoresAmbientConfiguration()
    {
        var folder = Directory.CreateTempSubdirectory("precept-server-config").FullName;
        await File.WriteAllTextAsync(
            Path.Combine(folder, "appsettings.json"),
            """{ "Kestrel": { "Endpoints": { "FromFile": { "Url": "http://127.0.0.1:0" } } } }""");

        var previousDirectory = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(folder);
        Environment.SetEnvironmentVariable("Kestrel__Endpoints__FromVariable__Url", "http://127.0.0.1:0");
        try
        {
            await using var server = await DashboardServer.StartAsync(0, Path.Combine(folder, "dashboard.json"), CancellationToken.None);

            Check.Equal(2, server.ListeningOn.Count, "the dashboard and the trace viewer, and no endpoint from the folder or the environment");
            Check.True(
                server.ListeningOn.Any(a => new Uri(a).Port == server.Address.Port),
                "and the port it announces is one it listens on");
        }
        finally
        {
            Environment.SetEnvironmentVariable("Kestrel__Endpoints__FromVariable__Url", null);
            Directory.SetCurrentDirectory(previousDirectory);
        }
    }
}

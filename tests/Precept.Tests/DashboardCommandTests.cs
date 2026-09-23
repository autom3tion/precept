using System.Net;
using System.Net.Sockets;
using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard command")]
[TestCategory("unit")]
public class DashboardCommandTests
{
    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-command").FullName, "dashboard.json");

    [Test("--version prints the version and exits")]
    public async Task Version()
    {
        var output = new StringWriter();

        var code = await DashboardCommand.RunAsync(["--version"], output, TempFile(), CancellationToken.None);

        Check.Equal(0, code, "a clean exit");
        Check.Equal(DashboardServer.Version, output.ToString().Trim(), "just the version");
    }

    [Test("An unknown argument is refused with the help text")]
    public async Task UnknownArgument()
    {
        var output = new StringWriter();

        var code = await DashboardCommand.RunAsync(["--frobnicate"], output, TempFile(), CancellationToken.None);

        Check.Equal(2, code, "a usage error");
        Check.Contains("--no-browser", output.ToString(), "the help is shown");
    }

    [Test("A second dashboard points at the first instead of starting")]
    public async Task SecondInstance()
    {
        var file = TempFile();
        await using var first = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        var output = new StringWriter();

        var code = await DashboardCommand.RunAsync(["--no-browser"], output, file, CancellationToken.None);

        Check.Equal(0, code, "not an error");
        Check.Contains(first.Address.PageUrlWithKey, output.ToString(), "the running one's address, with the key, is printed");
    }

    [Test("A file left by a crashed dashboard, whose pid is now someone else's, does not stop a new one")]
    public async Task StaleFileWithAReusedPid()
    {
        var file = TempFile();

        // Our own pid is certainly alive, and nothing listens on this port: exactly a reused pid.
        DashboardAddressFile.Write(file, new DashboardAddress(1, "old", DashboardProtocol.Version, System.Environment.ProcessId, "old"));

        using var stop = new CancellationTokenSource();
        var output = new StringWriter();
        var run = DashboardCommand.RunAsync(["--no-browser"], output, file, stop.Token);

        await Eventually.Until(() => DashboardAddressFile.TryRead(file) is { Port: > 1 }, "a new dashboard announced itself");
        await stop.CancelAsync();

        Check.Equal(0, await run, "it ran and stopped cleanly");
        Check.False(File.Exists(file), "and cleaned up after itself");
    }

    [Test("A taken --port is reported, not mistaken for an unwritable address file")]
    public async Task PortAlreadyInUse()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var takenPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        var file = TempFile();
        var output = new StringWriter();

        var code = await DashboardCommand.RunAsync(["--port", takenPort.ToString(), "--no-browser"], output, file, CancellationToken.None);

        Check.Equal(1, code, "it cannot start");
        Check.Contains("already in use", output.ToString(), "the message names the real cause");
        Check.False(File.Exists(file), "and never announced itself");
    }

    [Test("A dashboard that cannot write its address file says how to fix it")]
    public async Task UnwritableAddressFile()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var directory = Directory.CreateTempSubdirectory("precept-readonly").FullName;
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var output = new StringWriter();

        try
        {
            // Root writes through a read-only directory, which leaves nothing here to check.
            var probe = Path.Combine(directory, "probe");
            try
            {
                File.WriteAllText(probe, "");
                return;
            }
            catch (UnauthorizedAccessException)
            {
            }

            var code = await DashboardCommand.RunAsync(["--no-browser"], output, Path.Combine(directory, "dashboard.json"), CancellationToken.None);

            Check.Equal(1, code, "it cannot start");
            Check.Contains(DashboardAddressFile.PathVariable, output.ToString(), "the message names the variable that moves the file");
        }
        finally
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}

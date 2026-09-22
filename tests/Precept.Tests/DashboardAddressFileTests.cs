using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard address file")]
[TestCategory("unit")]
public class DashboardAddressFileTests
{
    private static readonly DashboardAddress Address =
        new(5391, "secret", DashboardProtocol.Version, System.Environment.ProcessId, "1.0.0");

    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-dashboard").FullName, "nested", "dashboard.json");

    [Test("An address written by the dashboard is read back by a run")]
    public void RoundTrips()
    {
        var path = TempFile();

        DashboardAddressFile.Write(path, Address);

        Check.Equal(Address, DashboardAddressFile.TryRead(path), "the run sees what the dashboard wrote, and the folder is created");
    }

    [Test("Only its owner can read the address file")]
    public void OwnerOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var path = TempFile();
        DashboardAddressFile.Write(path, Address);

        Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path), "the token in it is a credential");
    }

    [Test("A file left by a dashboard that is no longer running counts as absent")]
    public void DeadPidIsAbsent()
    {
        var path = TempFile();
        DashboardAddressFile.Write(path, Address);

        Check.True(DashboardAddressFile.TryRead(path, _ => false) is null, "a crashed dashboard must not leave runs connecting to nothing");
    }

    [Test("A missing, malformed or empty file counts as absent")]
    public async Task BrokenFilesAreAbsent()
    {
        var path = TempFile();
        Check.True(DashboardAddressFile.TryRead(path) is null, "missing");

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "{ nope");
        Check.True(DashboardAddressFile.TryRead(path) is null, "malformed");

        await File.WriteAllTextAsync(path, """{"port":0}""");
        Check.True(DashboardAddressFile.TryRead(path) is null, "no port and no token");
    }

    [Test("A dashboard only deletes its own address file")]
    public void DeletesOnlyItsOwn()
    {
        var path = TempFile();
        DashboardAddressFile.Write(path, Address with { Pid = 1 });

        DashboardAddressFile.Delete(path, System.Environment.ProcessId);
        Check.True(File.Exists(path), "another dashboard's file is left alone");

        DashboardAddressFile.Delete(path, 1);
        Check.False(File.Exists(path), "its own file is removed");
    }

    [Test("PRECEPT_DASHBOARD_FILE moves the address file")]
    public void PathCanBeOverridden()
    {
        Check.Equal(
            Path.GetFullPath("/elsewhere/dashboard.json"),
            DashboardAddressFile.ResolvePath(name => name == DashboardAddressFile.PathVariable ? "/elsewhere/dashboard.json" : null),
            "the variable wins");

        Check.Equal(
            Path.Combine(System.Environment.CurrentDirectory, "relative", "dashboard.json"),
            DashboardAddressFile.ResolvePath(name => name == DashboardAddressFile.PathVariable ? Path.Combine("relative", "dashboard.json") : null),
            "a relative path is made absolute, so it names one file wherever the process started");

        Check.True(
            DashboardAddressFile.ResolvePath(_ => null).EndsWith(Path.Combine(".precept", "dashboard.json"), StringComparison.Ordinal),
            "the default is under the home directory");
    }
}

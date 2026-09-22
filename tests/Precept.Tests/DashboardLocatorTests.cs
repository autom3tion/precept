using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard locator")]
[TestCategory("unit")]
public class DashboardLocatorTests
{
    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-locator").FullName, "dashboard.json");

    private static DashboardAddress Address(int pid) => new(4321, "secret", DashboardProtocol.Version, pid, "test");

    [Test("A dashboard that starts after the run is noticed, once")]
    public void NoticesAppearance()
    {
        var path = TempFile();
        var locator = new DashboardLocator(path);

        Check.True(locator.Poll() is null, "nothing is running yet");

        DashboardAddressFile.Write(path, Address(System.Environment.ProcessId));
        Check.Equal(4321, locator.Poll()?.Port, "the new file is read");
        Check.True(locator.Poll() is null, "an unchanged file is not offered again");

        locator.Forget();
        Check.Equal(4321, locator.Poll()?.Port, "after a lost connection the same file is offered again");
    }

    [Test("A stale file is read once, not on every poll")]
    public void StaleFileIsReadOnce()
    {
        var path = TempFile();
        DashboardAddressFile.Write(path, Address(pid: 1));

        var reads = 0;
        var locator = new DashboardLocator(path, _ => { reads++; return false; });

        locator.Poll();
        locator.Poll();
        locator.Poll();

        Check.Equal(1, reads, "a run with a dead dashboard's file pays for one read, then only timestamps");
    }
}

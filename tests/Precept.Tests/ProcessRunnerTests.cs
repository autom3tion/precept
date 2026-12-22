using Precept.Dashboard.Projects;

namespace Precept.Tests;

[TestSuite("Process runner")]
[TestCategory("unit")]
public class ProcessRunnerTests
{
    private static ProcessSpec Shell(string script) => OperatingSystem.IsWindows()
        ? new("cmd.exe", ["/c", script], Path.GetTempPath(), new Dictionary<string, string> { ["PRECEPT_PROBE"] = "yes" })
        : new("/bin/sh", ["-c", script], Path.GetTempPath(), new Dictionary<string, string> { ["PRECEPT_PROBE"] = "yes" });

    [Test("Output arrives line by line and the exit code is reported")]
    public async Task OutputAndExit()
    {
        var lines = new List<string>();
        var process = new ProcessRunner().Start(Shell(OperatingSystem.IsWindows()
            // The redirection goes first: cmd keeps the space before a trailing one as part of the echoed text.
            ? "echo one&1>&2 echo two&echo %PRECEPT_PROBE%&exit 3"
            : "echo one; echo two 1>&2; echo $PRECEPT_PROBE; exit 3"), l => { lock (lines) { lines.Add(l); } });

        Check.Equal(3, await process.Exited.WaitAsync(TimeSpan.FromSeconds(10)), "the exit code");
        lock (lines)
        {
            Check.True(lines.Contains("one") && lines.Contains("two"), "stdout and stderr both");
            Check.True(lines.Contains("yes"), "the environment reached it");
        }
    }

    [Test("A setting handed to a process replaces an inherited one spelled in another case")]
    [NonParallelizable]
    public async Task ReplacesInAnyCase()
    {
        const string inherited = "PRECEPT_PROBE__CASE";
        Environment.SetEnvironmentVariable(inherited, "inherited");
        try
        {
            var lines = new List<string>();
            var process = new ProcessRunner().Start(
                Shell(OperatingSystem.IsWindows() ? "set PRECEPT_PROBE__" : "env") with { Environment = new Dictionary<string, string> { ["PRECEPT_Probe__Case"] = "handed" } },
                l => { lock (lines) { lines.Add(l); } });
            await process.Exited.WaitAsync(TimeSpan.FromSeconds(10));

            lock (lines)
            {
                var values = lines.Where(l => l.StartsWith(inherited + "=", StringComparison.OrdinalIgnoreCase)).Select(l => l.Split('=')[1]);
                Check.Equal("handed", string.Join(",", values), "with both set, the settings reader takes either");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(inherited, null);
        }
    }

    [Test("Killing ends the process and the processes it started")]
    public async Task KillTree()
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PreceptIgnoreException("The tree kill is checked on Unix, where the child can be observed with ps.");
        }

        var pidFile = Path.Combine(Path.GetTempPath(), $"precept-child-{Guid.NewGuid():N}");
        try
        {
            var process = new ProcessRunner().Start(Shell($"sleep 60 & echo $! > {pidFile}; wait"), _ => { });
            await Eventually.Until(() => File.Exists(pidFile) && File.ReadAllText(pidFile).Trim().Length > 0, "the child started");
            var child = int.Parse(File.ReadAllText(pidFile).Trim(), System.Globalization.CultureInfo.InvariantCulture);

            process.Kill();
            await process.Exited.WaitAsync(TimeSpan.FromSeconds(10));
            process.Kill();

            await Eventually.Until(() => !Precept.Dashboard.DashboardAddressFile.IsProcessAlive(child), "the child is gone too");
        }
        finally
        {
            File.Delete(pidFile);
        }
    }
}

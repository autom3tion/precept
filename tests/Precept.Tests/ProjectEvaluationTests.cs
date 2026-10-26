using System.Diagnostics;
using Precept.Tooling.Projects;

namespace Precept.Tests;

[TestSuite("Project evaluation")]
[TestCategory("unit")]
public class ProjectEvaluationTests
{
    private static ProcessStartInfo Shell(string script)
    {
        var start = new ProcessStartInfo("/bin/sh");
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(script);
        return start;
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static async Task<int> ReadPidAsync(string file)
    {
        await Eventually.Until(() => File.Exists(file) && File.ReadAllText(file).Trim().Length > 0, "the script wrote its pid");
        return int.Parse(File.ReadAllText(file).Trim(), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Test("A process that fills its error stream before it writes any output still finishes")]
    public async Task BothStreamsAreRead()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // Far more than a pipe holds: read one stream to its end first and this never exits.
        var result = await MsBuildEvaluator.RunAsync(
            Shell("head -c 400000 /dev/zero | tr '\\0' e >&2; echo done"),
            TimeSpan.FromSeconds(30),
            CancellationToken.None);

        Check.True(result is { ExitCode: 0 }, "it ran to its end");
        Check.Equal("done", result!.Value.Output.Trim(), "with its output");
        Check.Equal(400_000, result.Value.Error.Length, "and all of its errors");
    }

    [Test("A process that runs past its limit is killed with its children, and the limit is reported")]
    public async Task LimitKillsTheTree()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var pidFile = Path.Combine(Directory.CreateTempSubdirectory("precept-eval").FullName, "pid");
        var stopwatch = Stopwatch.StartNew();

        var result = await MsBuildEvaluator.RunAsync(
            Shell($"sleep 30 & echo $! > '{pidFile}'; wait"),
            TimeSpan.FromMilliseconds(500),
            CancellationToken.None);

        Check.True(result is null, "no result: it ran out of time");
        Check.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"returned after {stopwatch.ElapsedMilliseconds} ms, not the child's 30 s");
        var child = await ReadPidAsync(pidFile);
        await Eventually.Until(() => !IsRunning(child), "the child it started was killed too");
    }

    [Test("Cancelling an evaluation kills the process and cancels")]
    public async Task CancelKills()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var pidFile = Path.Combine(Directory.CreateTempSubdirectory("precept-eval").FullName, "pid");
        using var cancel = new CancellationTokenSource();

        var running = MsBuildEvaluator.RunAsync(Shell($"echo $$ > '{pidFile}'; exec sleep 30"), TimeSpan.FromMinutes(1), cancel.Token);
        var pid = await ReadPidAsync(pidFile);
        await cancel.CancelAsync();

        await Check.ThrowsAsync<OperationCanceledException>(() => running, "the caller's cancellation is not a timeout");
        await Eventually.Until(() => !IsRunning(pid), "and the process is gone");
    }
}

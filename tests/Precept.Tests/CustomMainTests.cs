namespace Precept.Tests;

/// <summary>
/// Runs an app that owns its <c>Main</c> as a process. Called from this suite, a wrong assembly could
/// not be told from the right one: the entry assembly and the calling one are the same here.
/// </summary>
[TestSuite("Custom main")]
[TestCategory("unit")]
public class CustomMainTests
{
    [Test("An app with an async Main of its own finds its tests and its startup")]
    public async Task FindsTestsAndStartup()
    {
        var app = Path.Combine(AppContext.BaseDirectory, "Precept.Tests.CustomMain.dll");
        var results = Directory.CreateTempSubdirectory("precept-custom-main");
        try
        {
            var lines = new List<string>();
            var process = new ProcessRunner().Start(
                new("dotnet", [app, "--results-directory", results.FullName], results.FullName,
                    new Dictionary<string, string> { ["PRECEPT_DASHBOARD"] = "Never" }),
                l => { lock (lines) { lines.Add(l); } });

            int exitCode;
            try
            {
                exitCode = await process.Exited.WaitAsync(TimeSpan.FromSeconds(60));
            }
            catch (TimeoutException)
            {
                process.Kill();
                throw;
            }

            lock (lines)
            {
                // 8 is the platform's "no tests ran". The one test fails when the startup was not used.
                Check.Equal(0, exitCode, string.Join(Environment.NewLine, lines));
            }
        }
        finally
        {
            results.Delete(recursive: true);
        }
    }
}

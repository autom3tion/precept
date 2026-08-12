using Microsoft.Extensions.DependencyInjection;

namespace Precept.PackageTests;

/// <summary>
/// Proves the packages carry the settings plumbing a consumer never writes: <c>precept.json</c> and
/// its environment overlay are copied beside the test binary by the package's own build targets,
/// read from there, and the <c>Filter</c> section they declare really does take a test out of the
/// run.
/// </summary>
[TestSuite("Settings, installed from packages")]
[TestCategory("package")]
public class SettingsTests
{
    private static PreceptSettings Settings =>
        PreceptTestContext.Current?.Services.GetRequiredService<PreceptSettings>()
        ?? throw new PreceptAssertionException("Expected an ambient PreceptTestContext.");

    [Test("The PreceptEnvironment build property reaches the run, and outranks precept.json")]
    public void BuildPropertyDecidesTheEnvironment()
    {
        if (Settings.Environment != "packagetest")
        {
            throw new PreceptAssertionException(
                $"Expected 'packagetest' from the PreceptEnvironment build property but got '{Settings.Environment}'. " +
                "The package's build targets should have carried it into runtimeconfig.json." +
                (Settings.Environment == "never-used"
                    ? " The run fell back to the Environment key in precept.json, so that plumbing is broken."
                    : string.Empty));
        }
    }

    [Test("precept.json and its environment overlay both reach the output directory")]
    public void SettingsFilesAreCopiedAndLayered()
    {
        // Only reachable through precept.packagetest.json, which in turn is only reachable because
        // the environment resolved to 'packagetest' — so this covers the copy rule for both files.
        if (Settings.DefaultTimeoutMilliseconds != 45_000)
        {
            throw new PreceptAssertionException(
                $"Expected 45000 from precept.packagetest.json but got {Settings.DefaultTimeoutMilliseconds}.");
        }
    }

    [Test("A test the configured filter excludes must not be discovered")]
    public void ExcludedByConfiguration() =>
        throw new PreceptAssertionException(
            "The Filter section of precept.json should have removed this test from the run entirely.");
}

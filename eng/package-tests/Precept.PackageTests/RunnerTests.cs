using Precept;

namespace Precept.PackageTests;

/// <summary>
/// Proves the Precept.TestPlatform package alone makes a project runnable: the entry point is
/// generated, the framework is registered with Microsoft.Testing.Platform, and attributes,
/// lifecycle hooks and data rows all behave from the packaged assemblies.
/// </summary>
[PreceptFeature("Runner, installed from packages")]
[PreceptCategory("package")]
public class RunnerTests
{
    private string? _hookMarker;

    [PreceptBeforeScenario]
    public void BeforeScenario() => _hookMarker = "ready";

    [PreceptScenario("A plain test from the package runs")]
    public void PlainTestRuns()
    {
    }

    [PreceptScenario("Lifecycle hooks run around the test body")]
    public void HooksRun()
    {
        if (_hookMarker != "ready")
        {
            throw new PreceptAssertionException("Expected [PreceptBeforeScenario] to have run first.");
        }
    }

    [PreceptScenario("The ambient context is available to a packaged consumer")]
    public void ContextIsAmbient()
    {
        var context = PreceptTestContext.Current
            ?? throw new PreceptAssertionException("Expected an ambient PreceptTestContext.");

        if (!context.Categories.Contains("package"))
        {
            throw new PreceptAssertionException("Expected the class-level category to reach the context.");
        }
    }

    [PreceptScenario("Data rows expand into separate test cases")]
    [PreceptRow(2, 3, 5)]
    [PreceptRow(10, 5, 15)]
    public void RowsExpand(int left, int right, int total)
    {
        if (left + right != total)
        {
            throw new PreceptAssertionException($"Expected {left} + {right} to be {total}.");
        }
    }

    [PreceptScenario("An ignored test is reported as skipped")]
    [PreceptIgnore("Verifies the skip path travels through the package.")]
    public void IgnoredTest() => throw new PreceptAssertionException("An ignored test must never run.");
}

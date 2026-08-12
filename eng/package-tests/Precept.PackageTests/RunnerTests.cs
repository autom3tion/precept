using Precept;

namespace Precept.PackageTests;

/// <summary>
/// Proves the Precept.TestPlatform package alone makes a project runnable: the entry point is
/// generated, the framework is registered with Microsoft.Testing.Platform, and attributes,
/// lifecycle hooks and data rows all behave from the packaged assemblies.
/// </summary>
[TestSuite("Runner, installed from packages")]
[TestCategory("package")]
public class RunnerTests
{
    private string? _hookMarker;

    [BeforeTest]
    public void BeforeScenario() => _hookMarker = "ready";

    [Test("A plain test from the package runs")]
    public void PlainTestRuns()
    {
    }

    [Test("Lifecycle hooks run around the test body")]
    public void HooksRun()
    {
        if (_hookMarker != "ready")
        {
            throw new PreceptAssertionException("Expected [BeforeTest] to have run first.");
        }
    }

    [Test("The ambient context is available to a packaged consumer")]
    public void ContextIsAmbient()
    {
        var context = PreceptTestContext.Current
            ?? throw new PreceptAssertionException("Expected an ambient PreceptTestContext.");

        if (!context.Categories.Contains("package"))
        {
            throw new PreceptAssertionException("Expected the class-level category to reach the context.");
        }
    }

    [Test("Data rows expand into separate test cases")]
    [TestCase(2, 3, 5)]
    [TestCase(10, 5, 15)]
    public void RowsExpand(int left, int right, int total)
    {
        if (left + right != total)
        {
            throw new PreceptAssertionException($"Expected {left} + {right} to be {total}.");
        }
    }

    [Test("An ignored test is reported as skipped")]
    [Ignore("Verifies the skip path travels through the package.")]
    public void IgnoredTest() => throw new PreceptAssertionException("An ignored test must never run.");
}

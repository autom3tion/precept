namespace Precept.Sample.Tests;

/// <summary>
/// Exercises the runner itself without any Gherkin in the way: lifecycle ordering, data rows,
/// skipping, retry and failure reporting.
/// </summary>
[TestSuite("Runner smoke tests")]
[TestCategory("smoke")]
public class RunnerSmokeTests
{
    private static readonly List<string> Journal = [];

    private string? _scenarioMarker;

    [BeforeSuite]
    public static void BeforeFeature() => Journal.Add("before-feature");

    [AfterSuite]
    public static void AfterFeature() => Journal.Add("after-feature");

    [BeforeTest]
    public void BeforeScenario() => _scenarioMarker = "ready";

    [AfterTest]
    public void AfterScenario() => Journal.Add($"after-scenario:{PreceptTestContext.Current?.Outcome}");

    [Test("The before-scenario hook runs before the test body")]
    public void HooksRunInOrder()
    {
        if (_scenarioMarker != "ready")
        {
            throw new PreceptAssertionException("Expected [BeforeTest] to have run first.");
        }
    }

    [Test("The ambient context describes the running test")]
    public void ContextIsAmbient()
    {
        var context = PreceptTestContext.Current
            ?? throw new PreceptAssertionException("Expected an ambient PreceptTestContext.");

        if (context.MethodName != nameof(ContextIsAmbient))
        {
            throw new PreceptAssertionException($"Expected MethodName '{nameof(ContextIsAmbient)}', got '{context.MethodName}'.");
        }

        if (!context.Categories.Contains("smoke"))
        {
            throw new PreceptAssertionException("Expected the class-level category to reach the context.");
        }
    }

    [Test("The context flows across await boundaries")]
    public async Task ContextFlowsAcrossAwait()
    {
        var before = PreceptTestContext.Current?.TestId;
        await Task.Yield();
        await Task.Delay(10);

        if (PreceptTestContext.Current?.TestId != before)
        {
            throw new PreceptAssertionException("Expected the ambient context to flow across awaits.");
        }
    }

    [Test("Adding numbers")]
    [TestCase(1, 2, 3)]
    [TestCase(10, 5, 15)]
    [TestCase("7", "8", "15", DisplayName = "strings are coerced to int")]
    public void Adds(int left, int right, int expected)
    {
        if (left + right != expected)
        {
            throw new PreceptAssertionException($"Expected {left} + {right} to be {expected}.");
        }
    }

    [Test("A skipped test is never executed")]
    [Ignore("Demonstrates the skip path.")]
    public void AlwaysSkipped() => throw new InvalidOperationException("This body must never run.");

    [Test("A test can skip itself at runtime")]
    public void SkipsItself() => throw new PreceptIgnoreException("Nothing to do in this environment.");

    [Test("An unimplemented step is inconclusive, not a failure")]
    public void Pending() => throw new PreceptPendingException("Step not implemented yet.");

    [Test("A flaky test passes once it is retried")]
    [Retry(2, DelayMilliseconds = 5)]
    public void EventuallyPasses()
    {
        var attempt = PreceptTestContext.Current!.Attempt;
        PreceptTestContext.Current!.Log($"attempt {attempt}");

        if (attempt < 3)
        {
            throw new PreceptAssertionException($"Failing on attempt {attempt} to exercise the retry path.");
        }
    }
}

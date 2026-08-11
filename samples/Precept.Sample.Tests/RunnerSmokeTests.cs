namespace Precept.Sample.Tests;

/// <summary>
/// Exercises the runner itself without any Gherkin in the way: lifecycle ordering, data rows,
/// skipping, retry and failure reporting.
/// </summary>
[PreceptFeature("Runner smoke tests")]
[PreceptCategory("smoke")]
public class RunnerSmokeTests
{
    private static readonly List<string> Journal = [];

    private string? _scenarioMarker;

    [PreceptBeforeFeature]
    public static void BeforeFeature() => Journal.Add("before-feature");

    [PreceptAfterFeature]
    public static void AfterFeature() => Journal.Add("after-feature");

    [PreceptBeforeScenario]
    public void BeforeScenario() => _scenarioMarker = "ready";

    [PreceptAfterScenario]
    public void AfterScenario() => Journal.Add($"after-scenario:{PreceptTestContext.Current?.Outcome}");

    [PreceptScenario("The before-scenario hook runs before the test body")]
    public void HooksRunInOrder()
    {
        if (_scenarioMarker != "ready")
        {
            throw new PreceptAssertionException("Expected [PreceptBeforeScenario] to have run first.");
        }
    }

    [PreceptScenario("The ambient context describes the running test")]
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

    [PreceptScenario("The context flows across await boundaries")]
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

    [PreceptScenario("Adding numbers")]
    [PreceptRow(1, 2, 3)]
    [PreceptRow(10, 5, 15)]
    [PreceptRow("7", "8", "15", DisplayName = "strings are coerced to int")]
    public void Adds(int left, int right, int expected)
    {
        if (left + right != expected)
        {
            throw new PreceptAssertionException($"Expected {left} + {right} to be {expected}.");
        }
    }

    [PreceptScenario("A skipped test is never executed")]
    [PreceptIgnore("Demonstrates the skip path.")]
    public void AlwaysSkipped() => throw new InvalidOperationException("This body must never run.");

    [PreceptScenario("A test can skip itself at runtime")]
    public void SkipsItself() => throw new PreceptIgnoreException("Nothing to do in this environment.");

    [PreceptScenario("An unimplemented step is inconclusive, not a failure")]
    public void Pending() => throw new PreceptPendingException("Step not implemented yet.");

    [PreceptScenario("A flaky test passes once it is retried")]
    [PreceptRetry(3, DelayMilliseconds = 5)]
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

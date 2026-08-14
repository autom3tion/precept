using System.Reflection;

namespace Precept.TestPlatform.Discovery;

/// <summary>A single executable test case: one method, optionally bound to one row of arguments.</summary>
internal sealed class PreceptTestCase
{
    public required string Uid { get; init; }

    public required string DisplayName { get; init; }

    public required PreceptTestClass DeclaringClass { get; init; }

    public required MethodInfo Method { get; init; }

    /// <summary>Arguments for a data-driven row, or <see langword="null"/> for a plain test.</summary>
    public object?[]? Arguments { get; init; }

    public required IReadOnlyList<string> Categories { get; init; }

    /// <summary>Non-null when the test should be reported as skipped without running.</summary>
    public string? SkipReason { get; init; }

    public bool NonParallelizable { get; init; }

    /// <summary>Runs allowed, which is one more than the retries <c>[Retry]</c> asked for.</summary>
    public int MaxAttempts { get; init; } = 1;

    public int RetryDelayMilliseconds { get; init; }

    /// <summary>Per-test timeout in milliseconds; 0 means no timeout.</summary>
    public int TimeoutMilliseconds { get; init; }

    /// <summary>Path of the source file declaring the test, when the assembly ships symbols.</summary>
    public string? SourceFile { get; init; }

    public int SourceLine { get; init; }

    public override string ToString() => Uid;
}

/// <summary>
/// A class holding tests, together with its lifecycle hooks. All tests in one class run
/// sequentially on the same instance-per-test basis so that feature-level state is predictable.
/// </summary>
internal sealed class PreceptTestClass
{
    public required Type Type { get; init; }

    /// <summary>
    /// Title from <c>[TestSuite("…")]</c> — the Gherkin feature title on a generated class — falling
    /// back to the full type name. Reports group by it, so a feature reads as its own title rather
    /// than as the class Reqnroll named after it.
    /// </summary>
    public required string SuiteName { get; init; }

    /// <summary>
    /// Narrative from <c>[TestSuite(Description = "…")]</c> — the lines under a Gherkin feature
    /// heading — or <see langword="null"/> when the suite has none. The generator writes an empty
    /// string for a feature without one, which is normalised away here so a reporter has one thing
    /// to check rather than two.
    /// </summary>
    public string? SuiteDescription { get; init; }

    /// <summary>Static hook run once before the first test of this class.</summary>
    public MethodInfo? BeforeFeature { get; init; }

    /// <summary>Static hook run once after the last test of this class.</summary>
    public MethodInfo? AfterFeature { get; init; }

    /// <summary>Instance hook run before each test.</summary>
    public MethodInfo? BeforeScenario { get; init; }

    /// <summary>Instance hook run after each test, including after a failure.</summary>
    public MethodInfo? AfterScenario { get; init; }

    public List<PreceptTestCase> Tests { get; } = [];

    /// <summary>True when every test in the class must run without any other test in flight.</summary>
    public bool NonParallelizable { get; init; }

    public override string ToString() => Type.FullName ?? Type.Name;
}

namespace Precept;

/// <summary>What a reporter is told before the first test runs.</summary>
public sealed record PreceptRunStarting
{
    /// <summary>
    /// Identifier for this run, unique to the process. Reporters that open something at the start
    /// and close it at the end — a ReportPortal launch, an Azure DevOps test run — use it to name
    /// what they opened, and it appears again on <see cref="PreceptRunSummary.RunId"/>.
    /// </summary>
    public required string RunId { get; init; }

    /// <summary>The environment the suite is running against, as resolved for the run.</summary>
    public required string Environment { get; init; }

    /// <summary>Simple name of the test assembly.</summary>
    public required string AssemblyName { get; init; }

    /// <summary>When the run started.</summary>
    public required DateTimeOffset StartTime { get; init; }

    /// <summary>How many tests this run will execute, after every filter has been applied.</summary>
    public required int TestCount { get; init; }
}

/// <summary>What a reporter is told when a test begins.</summary>
public sealed record PreceptTestStarting
{
    /// <summary>Stable identifier for the test, the same one <see cref="PreceptTestReport.TestId"/> carries.</summary>
    public required string TestId { get; init; }

    /// <summary>Human readable name, including the example row for a data-driven test.</summary>
    public required string DisplayName { get; init; }

    /// <summary>Full name of the class declaring the test.</summary>
    public required string ClassName { get; init; }

    /// <summary>
    /// Title of the suite the test belongs to: the Gherkin feature title, or whatever
    /// <c>[TestSuite("…")]</c> was given, falling back to <see cref="ClassName"/>.
    /// </summary>
    public required string SuiteName { get; init; }

    /// <summary>
    /// The suite's narrative — the lines under a Gherkin feature heading — or
    /// <see langword="null"/> when it has none.
    /// </summary>
    public string? SuiteDescription { get; init; }

    /// <summary>When the test started.</summary>
    public required DateTimeOffset StartTime { get; init; }

    /// <summary>Categories (Gherkin tags) that apply to the test.</summary>
    public IReadOnlyList<string> Categories { get; init; } = [];
}

/// <summary>Everything a finished test has to say about itself.</summary>
public sealed record PreceptTestReport
{
    /// <summary>Stable identifier for the test, matching the one used in the platform's own reports.</summary>
    public required string TestId { get; init; }

    /// <summary>Human readable name, including the example row for a data-driven test.</summary>
    public required string DisplayName { get; init; }

    /// <summary>Full name of the class declaring the test.</summary>
    public required string ClassName { get; init; }

    /// <summary>
    /// Title of the suite the test belongs to: the Gherkin feature title, or whatever
    /// <c>[TestSuite("…")]</c> was given, falling back to <see cref="ClassName"/>. This is what a
    /// report groups by — <see cref="ClassName"/> stays the identity of the code behind it.
    /// </summary>
    public required string SuiteName { get; init; }

    /// <summary>
    /// The suite's narrative — the "In order to… As a… I want…" lines under a Gherkin feature
    /// heading — or <see langword="null"/> when it has none.
    /// </summary>
    public string? SuiteDescription { get; init; }

    /// <summary>Name of the test method.</summary>
    public required string MethodName { get; init; }

    /// <summary>The verdict.</summary>
    public required PreceptOutcome Outcome { get; init; }

    /// <summary>When the test started.</summary>
    public required DateTimeOffset StartTime { get; init; }

    /// <summary>When the test reached its verdict.</summary>
    public required DateTimeOffset EndTime { get; init; }

    /// <summary>How long the test took, retries included.</summary>
    public required TimeSpan Duration { get; init; }

    /// <summary>Categories (Gherkin tags) that apply to the test.</summary>
    public IReadOnlyList<string> Categories { get; init; } = [];

    /// <summary>Why the test was skipped, when it was.</summary>
    public string? SkipReason { get; init; }

    /// <summary>
    /// The exception that ended the test. Kept as the exception rather than flattened to a string so
    /// a reporter can look at its type, or walk its inner exceptions, when that is what its
    /// destination wants.
    /// </summary>
    public Exception? Failure { get; init; }

    /// <summary>How many times the test ran; greater than one only after a retry.</summary>
    public int Attempts { get; init; } = 1;

    /// <summary>Lines the test logged through <see cref="PreceptTestContext.Log"/>.</summary>
    public IReadOnlyList<string> Messages { get; init; } = [];

    /// <summary>Files the test produced — screenshots, traces, request logs.</summary>
    public IReadOnlyList<PreceptArtifact> Artifacts { get; init; } = [];

    /// <summary>Source file declaring the test, when the assembly ships symbols.</summary>
    public string? SourceFile { get; init; }

    /// <summary>Line in <see cref="SourceFile"/>, or 0.</summary>
    public int SourceLine { get; init; }

    /// <summary>Message of <see cref="Failure"/>, or <see langword="null"/>.</summary>
    public string? FailureMessage => Failure?.Message;

    /// <summary>Stack trace of <see cref="Failure"/>, or <see langword="null"/>.</summary>
    public string? FailureStackTrace => Failure?.StackTrace;

    /// <summary>Full type name of <see cref="Failure"/>, or <see langword="null"/>.</summary>
    public string? FailureType => Failure?.GetType().FullName;

    /// <summary>True when the test only reached this verdict after being rerun.</summary>
    public bool IsFlaky => Attempts > 1 && Outcome is PreceptOutcome.Passed;
}

/// <summary>The run, counted up, delivered after the last test.</summary>
public sealed record PreceptRunSummary
{
    /// <summary>The identifier <see cref="PreceptRunStarting.RunId"/> carried.</summary>
    public required string RunId { get; init; }

    /// <summary>The environment the suite ran against.</summary>
    public required string Environment { get; init; }

    /// <summary>Simple name of the test assembly.</summary>
    public required string AssemblyName { get; init; }

    /// <summary>When the run started.</summary>
    public required DateTimeOffset StartTime { get; init; }

    /// <summary>When the last test finished.</summary>
    public required DateTimeOffset EndTime { get; init; }

    /// <summary>Wall-clock length of the run, which is less than the sum of the tests when they ran in parallel.</summary>
    public TimeSpan Duration => EndTime - StartTime;

    /// <summary>Tests that reached a verdict.</summary>
    public required int Total { get; init; }

    /// <summary>Tests that passed.</summary>
    public required int Passed { get; init; }

    /// <summary>Tests that failed.</summary>
    public required int Failed { get; init; }

    /// <summary>Tests that were skipped.</summary>
    public required int Skipped { get; init; }

    /// <summary>Tests that could not reach a verdict.</summary>
    public required int Inconclusive { get; init; }

    /// <summary>Tests that passed, but only after a retry.</summary>
    public required int Flaky { get; init; }

    /// <summary>
    /// The failures, up to <see cref="PreceptReportingSettings.MaxTrackedFailures"/>. Here because
    /// a summary notification is the common case and accumulating them is otherwise the first thing
    /// every such reporter would have to write; <see cref="Failed"/> is the true count, so a card
    /// rendering this list can say how many it is not showing.
    /// </summary>
    public IReadOnlyList<PreceptTestReport> Failures { get; init; } = [];

    /// <summary>True when nothing failed.</summary>
    public bool IsSuccess => Failed == 0;
}

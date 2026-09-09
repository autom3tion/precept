using global::Reqnroll.Tracing;

namespace Precept.Reqnroll;

/// <summary>
/// Sends Reqnroll's step trace to the test that produced it, instead of to the process console.
/// </summary>
/// <remarks>
/// <para>
/// Reqnroll's own listener writes every step with <c>Console.WriteLine</c>. That output
/// belongs to no test, which costs it three ways: <c>dotnet test</c> and IDE test explorers run the
/// test host as a child process and never show its raw stdout, so the steps of a passing scenario
/// are simply invisible; scenarios running in parallel interleave their steps into one another; and
/// nothing reaches a report, because a report is assembled per test.
/// </para>
/// <para>
/// Routing through <see cref="PreceptTestContext.Log"/> fixes all three at once — the lines become
/// the test's own, which is what the runner publishes as its standard output, writes into a TRX,
/// and hands to every <see cref="IPreceptReporter"/>.
/// </para>
/// <para>
/// Whether successful steps are traced at all remains Reqnroll's decision, through
/// <c>Reqnroll:TraceSuccessfulSteps</c> in <c>precept.json</c> (see
/// <see cref="PreceptReqnrollSettings"/>): this listener is only asked to write what Reqnroll has
/// already decided to trace.
/// </para>
/// </remarks>
public sealed class PreceptTraceListener : ITraceListener
{
    /// <summary>Writes a step, or anything else a binding traced.</summary>
    public void WriteTestOutput(string message) => Write(message);

    /// <summary>
    /// Writes Reqnroll's own commentary — the binding a step resolved to and how long it took.
    /// </summary>
    /// <remarks>
    /// Kept with the arrow prefix Reqnroll's default listener uses, so a log reads as it always did.
    /// </remarks>
    public void WriteToolOutput(string message) => Write($"-> {message}");

    /// <summary>
    /// Falls back to the console when no test is running. Reqnroll traces which plugins it loaded
    /// and which configuration file it found while the global container is being built, long before
    /// the first scenario — there is no test for those to belong to, and losing them would make a
    /// plugin that failed to load that much harder to notice.
    /// </summary>
    private static void Write(string message)
    {
        if (PreceptTestContext.Current is { } test)
        {
            test.Log(message);
            return;
        }

        Console.WriteLine(message);
    }
}

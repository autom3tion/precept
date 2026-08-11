namespace Precept;

/// <summary>The result of running a single test.</summary>
public enum PreceptOutcome
{
    /// <summary>The test ran to completion without an assertion or unhandled failure.</summary>
    Passed,

    /// <summary>The test was not executed and should be reported as skipped.</summary>
    Skipped,

    /// <summary>The test failed: an assertion did not hold, or the body threw.</summary>
    Failed,

    /// <summary>
    /// The test could not produce a verdict — a missing step binding, a pending
    /// implementation, or an environment problem that is not the code under test's fault.
    /// </summary>
    Inconclusive,
}

/// <summary>
/// Thrown to abandon a test and report it as <see cref="PreceptOutcome.Skipped"/>. Throwing this
/// from a scenario body, a step, or a <c>[PreceptBeforeScenario]</c> hook skips the test.
/// </summary>
public class PreceptIgnoreException : Exception
{
    public PreceptIgnoreException()
        : base("Test skipped.")
    {
    }

    public PreceptIgnoreException(string message)
        : base(message)
    {
    }

    public PreceptIgnoreException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Thrown when a scenario reaches a step that has no implementation yet. Reported as
/// <see cref="PreceptOutcome.Inconclusive"/> so unfinished work does not read as a regression.
/// </summary>
public class PreceptPendingException : Exception
{
    public PreceptPendingException()
        : base("One or more step definitions are not implemented yet.")
    {
    }

    public PreceptPendingException(string message)
        : base(message)
    {
    }

    public PreceptPendingException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Thrown when a test cannot reach a verdict for environmental reasons. Reported as
/// <see cref="PreceptOutcome.Inconclusive"/>.
/// </summary>
public class PreceptInconclusiveException : Exception
{
    public PreceptInconclusiveException()
        : base("Test result is inconclusive.")
    {
    }

    public PreceptInconclusiveException(string message)
        : base(message)
    {
    }

    public PreceptInconclusiveException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Thrown when an assertion fails. Modules that ship their own assertions derive from this so the
/// runner can distinguish an assertion failure from an unexpected crash.
/// </summary>
public class PreceptAssertionException : Exception
{
    public PreceptAssertionException(string message)
        : base(message)
    {
    }

    public PreceptAssertionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

namespace Precept.TestPlatform.Execution;

/// <summary>
/// Told when each attempt of a test starts and ends, on the test's own flow. It is on the execution
/// path, so an implementation must not block and must not throw.
/// </summary>
internal interface ITestAttemptObserver
{
    void AttemptStarted(PreceptTestContext context);

    void AttemptEnded(PreceptTestContext context);
}

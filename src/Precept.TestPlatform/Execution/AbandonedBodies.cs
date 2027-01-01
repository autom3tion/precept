namespace Precept.TestPlatform.Execution;

/// <summary>
/// The test bodies a limit abandoned and that still run. A thread cannot be stopped in .NET, so what
/// must not run beside one has to wait for it: the test's own rerun, and a <c>[NonParallelizable]</c> class.
/// </summary>
/// <param name="grace">
/// How long to wait. Not without limit: a body that never ends would hold the run open, which is what
/// abandoning it prevents. Most end at once, when the cleanup disposes what they were waiting on.
/// </param>
internal sealed class AbandonedBodies(TimeSpan grace)
{
    private readonly ConcurrentDictionary<Task, string> _running = new();

    /// <summary>How long a wait goes on, for a message about one that was not enough.</summary>
    public string Grace => string.Create(CultureInfo.InvariantCulture, $"{grace.TotalSeconds:0.###} s");

    /// <summary>Remembers a body until it ends, or until a wait for it was in vain.</summary>
    public void Add(Task body, string testId)
    {
        _running[body] = testId;
        _ = body.ContinueWith(
            ended => _running.TryRemove(ended, out _),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>Waits for one body, and says whether it ended.</summary>
    public async Task<bool> EndedAsync(Task body, CancellationToken runToken)
    {
        await body.WaitAsync(grace, runToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return body.IsCompleted;
    }

    /// <summary>
    /// Waits for every body. One that goes on is named on the console and not waited for again, so it
    /// costs a run one wait and not one for each test that follows.
    /// </summary>
    public async Task WaitForAllAsync(CancellationToken runToken)
    {
        var running = _running.ToArray();
        if (running.Length == 0)
        {
            return;
        }

        await EndedAsync(Task.WhenAll(running.Select(entry => entry.Key)), runToken).ConfigureAwait(false);

        // A run that is over starts nothing the bodies could disturb.
        if (runToken.IsCancellationRequested)
        {
            return;
        }

        foreach (var (body, testId) in running.Where(entry => !entry.Key.IsCompleted))
        {
            _running.TryRemove(body, out _);
            await Console.Error.WriteLineAsync(
                $"[Precept] The body of '{testId}' exceeded its timeout and still runs {Grace} later. The [NonParallelizable] tests that follow may run beside it.")
                .ConfigureAwait(false);
        }
    }
}

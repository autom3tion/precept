namespace Precept.TestPlatform.Execution;

/// <summary>
/// The one clock a run is held to: <see cref="PreceptSettings.RunTimeoutMinutes"/>, combined with
/// the platform's own cancellation into the token every test runs under. Nothing else in the run
/// has a default limit — see the setting for why — so this is what stands between a step that
/// waits forever and a build agent that has to be killed.
/// </summary>
/// <remarks>
/// Not started while a debugger is attached. A run under a debugger is stopped at breakpoints for
/// as long as someone is looking at it, and a limit that fires in the middle of that closes the
/// browser under the person debugging — which is the failure a per-test default used to produce,
/// and the reason no timeout of any kind is enforced under a debugger.
/// </remarks>
internal sealed class PreceptRunDeadline : IDisposable
{
    /// <summary>
    /// How long a teardown hook may go on once the run has ended. Not nothing, because cleaning up is
    /// what is still wanted then; not unlimited, because a hook that never returns is a run that never ends.
    /// </summary>
    public static readonly TimeSpan TeardownGrace = TimeSpan.FromSeconds(30);

    private readonly CancellationTokenSource _source;
    private readonly CancellationToken _platform;
    private readonly TimeSpan _limit;

    public PreceptRunDeadline(PreceptSettings settings, bool debuggerAttached, CancellationToken platformToken)
        : this(TimeSpan.FromMinutes(Math.Max(0, settings.RunTimeoutMinutes)), debuggerAttached, platformToken)
    {
    }

    /// <param name="limit">The run's limit; zero or less means none. Minutes in the setting, any span here so the rule can be tested in milliseconds.</param>
    /// <param name="debuggerAttached">When true the limit is never started.</param>
    /// <param name="platformToken">The platform's own cancellation, which the deadline's token follows as well.</param>
    public PreceptRunDeadline(TimeSpan limit, bool debuggerAttached, CancellationToken platformToken)
    {
        _platform = platformToken;
        _limit = limit;
        _source = CancellationTokenSource.CreateLinkedTokenSource(platformToken);

        if (limit > TimeSpan.Zero && !debuggerAttached)
        {
            _source.CancelAfter(limit);
        }
    }

    /// <summary>Cancelled when the run is out of time or the platform cancelled the run.</summary>
    public CancellationToken Token => _source.Token;

    /// <summary>
    /// True once the limit has fired. A run the platform cancelled — Ctrl+C, the IDE's stop button —
    /// is not out of time, however long it ran, and reads as false here.
    /// </summary>
    public bool HasExpired => _source.IsCancellationRequested && !_platform.IsCancellationRequested;

    /// <summary>The failure a test cut off by the limit reports.</summary>
    public TimeoutException Failure(string what) =>
        new($"{what}: the run exceeded its {_limit.TotalMinutes:0.###} minute limit. Raise RunTimeoutMinutes in precept.json if the suite needs longer.");

    public void Dispose() => _source.Dispose();
}

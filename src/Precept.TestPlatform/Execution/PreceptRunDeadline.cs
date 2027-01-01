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
    /// How long teardown hooks may go on, all of them together, once the run has ended. Not nothing,
    /// because cleaning up is what is still wanted then; not unlimited, because a hook that never returns
    /// is a run that never ends.
    /// </summary>
    private static readonly TimeSpan DefaultTeardownGrace = TimeSpan.FromSeconds(30);

    private readonly CancellationTokenSource _ended;
    private readonly CancellationTokenSource _run = new();
    private readonly CancellationTokenSource _teardown = new();
    private readonly CancellationTokenRegistration _onEnded;
    private readonly CancellationToken _platform;
    private readonly TimeSpan _limit;

    public PreceptRunDeadline(PreceptSettings settings, bool debuggerAttached, CancellationToken platformToken)
        : this(TimeSpan.FromMinutes(Math.Max(0, settings.RunTimeoutMinutes)), debuggerAttached, platformToken)
    {
    }

    /// <param name="limit">The run's limit; zero or less means none. Minutes in the setting, any span here so the rule can be tested in milliseconds.</param>
    /// <param name="debuggerAttached">When true the limit is never started.</param>
    /// <param name="platformToken">The platform's own cancellation, which the deadline's token follows as well.</param>
    /// <param name="teardownGrace">How long teardown may go on once the run has ended; 30 seconds when not given.</param>
    public PreceptRunDeadline(TimeSpan limit, bool debuggerAttached, CancellationToken platformToken, TimeSpan? teardownGrace = null)
    {
        TeardownGrace = teardownGrace ?? DefaultTeardownGrace;
        _platform = platformToken;
        _limit = limit;
        _ended = CancellationTokenSource.CreateLinkedTokenSource(platformToken);

        // The teardown clock starts before anything else hears that the run ended. Cancelling runs what
        // waits on the token inline, so a clock registered on the same token could start late.
        _onEnded = _ended.Token.Register(() =>
        {
            _teardown.CancelAfter(TeardownGrace);
            _run.Cancel();
        });

        if (limit > TimeSpan.Zero && !debuggerAttached)
        {
            _ended.CancelAfter(limit);
        }
    }

    /// <summary>Cancelled when the run is out of time or the platform cancelled the run.</summary>
    public CancellationToken Token => _run.Token;

    /// <summary>
    /// Cancelled once <see cref="TeardownGrace"/> has passed since the run ended. One token for every
    /// teardown hook: a grace of its own for each would add up to a run that goes on long after its limit.
    /// </summary>
    public CancellationToken TeardownToken => _teardown.Token;

    /// <summary>How long teardown may go on once the run has ended.</summary>
    public TimeSpan TeardownGrace { get; }

    /// <summary>
    /// True once the limit has fired. A run the platform cancelled — Ctrl+C, the IDE's stop button —
    /// is not out of time, however long it ran, and reads as false here.
    /// </summary>
    public bool HasExpired => _ended.IsCancellationRequested && !_platform.IsCancellationRequested;

    /// <summary>The failure a test cut off by the limit reports.</summary>
    public TimeoutException Failure(string what) =>
        new($"{what}: the run exceeded its {_limit.TotalMinutes:0.###} minute limit. Raise RunTimeoutMinutes in precept.json if the suite needs longer.");

    public void Dispose()
    {
        // First, and it waits for a callback in progress, which uses the other two.
        _onEnded.Dispose();
        _ended.Dispose();
        _run.Dispose();
        _teardown.Dispose();
    }
}

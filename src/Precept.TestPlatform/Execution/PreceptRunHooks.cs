namespace Precept.TestPlatform.Execution;

/// <summary>
/// Runs a project's <see cref="IPreceptStartup.BeforeRunAsync"/> and
/// <see cref="IPreceptStartup.AfterRunAsync"/> as a pair: the first once, on the first request that
/// actually runs tests, and the second only when the first was called.
/// </summary>
/// <remarks>
/// <para>
/// Kept out of <c>PreceptTestFramework</c> so the rule is testable without platform types, and
/// because the rule is the whole point. The platform opens a session for a discovery request just as
/// it does for a run — <c>--list-tests</c>, and every refresh of a test explorer's tree, which an IDE
/// does after each build. A hook that seeds a database or signs a browser in belongs to a run, not
/// to a tree refresh, so it cannot live in session creation: it has to wait until a request says
/// tests are about to run.
/// </para>
/// <para>
/// The after hook runs when the before hook was <em>attempted</em>, not only when it succeeded. A
/// hook that failed halfway through seeding is the one most in need of its own teardown, and the
/// project's hook is the only thing that knows what to undo.
/// </para>
/// </remarks>
internal sealed class PreceptRunHooks
{
    private readonly IPreceptStartup? _startup;
    private readonly IServiceProvider _services;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _started;

    public PreceptRunHooks(IPreceptStartup? startup, IServiceProvider services)
    {
        _startup = startup;
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    /// <summary>Whether the before hook has been attempted, and the after hook is therefore owed.</summary>
    public bool HasStarted => _started;

    /// <summary>Runs the before hook if it has not run yet. Safe to call once per request.</summary>
    /// <exception cref="InvalidOperationException">The hook threw; the cause is the inner exception.</exception>
    public async Task StartAsync()
    {
        if (_startup is null)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_started)
            {
                return;
            }

            _started = true;

            try
            {
                await _startup.BeforeRunAsync(_services).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Precept's IPreceptStartup.BeforeRunAsync failed in '{_startup.GetType().FullName}': {ex.Message}", ex);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Runs the after hook, if the before hook was attempted.</summary>
    public async Task FinishAsync()
    {
        if (_startup is null || !_started)
        {
            return;
        }

        await _startup.AfterRunAsync(_services).ConfigureAwait(false);
    }
}

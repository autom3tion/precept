namespace Precept.TestPlatform.Dashboard;

/// <summary>
/// Where a tool reaches a run. The run never looks for anything: it holds this, and takes whoever
/// has connected when it next has a moment. An interface so the feed can be tested with no pipe.
/// </summary>
internal interface IRunListener : IAsyncDisposable
{
    /// <summary>Completes when <see cref="TryTake"/> has something to hand over.</summary>
    Task Waiting { get; }

    /// <summary>A client that has connected since the last call, or <see langword="null"/>.</summary>
    IDashboardTransport? TryTake();
}

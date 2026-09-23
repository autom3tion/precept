namespace Precept;

/// <summary>
/// Where a module offers something a person might want to watch while a test runs — a browser
/// page, chiefly. Registered by the runner; resolve it from <see cref="PreceptTestContext.Services"/>.
/// </summary>
/// <remarks>
/// Attaching is free when nobody is watching: the runner records the source and does nothing else
/// until a dashboard asks for it. A module attaches when it creates the thing and disposes the
/// returned handle when it tears it down.
/// </remarks>
public interface IPreceptLiveView
{
    /// <summary>Offers <paramref name="source"/> for <paramref name="test"/>, under <paramref name="name"/>.</summary>
    /// <param name="test">The test the source belongs to.</param>
    /// <param name="name">
    /// What distinguishes it from the test's other sources — a browser session's name, empty for
    /// the default one.
    /// </param>
    /// <param name="kind">What it is, for the page to label it: <c>chromium</c>, <c>firefox</c>, <c>webkit</c>.</param>
    /// <param name="source">What produces the frames.</param>
    /// <returns>A handle that withdraws the source when disposed.</returns>
    IDisposable Attach(PreceptTestContext test, string name, string kind, IPreceptFrameSource source);
}

/// <summary>Produces frames of something being watched, only while it is asked to.</summary>
public interface IPreceptFrameSource
{
    /// <summary>
    /// Starts producing frames and hands each to <paramref name="onFrame"/>. Waiting for that call to
    /// complete is how a source learns it is producing faster than the frames can be sent.
    /// </summary>
    Task StartAsync(PreceptFrameRequest request, Func<PreceptFrame, ValueTask> onFrame, CancellationToken cancellationToken);

    /// <summary>
    /// Stops producing frames. Called when nobody is watching any more, and only after a call to
    /// <see cref="StartAsync"/> has completed — a stop that arrives mid-start waits for the start to
    /// finish first, rather than racing it. It may also be called without <see cref="StartAsync"/>
    /// ever having been called at all, if watching stopped before starting began.
    /// </summary>
    Task StopAsync();
}

/// <summary>How a watcher wants its frames.</summary>
/// <param name="MaxWidth">Widest frame wanted, in pixels; a source scales down to it.</param>
/// <param name="Quality">JPEG quality, 1–100.</param>
/// <param name="MaxFramesPerSecond">The most frames a second worth producing.</param>
public sealed record PreceptFrameRequest(int MaxWidth, int Quality, double MaxFramesPerSecond);

/// <summary>One JPEG frame.</summary>
public sealed record PreceptFrame(ReadOnlyMemory<byte> Jpeg, int Width, int Height, DateTimeOffset Timestamp);

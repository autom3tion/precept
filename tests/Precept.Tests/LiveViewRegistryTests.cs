using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;
using static Precept.Tests.DashboardTestData;

namespace Precept.Tests;

[TestSuite("Live view registry")]
[TestCategory("unit")]
public class LiveViewRegistryTests
{
    private static (LiveViewRegistry Registry, FakeSink Sink) Connected(Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        var registry = delay is null ? new LiveViewRegistry(static (_, _) => Task.CompletedTask) : new LiveViewRegistry(delay);
        var sink = new FakeSink();
        registry.Connect(sink);
        return (registry, sink);
    }

    [Test("Attaching with nobody watching records the source and starts nothing")]
    public void AttachIsQuietWhenUnwatched()
    {
        var registry = new LiveViewRegistry();
        var source = new FakeFrameSource();

        using var handle = registry.Attach(Context("a"), "", "chromium", source);

        Check.Equal(1, registry.Attached.Count, "the source is remembered for a dashboard that joins later");
        Check.Equal(0, source.Starts, "no dashboard, no frames");
    }

    [Test("A connected dashboard is told when a source comes and goes")]
    public void AttachAndDetachArePublished()
    {
        var (registry, sink) = Connected();

        var handle = registry.Attach(Context("a"), "admin", "chromium", new FakeFrameSource());
        handle.Dispose();
        handle.Dispose();

        Check.True(sink.Posted[0] is LiveSessionAttachedMessage { TestId: "a", Session: "admin", Kind: "chromium" }, "attach is announced");
        Check.True(sink.Posted[1] is LiveSessionDetachedMessage { TestId: "a", Session: "admin" }, "detach is announced");
        Check.Equal(2, sink.Posted.Count, "disposing twice detaches once");
        Check.Equal(0, registry.Attached.Count, "nothing is left behind");
    }

    [Test("Attaching over a running session ends its stream, not just its old listing")]
    public async Task AttachReplacesRunningStream()
    {
        var (registry, sink) = Connected();
        var oldSource = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", oldSource);
        registry.Watch("a", "", DashboardStreamMode.Thumb);
        await Eventually.Until(() => oldSource.Starts == 1, "the old session's stream started");

        var newSource = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", newSource);

        await Eventually.Until(() => oldSource.Stops == 1, "the old stream is stopped, not left running with nobody watching it");
        Check.True(sink.Posted.OfType<StreamEndedMessage>().Single() is { Reason: "session ended" }, "the dashboard is told why");
        Check.Equal(0, newSource.Starts, "replacing the attachment does not itself start watching the new one");
    }

    [Test("A thumbnail watch starts the source small and slow")]
    public async Task ThumbWatchStartsSource()
    {
        var (registry, sink) = Connected();
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", source);

        registry.Handle(new WatchMessage { TestId = "a", Session = "", Mode = DashboardStreamMode.Thumb });

        await Eventually.Until(() => source.Starts == 1, "the source was started");
        Check.Equal(new PreceptFrameRequest(320, 40, 1), source.Request!, "the spec's thumbnail mode");
        Check.True(sink.Posted.OfType<StreamStartedMessage>().Single() is { TestId: "a", Mode: "thumb", StreamId: > 0 }, "the stream is announced");
    }

    [Test("A full watch on Chromium asks for 1280 pixels at fifteen frames a second")]
    public async Task FullWatchRequest()
    {
        var (registry, _) = Connected();
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", source);

        registry.Watch("a", "", DashboardStreamMode.Full);

        await Eventually.Until(() => source.Starts == 1, "started");
        Check.Equal(new PreceptFrameRequest(1280, 70, 15), source.Request!, "the spec's full mode");
    }

    [Test("Thumbnails are not asked of engines that cannot screencast")]
    public void NoThumbForFirefox()
    {
        var (registry, sink) = Connected();
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "firefox", source);

        registry.Watch("a", "", DashboardStreamMode.Thumb);

        Check.Equal(0, source.Starts, "firefox has no cheap way to make a thumbnail");
        Check.False(sink.Posted.OfType<StreamStartedMessage>().Any(), "and no stream is announced");
    }

    [Test("Watching an unknown session, or in an unknown mode, is ignored")]
    public void UnknownWatchIgnored()
    {
        var (registry, sink) = Connected();
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", source);

        registry.Watch("b", "", DashboardStreamMode.Full);
        registry.Watch("a", "", "cinema");

        Check.Equal(0, source.Starts, "nothing started");
        Check.Equal(1, sink.Posted.Count, "only the attach was said");
    }

    [Test("Watching again in the same mode keeps the stream; a new mode restarts it")]
    public async Task ModeChangeRestarts()
    {
        var (registry, sink) = Connected();
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", source);

        registry.Watch("a", "", DashboardStreamMode.Thumb);
        registry.Watch("a", "", DashboardStreamMode.Thumb);
        await Eventually.Until(() => source.Starts == 1, "started once");

        registry.Watch("a", "", DashboardStreamMode.Full);

        await Eventually.Until(() => source.Starts == 2 && source.Stops == 1, "stopped, then started in the new mode");
        var started = sink.Posted.OfType<StreamStartedMessage>().ToArray();
        Check.Equal(2, started.Length, "two streams");
        Check.True(started[1].StreamId != started[0].StreamId, "each with its own id");
        Check.True(sink.Posted.OfType<StreamEndedMessage>().Single() is { Reason: "mode changed" }, "the first one ended with a reason");
    }

    [Test("A mode change waits for the old stream's stop before starting the new one")]
    public async Task ModeChangeWaitsForOldStopBeforeNewStart()
    {
        var (registry, _) = Connected();
        var source = new FakeFrameSource { StopGate = new TaskCompletionSource() };
        registry.Attach(Context("a"), "", "chromium", source);
        registry.Watch("a", "", DashboardStreamMode.Thumb);
        await Eventually.Until(() => source.Starts == 1, "the thumbnail stream started");

        registry.Watch("a", "", DashboardStreamMode.Full);

        await Eventually.Until(() => source.Stops == 1, "the old stream's stop began");
        await Task.Delay(20);
        Check.Equal(1, source.Starts, "the new stream must not start while the old one's stop is still blocked");

        source.StopGate.SetResult();

        await Eventually.Until(() => source.Starts == 2, "the new stream starts once the old one has actually stopped");
        Check.Equal(new PreceptFrameRequest(1280, 70, 15), source.Request!, "with the new mode's request");
    }

    [Test("A watch after an unwatch waits for the old stream's stop before starting")]
    public async Task WatchAfterUnwatchWaitsForOldStop()
    {
        var (registry, _) = Connected();
        var source = new FakeFrameSource { StopGate = new TaskCompletionSource() };
        registry.Attach(Context("a"), "", "chromium", source);
        registry.Watch("a", "", DashboardStreamMode.Thumb);
        await Eventually.Until(() => source.Starts == 1, "the first stream started");

        registry.Unwatch("a", "");
        registry.Watch("a", "", DashboardStreamMode.Thumb);

        await WaitsForReleasedStop(source);
    }

    [Test("A watch after unwatching everything waits for the old stream's stop before starting")]
    public async Task WatchAfterUnwatchAllWaitsForOldStop()
    {
        var (registry, _) = Connected();
        var source = new FakeFrameSource { StopGate = new TaskCompletionSource() };
        registry.Attach(Context("a"), "", "chromium", source);
        registry.Watch("a", "", DashboardStreamMode.Thumb);
        await Eventually.Until(() => source.Starts == 1, "the first stream started");

        registry.UnwatchAll();
        registry.Watch("a", "", DashboardStreamMode.Thumb);

        await WaitsForReleasedStop(source);
    }

    [Test("A watch after the dashboard reconnects waits for the old stream's stop before starting")]
    public async Task WatchAfterReconnectWaitsForOldStop()
    {
        var (registry, sink) = Connected();
        var source = new FakeFrameSource { StopGate = new TaskCompletionSource() };
        registry.Attach(Context("a"), "", "chromium", source);
        registry.Watch("a", "", DashboardStreamMode.Thumb);
        await Eventually.Until(() => source.Starts == 1, "the first stream started");

        registry.Connect(null);
        registry.Connect(sink);
        registry.Watch("a", "", DashboardStreamMode.Thumb);

        await WaitsForReleasedStop(source);
    }

    private static async Task WaitsForReleasedStop(FakeFrameSource source)
    {
        await Eventually.Until(() => source.Stops == 1, "the old stream's stop began");
        await Task.Delay(20);
        Check.Equal(1, source.Starts, "the new stream must not start while the old one's stop is still blocked");

        source.StopGate!.SetResult();

        await Eventually.Until(() => source.Starts == 2, "the new stream starts once the old one has actually stopped");
    }

    [Test("Unwatching stops the source and drops its unsent frame")]
    public async Task UnwatchStops()
    {
        var (registry, sink) = Connected();
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", source);
        registry.Watch("a", "", DashboardStreamMode.Full);
        await Eventually.Until(() => source.Starts == 1, "started");
        var id = sink.Posted.OfType<StreamStartedMessage>().Single().StreamId;

        registry.Handle(new UnwatchMessage { TestId = "a", Session = "" });

        await Eventually.Until(() => source.Stops == 1, "stopped");
        Check.True(source.Token.IsCancellationRequested, "a start still in progress is told to give up");
        Check.Equal(id, sink.Dropped.Single(), "the slot is emptied");
        Check.True(sink.Posted.OfType<StreamEndedMessage>().Single() is { Reason: "unwatched" }, "the page is told why");
    }

    [Test("Unwatching everything stops every stream")]
    public async Task UnwatchAllStops()
    {
        var (registry, _) = Connected();
        var one = new FakeFrameSource();
        var two = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", one);
        registry.Attach(Context("b"), "", "chromium", two);
        registry.Watch("a", "", DashboardStreamMode.Thumb);
        registry.Watch("b", "", DashboardStreamMode.Thumb);
        await Eventually.Until(() => one.Starts == 1 && two.Starts == 1, "both started");

        registry.Handle(new UnwatchMessage { All = true });

        await Eventually.Until(() => one.Stops == 1 && two.Stops == 1, "both stopped");
    }

    [Test("A session closed while watched ends its stream")]
    public async Task DetachEndsStream()
    {
        var (registry, sink) = Connected();
        var source = new FakeFrameSource();
        var handle = registry.Attach(Context("a"), "", "chromium", source);
        registry.Watch("a", "", DashboardStreamMode.Full);
        await Eventually.Until(() => source.Starts == 1, "started");

        handle.Dispose();

        await Eventually.Until(() => source.Stops == 1, "stopped without the test waiting on it");
        Check.True(sink.Posted.OfType<StreamEndedMessage>().Single() is { Reason: "session ended" }, "the page can say the session ended");
    }

    [Test("A test that ends takes its sessions and streams with it")]
    public async Task EndTestCleansUp()
    {
        var (registry, sink) = Connected();
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", source);
        registry.Attach(Context("b"), "", "chromium", new FakeFrameSource());
        registry.Watch("a", "", DashboardStreamMode.Thumb);
        await Eventually.Until(() => source.Starts == 1, "started");

        registry.EndTest("a");

        await Eventually.Until(() => source.Stops == 1, "stopped");
        Check.Equal("b", registry.Attached.Single().TestId, "only the other test's session is left");
        Check.True(sink.Posted.OfType<LiveSessionDetachedMessage>().Single() is { TestId: "a" }, "the page is told it went");
    }

    [Test("A lost dashboard stops every source")]
    public async Task DisconnectStops()
    {
        var (registry, _) = Connected();
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", source);
        registry.Watch("a", "", DashboardStreamMode.Thumb);
        await Eventually.Until(() => source.Starts == 1, "started");

        registry.Connect(null);

        await Eventually.Until(() => source.Stops == 1, "nobody can be watching any more");
        registry.Watch("a", "", DashboardStreamMode.Thumb);
        Check.Equal(1, source.Starts, "a watch with no dashboard does nothing");
    }

    [Test("A frame is acknowledged only after it was sent and the interval passed")]
    public async Task FramePacing()
    {
        var interval = new TaskCompletionSource();
        TimeSpan asked = default;
        var (registry, sink) = Connected((delay, _) => { asked = delay; return interval.Task; });
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", source);
        registry.Watch("a", "", DashboardStreamMode.Thumb);
        await Eventually.Until(() => source.OnFrame is not null, "started");
        sink.Sent = new TaskCompletionSource();

        var delivered = source.OnFrame!(FakeFrameSource.Frame()).AsTask();

        Check.Equal(TimeSpan.FromSeconds(1), asked, "one frame a second for a thumbnail");
        Check.False(delivered.IsCompleted, "waits for the send");
        sink.Sent.SetResult();
        await Task.Delay(20);
        Check.False(delivered.IsCompleted, "and still for the interval");
        interval.SetResult();
        await delivered.WaitAsync(TimeSpan.FromSeconds(5));

        var (stream, frame) = sink.Frames.Single();
        Check.True(DashboardFrameHeader.TryRead(frame, out var header), "the frame carries a header");
        Check.Equal(stream, header.StreamId, "for its stream");
        Check.Equal(1u, header.Sequence, "numbered from one");
        Check.Equal((ushort)320, header.Width, "with its size");
    }

    [Test("Frames after a stream stopped are not sent")]
    public async Task FramesAfterStopIgnored()
    {
        var (registry, sink) = Connected();
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", source);
        registry.Watch("a", "", DashboardStreamMode.Thumb);
        await Eventually.Until(() => source.OnFrame is not null, "started");

        registry.Unwatch("a", "");
        await source.OnFrame!(FakeFrameSource.Frame());

        Check.Equal(0, sink.Frames.Count, "a late frame from a stopped source goes nowhere");
    }

    [Test("A source that fails ends its stream, is reported once, and nothing else")]
    public async Task SourceFailureContained()
    {
        var (registry, sink) = Connected();
        var one = new FakeFrameSource { FailStart = new InvalidOperationException("CDP said no") };
        var two = new FakeFrameSource { FailStart = new InvalidOperationException("CDP said no again") };
        registry.Attach(Context("a"), "", "chromium", one);
        registry.Attach(Context("b"), "", "chromium", two);

        registry.Watch("a", "", DashboardStreamMode.Thumb);
        registry.Watch("b", "", DashboardStreamMode.Thumb);

        await Eventually.Until(() => sink.Posted.OfType<StreamEndedMessage>().Count() == 2, "both streams ended");
        Check.True(sink.Posted.OfType<StreamEndedMessage>().All(m => m.Reason.StartsWith("error: ", StringComparison.Ordinal)), "with the error as the reason");
        await Eventually.Until(() => sink.Warnings.Count == 1, "the run's output gets one line, not one per stream");
        await Task.Delay(20);
        Check.Equal(1, sink.Warnings.Count, "and stays at exactly one");
    }

    [Test("A stop that arrives while the source is still starting waits for the start to finish first")]
    public async Task StopDuringStartWaitsForTheStartToFinish()
    {
        var (registry, _) = Connected();
        var source = new FakeFrameSource { StartGate = new TaskCompletionSource() };
        registry.Attach(Context("a"), "", "chromium", source);
        registry.Watch("a", "", DashboardStreamMode.Thumb);
        await Eventually.Until(() => source.Starts == 1, "the start began");

        registry.Unwatch("a", "");
        await Task.Delay(20);
        Check.Equal(0, source.Stops, "the stop waits for the in-flight start rather than racing it");

        source.StartGate.SetResult();

        await Eventually.Until(() => source.Stops == 1, "the stop follows once the start has actually finished");
    }

    [Test("A start that fails after its stream was stopped is not reported as a failure")]
    public async Task StartFailingAfterStopIsQuiet()
    {
        var (registry, sink) = Connected();
        var source = new FakeFrameSource
        {
            StartGate = new TaskCompletionSource(),
            FailStart = new InvalidOperationException("Target page, context or browser has been closed"),
        };
        registry.Attach(Context("a"), "", "chromium", source);
        registry.Watch("a", "", DashboardStreamMode.Thumb);
        await Eventually.Until(() => source.Starts == 1, "the start began");

        registry.Unwatch("a", "");
        source.StartGate.SetResult();

        // The stop waits for the start's run to finish, catch included, so once it has happened the
        // failed start has been fully handled.
        await Eventually.Until(() => source.Stops == 1, "the stop followed the failed start");
        Check.Equal(0, sink.Warnings.Count, "a stream already stopped has nothing to warn about");
        Check.Equal("unwatched", string.Join(",", sink.Posted.OfType<StreamEndedMessage>().Select(m => m.Reason)), "ended once, for the reason it was stopped");
    }

    // A stress test, not a proof: it is probabilistic, so it can pass against code that does not hold
    // the invariant, if this run never happens to hit the exact interleaving. It is worth keeping
    // because it exercises the real Watch/Detach/Announce path under real concurrency across many
    // rounds, which the deterministic ordering guarantee (checked by the Stream.Announce lock's own
    // logic, and by construction rather than by chance) does not.
    [Test("Stress: a watch racing a detach never announces a start after its end, across many rounds")]
    public async Task WatchDetachRaceStress()
    {
        for (var round = 0; round < 500; round++)
        {
            var (registry, sink) = Connected();
            var source = new FakeFrameSource();
            var handle = registry.Attach(Context("a"), "", "chromium", source);

            var watch = Task.Run(() => registry.Watch("a", "", DashboardStreamMode.Thumb));
            var detach = Task.Run(() => handle.Dispose());
            await Task.WhenAll(watch, detach);

            // Whatever order the two ran in, a StreamStarted must never be missing when a
            // StreamEnded exists for it, and never arrive after it.
            var posted = sink.Posted;
            var startedIndex = IndexOf<StreamStartedMessage>(posted);
            var endedIndex = IndexOf<StreamEndedMessage>(posted);

            Check.True((startedIndex < 0) == (endedIndex < 0), $"round {round}: a start and an end are announced together, or not at all");
            if (startedIndex >= 0)
            {
                Check.True(startedIndex < endedIndex, $"round {round}: the start is always announced before the end");
            }
        }
    }

    private static int IndexOf<T>(IReadOnlyList<DashboardMessage> messages)
    {
        for (var i = 0; i < messages.Count; i++)
        {
            if (messages[i] is T)
            {
                return i;
            }
        }

        return -1;
    }
}

using Precept.Dashboard;

namespace Precept.TestPlatform.Dashboard;

/// <summary>
/// The runner's <see cref="IPreceptLiveView"/>. It remembers what is attached, tells a connected
/// dashboard, and starts a source only while the dashboard is watching it.
/// </summary>
/// <remarks>
/// Its lock is never held while calling out — not into the sink, which takes the feed's gate, and not
/// into a source. The feed takes its gate and then this lock (in <see cref="Connect"/> and
/// <see cref="Attached"/>), so calling the sink with this lock held could deadlock.
///
/// A <see cref="Stream"/> also carries its own lock (<see cref="Stream.Announce"/>), taken only in
/// <see cref="Watch"/>, to say a stream started, and in <see cref="End"/>, to say it ended. Whichever
/// of the two runs first, for a given stream, decides — atomically — whether the stream is ever
/// spoken of at all: a stop that beats the announcement leaves both silent. Lock order there is the
/// stream lock, then the feed's gate (through the sink), the reverse of this type's own lock against
/// the feed's. <see cref="Halt"/> and <see cref="Connect"/> never take a stream's lock, so neither
/// order is ever inverted.
/// </remarks>
internal sealed class LiveViewRegistry : IPreceptLiveView
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(string TestId, string Name), Attachment> _attached = [];
    private readonly Dictionary<(string TestId, string Name), Stream> _streams = [];
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    private ILiveViewSink? _sink;
    private uint _nextStreamId;
    private int _warned;

    public LiveViewRegistry()
        : this(Task.Delay)
    {
    }

    internal LiveViewRegistry(Func<TimeSpan, CancellationToken, Task> delay) => _delay = delay;

    public IDisposable Attach(PreceptTestContext test, string name, string kind, IPreceptFrameSource source)
    {
        ArgumentNullException.ThrowIfNull(test);
        ArgumentNullException.ThrowIfNull(source);

        var attachment = new Attachment(this, test.TestId, name ?? "", kind ?? "", source);
        ILiveViewSink? sink;
        Stream? replaced = null;

        lock (_gate)
        {
            var key = (attachment.TestId, attachment.Name);

            // A second Attach on the same key (a module that re-creates its browser session under the
            // same name without disposing the old one first) must not leave the old session's stream
            // running with nobody left to stop it.
            if (_attached.TryGetValue(key, out var previous) && previous != attachment &&
                _streams.TryGetValue(key, out var stream) && stream.Attachment == previous)
            {
                _streams.Remove(key);
                replaced = stream;
            }

            _attached[key] = attachment;
            sink = _sink;
        }

        if (replaced is not null)
        {
            End(replaced, "session ended");
        }

        sink?.Post(new LiveSessionAttachedMessage { TestId = attachment.TestId, Session = attachment.Name, Kind = attachment.Kind });
        return attachment;
    }

    internal IReadOnlyList<DashboardLiveSession> Attached
    {
        get
        {
            lock (_gate)
            {
                return [.. _attached.Values.Select(a => new DashboardLiveSession { TestId = a.TestId, Session = a.Name, Kind = a.Kind })];
            }
        }
    }

    /// <summary>
    /// Where to announce attachments and send frames from now on; <see langword="null"/> when the
    /// dashboard went away, which stops every stream — nobody is left to watch them.
    /// </summary>
    internal void Connect(ILiveViewSink? sink)
    {
        List<Stream> stopped;
        lock (_gate)
        {
            _sink = sink;
            stopped = [.. _streams.Values];
            _streams.Clear();
        }

        foreach (var stream in stopped)
        {
            Halt(stream);
        }
    }

    /// <summary>A command from the dashboard. Unknown ones are ignored, as the protocol says.</summary>
    internal void Handle(DashboardMessage command)
    {
        switch (command)
        {
            case WatchMessage watch:
                Watch(watch.TestId, watch.Session, watch.Mode);
                break;
            case UnwatchMessage { All: true }:
                UnwatchAll();
                break;
            case UnwatchMessage unwatch:
                Unwatch(unwatch.TestId, unwatch.Session);
                break;
        }
    }

    internal void Watch(string testId, string session, string mode)
    {
        Stream? started = null;
        Stream? replaced = null;
        ILiveViewSink? sink;

        lock (_gate)
        {
            sink = _sink;
            var key = (testId ?? "", session ?? "");
            if (sink is null || !_attached.TryGetValue(key, out var attachment) || LiveViewModes.RequestFor(mode, attachment.Kind) is not { } request)
            {
                return;
            }

            if (_streams.TryGetValue(key, out var current))
            {
                if (current.Mode == mode)
                {
                    return;
                }

                replaced = current;
            }

            // The attachment, not _streams, is what remembers the last stream's stop: Unwatch,
            // UnwatchAll and a reconnect take the old stream out of _streams while its stop is still
            // running in the background, and a watch that follows (a page reload sends unwatch then
            // watch) must wait for that stop as much as a mode change does. See RunAsync.
            started = new Stream(++_nextStreamId, attachment, mode, request, sink, attachment.LastStop);
            attachment.LastStop = started.SourceStopped.Task;
            _streams[key] = started;
        }

        if (replaced is not null)
        {
            End(replaced, "mode changed");
        }

        // A concurrent stop (Detach, EndTest, Connect(null)) may already have marked the stream
        // stopped between the two lock sections above and here. The stream's own lock is what decides,
        // atomically with End's, whether it is ever spoken of: losing the race means neither a start
        // nor an end is ever announced for it, and the source is never started.
        lock (started.Announce)
        {
            if (started.IsStopped)
            {
                return;
            }

            started.Sink.Post(new StreamStartedMessage { StreamId = started.Id, TestId = started.Attachment.TestId, Session = started.Attachment.Name, Mode = mode });
            started.Announced = true;
            started.Run = RunAsync(started);
        }
    }

    internal void Unwatch(string testId, string session)
    {
        Stream? stream;
        lock (_gate)
        {
            _streams.Remove((testId ?? "", session ?? ""), out stream);
        }

        if (stream is not null)
        {
            End(stream, "unwatched");
        }
    }

    internal void UnwatchAll()
    {
        List<Stream> streams;
        lock (_gate)
        {
            streams = [.. _streams.Values];
            _streams.Clear();
        }

        foreach (var stream in streams)
        {
            End(stream, "unwatched");
        }
    }

    /// <summary>
    /// Called when an attempt ends. A module disposes its attachment itself; this catches one that did
    /// not, so a finished test's page is never left streaming or listed as live.
    /// </summary>
    internal void EndTest(string testId)
    {
        List<Attachment> detached;
        List<Stream> ended = [];
        ILiveViewSink? sink;

        lock (_gate)
        {
            sink = _sink;
            detached = [.. _attached.Values.Where(a => a.TestId == testId)];
            foreach (var attachment in detached)
            {
                _attached.Remove((attachment.TestId, attachment.Name));
                if (_streams.Remove((attachment.TestId, attachment.Name), out var stream))
                {
                    ended.Add(stream);
                }
            }
        }

        foreach (var stream in ended)
        {
            End(stream, "test ended");
        }

        foreach (var attachment in detached)
        {
            sink?.Post(new LiveSessionDetachedMessage { TestId = attachment.TestId, Session = attachment.Name });
        }
    }

    private void Detach(Attachment attachment)
    {
        var key = (attachment.TestId, attachment.Name);
        Stream? stream = null;
        ILiveViewSink? sink;

        lock (_gate)
        {
            sink = _sink;
            if (!_attached.TryGetValue(key, out var current) || current != attachment)
            {
                return;
            }

            _attached.Remove(key);
            if (_streams.TryGetValue(key, out var watched) && watched.Attachment == attachment)
            {
                _streams.Remove(key);
                stream = watched;
            }
        }

        if (stream is not null)
        {
            End(stream, "session ended");
        }

        sink?.Post(new LiveSessionDetachedMessage { TestId = attachment.TestId, Session = attachment.Name });
    }

    /// <summary>Stops a stream, and tells the dashboard about it only if the dashboard ever heard it started.</summary>
    private static void End(Stream stream, string reason)
    {
        Halt(stream);

        lock (stream.Announce)
        {
            if (stream.Announced)
            {
                stream.Sink.Post(new StreamEndedMessage { StreamId = stream.Id, TestId = stream.Attachment.TestId, Session = stream.Attachment.Name, Reason = reason });
            }
        }
    }

    /// <summary>
    /// Stops a stream without a word: cancels its start, empties its slot, and stops the source in the
    /// background. Never awaited by the caller — a test disposing its session must not wait on CDP.
    /// Never takes <see cref="Stream.Announce"/>, so it is always free to run while <see cref="Watch"/>
    /// or <see cref="End"/> holds it.
    /// </summary>
    private static void Halt(Stream stream)
    {
        if (!stream.TryStop())
        {
            // The call that won TryStop owns the stop, and its StopSourceAsync completes
            // SourceStopped. Completing it here would release a successor before that stop ended.
            return;
        }

        stream.Sink.DropFrames(stream.Id);
        _ = StopSourceAsync(stream);
    }

    /// <summary>
    /// Waits for a start already in flight to finish before stopping it — a start and a stop running
    /// at once is how a screencast outlives every watcher. <see cref="RunAsync"/> never throws, so this
    /// waits on it rather than racing it, and a stream halted before it ever started (its run stayed
    /// <see cref="Task.CompletedTask"/>) still gets a StopAsync, since a source may need to release
    /// whatever it set up before StartAsync gave up on starting.
    /// </summary>
    private static async Task StopSourceAsync(Stream stream)
    {
        try
        {
            // Yields unconditionally, before touching anything: Halt runs on whatever thread called
            // it, which for Connect is the feed's own thread with its gate still held, so this must
            // give that thread back before doing any real work. The same yield is why reading Run
            // under the stream's own lock is enough to see it: Watch assigns Run inside the very
            // Announce section that sets Announced, so an announced stream's Run is never unassigned
            // by the time anything past this point can observe it.
            await Task.Yield();

            Task run;
            lock (stream.Announce)
            {
                run = stream.Run;
            }

            await run.ConfigureAwait(false);

            // A stream halted before it ever ran never waited for its predecessor, and its successor
            // waits on this stream's SourceStopped alone. Waiting here keeps that one task meaning
            // "every earlier stop on this attachment has finished", not only this one.
            await stream.WaitForPreviousStop.ConfigureAwait(false);
            await stream.Attachment.Source.StopAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The page is closing or closed; there is nothing left to stop.
        }
        finally
        {
            // Whatever happened above, this stream is done touching its source. A stream replacing
            // it on the same attachment is waiting on exactly this, so it must complete on every
            // path, not only the successful one.
            stream.SourceStopped.TrySetResult(true);
        }
    }

    private async Task RunAsync(Stream stream)
    {
        try
        {
            await Task.Yield();

            // A stream must not race the stop of the stream before it on the same attachment,
            // whether that one was replaced, unwatched or dropped by a reconnect: losing the race
            // left StartAsync a no-op against a source that was still started, and the old stream's
            // later StopAsync then tore the only screencast down under the new stream, which never
            // got a frame. Already complete for an attachment's first stream.
            await stream.WaitForPreviousStop.ConfigureAwait(false);

            // Lost the race with a stop that arrived before this resumed — either the wait above, or
            // a stop of this stream itself while it waited: starting now would be a screencast
            // nobody asked for and nobody would ever stop.
            if (stream.Stopping.IsCancellationRequested)
            {
                return;
            }

            await stream.Attachment.Source.StartAsync(stream.Request, frame => OnFrameAsync(stream, frame), stream.Stopping).ConfigureAwait(false);
        }
        catch (Exception) when (stream.Stopping.IsCancellationRequested)
        {
            // Not only a cancellation: a session disposed while StartAsync is still in its CDP calls
            // makes Playwright throw whatever the closed target gives it. The stream was already
            // stopped and ended by whoever stopped it, so that is not a failure worth a warning.
        }
        catch (Exception ex)
        {
            bool current;
            lock (_gate)
            {
                var key = (stream.Attachment.TestId, stream.Attachment.Name);
                current = _streams.TryGetValue(key, out var s) && s == stream && _streams.Remove(key);
            }

            if (current)
            {
                End(stream, $"error: {ex.Message}");
            }

            if (Interlocked.Exchange(ref _warned, 1) == 0)
            {
                stream.Sink.Warn($"[Precept] A live view for the dashboard failed and was stopped: {ex.Message}");
            }
        }
    }

    private async ValueTask OnFrameAsync(Stream stream, PreceptFrame frame)
    {
        if (stream.Stopping.IsCancellationRequested)
        {
            return;
        }

        var header = new DashboardFrameHeader(
            stream.Id,
            stream.NextSequence(),
            (ushort)Math.Clamp(frame.Width, 0, ushort.MaxValue),
            (ushort)Math.Clamp(frame.Height, 0, ushort.MaxValue),
            frame.Timestamp.ToUnixTimeMilliseconds());

        try
        {
            await Task.WhenAll(
                stream.Sink.OfferFrame(stream.Id, DashboardFrameHeader.Encode(header, frame.Jpeg.Span)),
                _delay(stream.Interval, stream.Stopping)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopped while pacing; the source learns it from StopAsync, not from here.
        }
    }

    private sealed class Attachment(LiveViewRegistry registry, string testId, string name, string kind, IPreceptFrameSource source) : IDisposable
    {
        public string TestId { get; } = testId;

        public string Name { get; } = name;

        public string Kind { get; } = kind;

        public IPreceptFrameSource Source { get; } = source;

        /// <summary>
        /// The <see cref="Stream.SourceStopped"/> task of the most recent stream created for this
        /// attachment; read and written only under the registry's lock. The next stream awaits it
        /// before starting the source.
        /// </summary>
        public Task LastStop { get; set; } = Task.CompletedTask;

        public void Dispose() => registry.Detach(this);
    }

    private sealed class Stream(uint id, Attachment attachment, string mode, PreceptFrameRequest request, ILiveViewSink sink, Task waitForPreviousStop)
    {
        private readonly CancellationTokenSource _stop = new();
        private int _stopped;
        private uint _sequence;

        public uint Id { get; } = id;

        public Attachment Attachment { get; } = attachment;

        public string Mode { get; } = mode;

        public PreceptFrameRequest Request { get; } = request;

        public ILiveViewSink Sink { get; } = sink;

        public TimeSpan Interval { get; } = TimeSpan.FromSeconds(1 / Math.Max(0.1, request.MaxFramesPerSecond));

        public CancellationToken Stopping => _stop.Token;

        /// <summary>
        /// The <see cref="SourceStopped"/> task of the previous stream on the same attachment, whether
        /// or not that stream is still current — already complete for an attachment's first stream.
        /// <see cref="RunAsync"/> awaits this before it ever calls <see cref="IPreceptFrameSource.StartAsync"/>.
        /// </summary>
        public Task WaitForPreviousStop { get; } = waitForPreviousStop;

        /// <summary>
        /// Completed once this stream is done touching its source, when
        /// <see cref="LiveViewRegistry.StopSourceAsync"/> finishes for it, on every path. The next
        /// stream on the same attachment awaits it.
        /// </summary>
        public TaskCompletionSource<bool> SourceStopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Guards <see cref="Announced"/> and the decision to run at all: see the type remarks on
        /// <see cref="LiveViewRegistry"/> for the lock order this holds to.
        /// </summary>
        public Lock Announce { get; } = new();

        /// <summary>Set under <see cref="Announce"/>, once, the moment a StreamStarted was actually sent.</summary>
        public bool Announced { get; set; }

        /// <summary>
        /// The task <see cref="LiveViewRegistry.RunAsync"/> returned; it never faults. Left as
        /// <see cref="Task.CompletedTask"/> if the stream was stopped before it ever ran.
        /// </summary>
        public Task Run { get; set; } = Task.CompletedTask;

        public bool IsStopped => Volatile.Read(ref _stopped) != 0;

        public uint NextSequence() => Interlocked.Increment(ref _sequence);

        public bool TryStop()
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0)
            {
                return false;
            }

            _stop.Cancel();
            return true;
        }
    }
}

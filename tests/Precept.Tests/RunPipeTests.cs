namespace Precept.Tests;

[TestSuite("Run pipe")]
[TestCategory("unit")]
public class RunPipeTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    private static RunPipe Open() =>
        RunPipe.TryOpen(out var error) ?? throw new PreceptAssertionException($"the pipe could not be opened: {error}");

    private static async Task<NamedPipeClientStream> ConnectAsync(RunPipe pipe)
    {
        var client = new NamedPipeClientStream(".", pipe.Name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(Soon, None);
        return client;
    }

    private static async Task<IDashboardTransport> TakeAsync(RunPipe pipe)
    {
        await pipe.Waiting.WaitAsync(Soon);
        return pipe.TryTake() ?? throw new PreceptAssertionException("a connected client was not handed over");
    }

    [Test("A pipe's name is short enough to be a socket path on macOS")]
    public async Task TheNameIsShort()
    {
        await using var pipe = Open();

        Check.True(pipe.Name.StartsWith("precept-", StringComparison.Ordinal), "named for what it is");
        Check.Equal(24, pipe.Name.Length, "and sixteen characters of randomness, not a whole run id");
        Check.True(Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + pipe.Name).Length <= 104, "which leaves the socket's path within what the system allows");
    }

    [Test("With nobody connected there is nothing to take")]
    public async Task NothingWaitingIsNothingTaken()
    {
        await using var pipe = Open();

        Check.False(pipe.Waiting.IsCompleted, "nobody is waiting");
        Check.True(pipe.TryTake() is null, "so there is nothing to hand over");
    }

    [Test("A client that connects is handed over once, and messages go both ways")]
    public async Task AClientIsHandedOverOnce()
    {
        await using var pipe = Open();
        await using var client = await ConnectAsync(pipe);

        await using var transport = await TakeAsync(pipe);
        Check.True(pipe.TryTake() is null, "one client is one hand-over");

        await transport.SendAsync(new HelloMessage { RunId = "run", Protocol = DashboardProtocol.Version }, None);
        var hello = await PipeFrames.ReadAsync(client, DashboardProtocol.MaxMessageBytes, None);
        Check.True(hello is { IsText: true }, "a message is a text frame");
        Check.True(DashboardProtocol.Deserialize(hello!.Value.Bytes) is HelloMessage { RunId: "run" }, "and the client reads what the run said");

        await PipeFrames.WriteAsync(client, true, DashboardProtocol.Serialize(new WelcomeMessage { Protocol = DashboardProtocol.Version }), None);
        Check.True(await transport.ReceiveAsync(None) is WelcomeMessage, "and the run reads the answer");
    }

    [Test("A browser frame goes out as binary")]
    public async Task AFrameIsBinary()
    {
        await using var pipe = Open();
        await using var client = await ConnectAsync(pipe);
        await using var transport = await TakeAsync(pipe);
        byte[] frame = [1, 2, 3, 0x0A, 5];

        await transport.SendFrameAsync(frame, None);
        var read = await PipeFrames.ReadAsync(client, DashboardProtocol.MaxMessageBytes, None);

        Check.True(read is { IsText: false }, "not a message");
        Check.Equal(Convert.ToHexString(frame), Convert.ToHexString(read!.Value.Bytes), "and unchanged");
    }

    [Test("Something on the pipe that is not a message reads as a message this side does not know")]
    public async Task ABinaryFrameFromTheDashboardIsIgnored()
    {
        await using var pipe = Open();
        await using var client = await ConnectAsync(pipe);
        await using var transport = await TakeAsync(pipe);

        await PipeFrames.WriteAsync(client, false, new byte[] { 1 }, None);
        await PipeFrames.WriteAsync(client, true, "{ not json"u8.ToArray(), None);

        Check.Equal(typeof(DashboardMessage), (await transport.ReceiveAsync(None))!.GetType(), "an unexpected binary frame is not the end of the conversation");
        Check.Equal(typeof(DashboardMessage), (await transport.ReceiveAsync(None))!.GetType(), "and neither is text that does not parse");
    }

    [Test("The dashboard closing its end reads as the end of the conversation")]
    public async Task ThePeerClosingIsTheEnd()
    {
        await using var pipe = Open();
        var client = await ConnectAsync(pipe);
        await using var transport = await TakeAsync(pipe);

        await client.DisposeAsync();

        Check.True(await transport.ReceiveAsync(None).WaitAsync(Soon) is null, "nothing more is coming");
    }

    [Test("What the run sent before it closed its end still arrives")]
    public async Task WhatWasSentBeforeClosingStillArrives()
    {
        await using var pipe = Open();
        await using var client = await ConnectAsync(pipe);
        var transport = await TakeAsync(pipe);

        await transport.SendAsync(new RunFinishedMessage { Passed = 3 }, None);
        await transport.CloseAsync(None);

        var last = await PipeFrames.ReadAsync(client, DashboardProtocol.MaxMessageBytes, None).WaitAsync(Soon);
        Check.True(last is not null && DashboardProtocol.Deserialize(last.Value.Bytes) is RunFinishedMessage { Passed: 3 }, "the run's end is not lost to its own close");
        Check.True(await PipeFrames.ReadAsync(client, DashboardProtocol.MaxMessageBytes, None).WaitAsync(Soon) is null, "and then the stream ends");
    }

    [Test("The run closing its end is the end even while another process holds a copy of the socket")]
    public async Task TheRunClosesForEveryHolder()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var name = "precept-" + Guid.NewGuid().ToString("N")[..16];
        await using var server = new NamedPipeServerStream(
            name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await Task.WhenAll(server.WaitForConnectionAsync(None), client.ConnectAsync(Soon, None));
        using var inherited = Inherited(server);
        var transport = new PipeTransport(server);

        await transport.SendAsync(new RunFinishedMessage { Passed = 3 }, None);
        await transport.CloseAsync(None);

        var last = await PipeFrames.ReadAsync(client, DashboardProtocol.MaxMessageBytes, None).WaitAsync(Soon);
        Check.True(last is not null && DashboardProtocol.Deserialize(last.Value.Bytes) is RunFinishedMessage { Passed: 3 }, "what was sent before the close still arrives");
        Check.True(await PipeFrames.ReadAsync(client, DashboardProtocol.MaxMessageBytes, None).WaitAsync(Soon) is null, "and the end does not wait for the other holder");
    }

    [Test("The dashboard closing its end is the end even while another process holds a copy of the socket")]
    public async Task TheDashboardClosesForEveryHolder()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await using var pipe = Open();
        var channel = await PipeRunChannel.ConnectAsync(pipe.Name, Soon, None) ?? throw new PreceptAssertionException("the dashboard could not connect");
        await using var transport = await TakeAsync(pipe);
        using var inherited = Inherited(PipeOf(channel));

        await channel.CloseAsync();

        Check.True(await transport.ReceiveAsync(None).WaitAsync(Soon) is null, "the end does not wait for the other holder");
    }

    [Test("After one dashboard leaves, another can connect")]
    public async Task ASecondDashboardCanConnect()
    {
        await using var pipe = Open();
        var first = await ConnectAsync(pipe);
        var firstTransport = await TakeAsync(pipe);
        await first.DisposeAsync();
        await firstTransport.DisposeAsync();

        await using var second = await ConnectAsync(pipe);
        await using var secondTransport = await TakeAsync(pipe);

        await secondTransport.SendAsync(new HelloMessage { RunId = "again" }, None);
        var hello = await PipeFrames.ReadAsync(second, DashboardProtocol.MaxMessageBytes, None).WaitAsync(Soon);
        Check.True(hello is not null && DashboardProtocol.Deserialize(hello.Value.Bytes) is HelloMessage { RunId: "again" }, "a dashboard that restarts finds the run still listening");
    }

    [Test("A closed pipe answers nobody and leaves no socket file behind")]
    public async Task AClosedPipeIsGone()
    {
        var pipe = Open();
        var name = pipe.Name;

        await pipe.DisposeAsync();

        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Check.ThrowsAsync<TimeoutException>(() => client.ConnectAsync(TimeSpan.FromMilliseconds(300), None), "nothing is listening any more");
        if (!OperatingSystem.IsWindows())
        {
            Check.False(File.Exists(Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + name)), "a run that ends cleanly clears up after itself");
        }
    }

    [Test("A pipe the system will not make is an answer, not an exception")]
    public void AFolderThatCannotBeWrittenIsAnAnswer()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // On Unix a rooted name is the socket's own path, which is how a test reaches a folder the
        // run cannot write to without moving the whole process's temp folder.
        var folder = Directory.CreateTempSubdirectory("precept-pipe-ro");
        File.SetUnixFileMode(folder.FullName, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var pipe = RunPipe.TryOpen(Path.Combine(folder.FullName, "p"), out var error);

            Check.True(pipe is null, "no pipe where none can be made");
            Check.True(error is { Length: > 0 }, "and the run is told why, so it can say so and carry on");
        }
        finally
        {
            File.SetUnixFileMode(folder.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// A second descriptor for the pipe's socket: what a process started at the wrong moment ends up with
    /// on macOS, where a socket cannot be accepted and closed to children in one step.
    /// </summary>
    private static SafeFileHandle Inherited(PipeStream pipe)
    {
        var copy = Duplicate((int)pipe.SafePipeHandle.DangerousGetHandle());
        Check.True(copy >= 0, "the socket could be duplicated");
        return new SafeFileHandle(copy, ownsHandle: true);
    }

    [DllImport("libc", EntryPoint = "dup")]
    private static extern int Duplicate(int descriptor);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_pipe")]
    private static extern ref NamedPipeClientStream PipeOf(PipeRunChannel channel);
}

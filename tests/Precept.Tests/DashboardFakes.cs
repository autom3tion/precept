using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;

namespace Precept.Tests;

/// <summary>A dashboard connection with no socket: replies are scripted and sends are recorded.</summary>
internal sealed class FakeTransport : IDashboardTransport
{
    private readonly Channel<DashboardMessage?> _incoming = Channel.CreateUnbounded<DashboardMessage?>();
    private readonly ConcurrentQueue<DashboardMessage> _sent = new();
    private TaskCompletionSource _gate = Open();

    public IReadOnlyList<DashboardMessage> Sent => [.. _sent];

    public bool Disposed { get; private set; }

    /// <summary>Every send after this throws, the way a socket to a dashboard that exited does.</summary>
    public bool FailSends { get; set; }

    public void Reply(DashboardMessage? message) => _incoming.Writer.TryWrite(message);

    /// <summary>Every send after this waits, the way a dashboard that stopped reading looks.</summary>
    public void Block() => _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release() => _gate.TrySetResult();

    public async Task SendAsync(DashboardMessage message, CancellationToken cancellationToken)
    {
        await _gate.Task.WaitAsync(cancellationToken);

        if (FailSends)
        {
            throw new IOException("the dashboard went away");
        }

        _sent.Enqueue(message);
    }

    public async Task<DashboardMessage?> ReceiveAsync(CancellationToken cancellationToken) =>
        await _incoming.Reader.ReadAsync(cancellationToken);

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }

    private static TaskCompletionSource Open()
    {
        var gate = new TaskCompletionSource();
        gate.SetResult();
        return gate;
    }
}

internal static class Eventually
{
    /// <summary>Waits up to five seconds for a pump on another thread to catch up.</summary>
    public static async Task Until(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new PreceptAssertionException($"Timed out waiting: {because}");
            }

            await Task.Delay(10);
        }
    }
}

internal static class DashboardTestData
{
    private static readonly IServiceProvider Services = new ServiceCollection().BuildServiceProvider();

    public static PreceptTestStarting Starting(string id) => new()
    {
        TestId = id,
        DisplayName = id,
        ClassName = "Acme.Tests.Checkout",
        SuiteName = "Checkout",
        StartTime = DateTimeOffset.UtcNow,
    };

    public static PreceptTestReport Report(string id, PreceptOutcome outcome, IReadOnlyList<string>? messages = null)
    {
        var now = DateTimeOffset.UtcNow;

        return new PreceptTestReport
        {
            TestId = id,
            DisplayName = id,
            ClassName = "Acme.Tests.Checkout",
            SuiteName = "Checkout",
            MethodName = id,
            Outcome = outcome,
            StartTime = now,
            EndTime = now,
            Duration = TimeSpan.FromMilliseconds(12),
            Messages = messages ?? [],
            Failure = outcome is PreceptOutcome.Failed ? new PreceptAssertionException("expected 2 but got 3") : null,
        };
    }

    public static PreceptTestContext Context(string id, int attempt = 1) =>
        new(id, id, "Acme.Tests.Checkout", id, [], Services, CancellationToken.None) { Attempt = attempt };
}

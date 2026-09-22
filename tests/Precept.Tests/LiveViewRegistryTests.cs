using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;
using static Precept.Tests.DashboardTestData;

namespace Precept.Tests;

[TestSuite("Live view registry")]
[TestCategory("unit")]
public class LiveViewRegistryTests
{
    private sealed class NoFrames : IPreceptFrameSource
    {
        public Task StartAsync(PreceptFrameRequest request, Func<PreceptFrame, ValueTask> onFrame, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync() => Task.CompletedTask;
    }

    [Test("Attaching with nobody watching records the source and says nothing")]
    public void AttachIsQuietWhenUnwatched()
    {
        var registry = new LiveViewRegistry();

        using var handle = registry.Attach(Context("a"), "", "chromium", new NoFrames());

        Check.Equal(1, registry.Attached.Count, "the source is remembered for a dashboard that joins later");
    }

    [Test("A connected dashboard is told when a source comes and goes")]
    public void AttachAndDetachArePublished()
    {
        var registry = new LiveViewRegistry();
        var published = new List<DashboardMessage>();
        registry.Connect(published.Add);

        var handle = registry.Attach(Context("a"), "admin", "chromium", new NoFrames());
        handle.Dispose();
        handle.Dispose();

        Check.True(published[0] is LiveSessionAttachedMessage { TestId: "a", Session: "admin", Kind: "chromium" }, "attach is announced");
        Check.True(published[1] is LiveSessionDetachedMessage { TestId: "a", Session: "admin" }, "detach is announced");
        Check.Equal(2, published.Count, "disposing twice detaches once");
        Check.Equal(0, registry.Attached.Count, "nothing is left behind");
    }
}

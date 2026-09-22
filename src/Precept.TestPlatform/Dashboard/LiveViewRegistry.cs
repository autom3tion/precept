using System.Collections.Concurrent;
using Precept.Dashboard;

namespace Precept.TestPlatform.Dashboard;

/// <summary>
/// The runner's <see cref="IPreceptLiveView"/>. It remembers what is attached and tells a connected
/// dashboard. Starting and stopping sources arrives with the first frame source, in the phase after this one.
/// </summary>
internal sealed class LiveViewRegistry : IPreceptLiveView
{
    private readonly ConcurrentDictionary<(string TestId, string Name), Attachment> _attached = new();
    private volatile Action<DashboardMessage>? _publish;

    public IDisposable Attach(PreceptTestContext test, string name, string kind, IPreceptFrameSource source)
    {
        ArgumentNullException.ThrowIfNull(test);
        ArgumentNullException.ThrowIfNull(source);

        var attachment = new Attachment(this, test.TestId, name ?? "", kind ?? "", source);
        _attached[(attachment.TestId, attachment.Name)] = attachment;
        _publish?.Invoke(new LiveSessionAttachedMessage { TestId = attachment.TestId, Session = attachment.Name, Kind = attachment.Kind });

        return attachment;
    }

    internal IReadOnlyList<DashboardLiveSession> Attached =>
        [.. _attached.Values.Select(a => new DashboardLiveSession { TestId = a.TestId, Session = a.Name, Kind = a.Kind })];

    /// <summary>Where to announce attachments from now on; <see langword="null"/> when no dashboard is connected.</summary>
    internal void Connect(Action<DashboardMessage>? publish) => _publish = publish;

    private void Detach(Attachment attachment)
    {
        if (_attached.TryRemove(KeyValuePair.Create((attachment.TestId, attachment.Name), attachment)))
        {
            _publish?.Invoke(new LiveSessionDetachedMessage { TestId = attachment.TestId, Session = attachment.Name });
        }
    }

    private sealed class Attachment(LiveViewRegistry registry, string testId, string name, string kind, IPreceptFrameSource source) : IDisposable
    {
        public string TestId { get; } = testId;

        public string Name { get; } = name;

        public string Kind { get; } = kind;

        public IPreceptFrameSource Source { get; } = source;

        public void Dispose() => registry.Detach(this);
    }
}

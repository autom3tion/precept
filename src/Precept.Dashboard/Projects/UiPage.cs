namespace Precept.Dashboard.Projects;

/// <summary>A page's identity and its own reply channel, for commands whose answer only it should see.</summary>
internal sealed record UiPage(Guid Id, Action<byte[]> Send)
{
    public static readonly UiPage None = new(Guid.Empty, _ => { });
}

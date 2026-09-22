using System.Text;
using System.Text.Json;

namespace Precept.Dashboard;

/// <summary>What the dashboard sends its own page.</summary>
internal static class UiMessages
{
    public static byte[] Session(SessionView view) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "session", session = view }, DashboardProtocol.Json);

    public static byte[] Removed(string id) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "removed", id }, DashboardProtocol.Json);

    /// <summary>
    /// A run's message, embedded as it arrived rather than re-serialized: the page reads exactly what
    /// the run wrote, including fields this build of the dashboard does not know.
    /// </summary>
    public static byte[] Message(string sessionId, byte[] message)
    {
        var prefix = Encoding.UTF8.GetBytes($$"""{"kind":"message","session":{{JsonSerializer.Serialize(sessionId)}},"message":""");
        return [.. prefix, .. message, (byte)'}'];
    }
}

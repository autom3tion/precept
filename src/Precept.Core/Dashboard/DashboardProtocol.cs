using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Precept.Dashboard;

internal static class DashboardProtocol
{
    /// <summary>
    /// Raised only for a change an older receiver would misread. A new message or a new field is not
    /// such a change: both are ignored by a receiver that does not know them.
    /// </summary>
    public const int Version = 1;

    /// <summary>
    /// The largest text message either side accepts. The runner trims logs to stay well under it, so
    /// a message this large means a broken peer, and the receiver closes the connection.
    /// </summary>
    public const int MaxMessageBytes = 4 * 1024 * 1024;

    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        // Not every writer puts "type" first; a hand-written peer or a future one may not.
        AllowOutOfOrderMetadataProperties = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },

        // The default encoder escapes every non-ASCII character and `< > & ' +` as \uXXXX (6 bytes
        // each), which turns a log line into several times its own length of wire bytes and pushes
        // ordinary Cyrillic or HTML-shaped test output well past MaxMessageBytes. Safe to relax here:
        // both ends are Precept's own code, the page reads a message with System.Text.Json and Razor
        // writes any text into the DOM encoded, never by concatenating it into HTML or a script.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static byte[] Serialize(DashboardMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, Json);

    public static DashboardMessage? Deserialize(ReadOnlySpan<byte> utf8)
    {
        try
        {
            return JsonSerializer.Deserialize<DashboardMessage>(utf8, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

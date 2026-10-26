using System.Text.Json;

namespace Precept.Dashboard.Client.Wire;

/// <summary>
/// One of a run's own messages, exactly as the run sent it (<c>kind</c> <c>message</c>). It is the one
/// kind not in Shared's <see cref="UiMessage"/> list: its payload is Core's run protocol, which only
/// this page compiles in.
/// </summary>
internal sealed record RunMessage(string Session, DashboardMessage Message) : UiMessage;

/// <summary>Reads a text frame from the dashboard into the record for its kind.</summary>
internal static class PageMessages
{
    /// <summary>
    /// A run's message goes to <see cref="RunMessage"/>, every other kind through Shared's list. Null for
    /// JSON that cannot be read at all; a kind this page does not know comes back as a plain
    /// <see cref="UiMessage"/>, which the page ignores.
    /// </summary>
    public static UiMessage? Read(ReadOnlySpan<byte> json)
    {
        try
        {
            return IsRunMessage(json)
                ? JsonSerializer.Deserialize(json, WireJson.Default.RunMessage)
                : JsonSerializer.Deserialize(json, WireJson.Default.UiMessage);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The server writes "kind" first in every message. Anything else is read through Shared's list,
    // which finds "kind" wherever it is.
    private static bool IsRunMessage(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        return reader.Read() && reader.TokenType == JsonTokenType.StartObject &&
            reader.Read() && reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("kind"u8) &&
            reader.Read() && reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("message"u8);
    }
}

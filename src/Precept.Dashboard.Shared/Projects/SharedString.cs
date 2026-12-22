using System.Text;
using System.Text.Json;

namespace Precept.Dashboard.Projects;

/// <summary>
/// What a shared string is for, which it says without its passphrase:
/// <c>precept-env:v1:&lt;base64url(header JSON)&gt;.&lt;base64url(salt | iv | ciphertext | tag)&gt;</c>.
/// </summary>
/// <remarks>
/// The format is the Precept Test Explorer for VS Code's (<c>envShare.ts</c>), so a string made in
/// either opens in the other. Here, where the page can read it, is only what needs no passphrase.
/// </remarks>
/// <param name="Project">The assembly the project builds.</param>
/// <param name="Environment">The environment; empty for the extension's base configuration.</param>
/// <param name="Count">How many variables it holds.</param>
public sealed record SharedStringHeader(string Project, string Environment, int Count)
{
    /// <summary>What every shared string starts with.</summary>
    public const string Prefix = "precept-env:v1:";

    /// <summary>The shortest passphrase a string may be made with, as in the extension.</summary>
    public const int MinPassphraseLength = 8;

    /// <summary>The header of a string, or null when the text is not one.</summary>
    public static SharedStringHeader? Read(string text) => Split(text)?.Header;

    /// <summary>
    /// A string's parts, or null when it is not one. Whitespace is dropped, because a chat client
    /// breaks a long line. The header is also given as written: the encryption covers those bytes.
    /// </summary>
    public static (string HeaderPart, SharedStringHeader Header, string Payload)? Split(string text)
    {
        var compact = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        if (!compact.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var parts = compact[Prefix.Length..].Split('.');
        return parts.Length == 2 && parts[1].Length > 0 && Parse(parts[0]) is { } header ? (parts[0], header, parts[1]) : null;
    }

    // By element rather than by type: the page is trimmed, and this needs no generated serializer.
    private static SharedStringHeader? Parse(string part)
    {
        try
        {
            using var document = JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(part));
            var root = document.RootElement;

            return root.ValueKind is JsonValueKind.Object &&
                   root.TryGetProperty("project", out var project) && project.ValueKind is JsonValueKind.String && project.GetString() is { Length: > 0 } name &&
                   root.TryGetProperty("environment", out var environment) && environment.ValueKind is JsonValueKind.String &&
                   root.TryGetProperty("count", out var count) && count.ValueKind is JsonValueKind.Number && count.TryGetInt32(out var number) && number >= 0
                ? new SharedStringHeader(name, environment.GetString()!, number)
                : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>A shared string the page asks the dashboard to open. Answered with a <see cref="VariablesImport"/>.</summary>
public sealed record SharedStringOpen(string Text, string Passphrase);

/// <summary>A set the page asks for as a shared string; a null environment is the every-environment set.</summary>
public sealed record SharedStringMake(string Id, string? Environment, string Passphrase);

/// <summary>The string made, or why it was not.</summary>
public sealed record SharedStringAnswer(string? Text, string? Problem);

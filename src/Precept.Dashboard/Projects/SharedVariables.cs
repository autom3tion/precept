using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Precept.Dashboard.Projects;

/// <summary>
/// Encrypts a set of variables into a shared string and opens one, exactly as the VS Code extension
/// does: AES-256-GCM, with a key scrypt makes from the passphrase. The header is authenticated with
/// the values, so a string for one environment cannot be relabelled as another's.
/// </summary>
/// <remarks>The numbers belong to <c>v1</c> of the format. Changing one makes strings the extension cannot open.</remarks>
internal static class SharedVariables
{
    private const int SaltBytes = 16;
    private const int IvBytes = 12;
    private const int TagBytes = 16;

    public static string Encode(string project, string environment, IReadOnlyDictionary<string, string> variables, string passphrase)
    {
        var header = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new { project, environment, count = variables.Count }));
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(new { vars = variables });

        var payload = new byte[SaltBytes + IvBytes + plaintext.Length + TagBytes];
        var (salt, iv, ciphertext, tag) = Parts(payload);
        RandomNumberGenerator.Fill(payload.AsSpan(0, SaltBytes + IvBytes));

        using var aes = new AesGcm(Key(passphrase, salt.Span), TagBytes);
        aes.Encrypt(iv.Span, plaintext, ciphertext.Span, tag.Span, Encoding.UTF8.GetBytes(header));

        return $"{SharedStringHeader.Prefix}{header}.{Base64Url.EncodeToString(payload)}";
    }

    /// <summary>What a string holds, or why it could not be opened, never quoting it.</summary>
    public static (IReadOnlyDictionary<string, string> Variables, string? Problem) Decode(string text, string passphrase)
    {
        if (SharedStringHeader.Split(text) is not { } parts || Bytes(parts.Payload) is not { Length: >= SaltBytes + IvBytes + TagBytes } payload)
        {
            return Refused("This is not a shared string. One starts with precept-env:v1: and is copied whole.");
        }

        var (salt, iv, ciphertext, tag) = Parts(payload);
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(Key(passphrase, salt.Span), TagBytes);
            aes.Decrypt(iv.Span, ciphertext.Span, tag.Span, plaintext, Encoding.UTF8.GetBytes(parts.HeaderPart));
        }
        catch (AuthenticationTagMismatchException)
        {
            return Refused("That is the wrong passphrase, or the string is damaged.");
        }

        try
        {
            using var document = JsonDocument.Parse(plaintext);
            var variables = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var variable in document.RootElement.GetProperty("vars").EnumerateObject())
            {
                variables[variable.Name] = variable.Value.GetString() ?? throw new JsonException();
            }

            return (variables, null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return Refused("The string opened, but does not hold variables this dashboard can read.");
        }
    }

    private static (IReadOnlyDictionary<string, string>, string?) Refused(string problem) => (new Dictionary<string, string>(), problem);

    private static byte[]? Bytes(string payload)
    {
        try
        {
            return Base64Url.DecodeFromChars(payload);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static (Memory<byte> Salt, Memory<byte> Iv, Memory<byte> Ciphertext, Memory<byte> Tag) Parts(byte[] payload) => (
        payload.AsMemory(0, SaltBytes),
        payload.AsMemory(SaltBytes, IvBytes),
        payload.AsMemory((SaltBytes + IvBytes)..^TagBytes),
        payload.AsMemory(^TagBytes..));

    // Normalised, so an accent typed on another keyboard is the same passphrase.
    private static byte[] Key(string passphrase, ReadOnlySpan<byte> salt) =>
        Scrypt.DeriveKey(Encoding.UTF8.GetBytes(passphrase.Normalize(NormalizationForm.FormC)), salt, n: 1 << 15, r: 8, p: 1, length: 32);
}

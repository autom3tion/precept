using System.Net;
using Precept.Assertions;

namespace Precept.Api;

/// <summary>
/// Assertions over an HTTP response: <c>await Assert.That(response).ToHaveStatusAsync(200)</c>.
/// </summary>
/// <remarks>
/// A failure carries the request line and the body, because the first question about a response
/// that is not what was expected is always "what did it actually say?".
/// </remarks>
/// <example>
/// <code>
/// var response = await Rest.Get("/orders/42").SendAsync();
///
/// await Assert.That(response).ToBeSuccessfulAsync();
/// await Assert.That(response).ToHaveJsonValueAsync("status", "Shipped");
/// await Assert.That(response).Body().ToContainAsync("tracking");
///
/// // A workflow that finishes on its own schedule:
/// await Assert.Eventually(() =&gt; Rest.Get("/jobs/42").SendAsync())
///             .Within(TimeSpan.FromMinutes(1))
///             .ToHaveJsonValueAsync("state", "Completed");
/// </code>
/// </example>
public static class ApiAssertions
{
    /// <summary>Expects an exact status code.</summary>
    public static Task ToHaveStatusAsync(this Subject<ApiResponse> subject, HttpStatusCode expected) =>
        subject.Expect(
            $"have status {(int)expected} {expected}",
            response => response.StatusCode == expected,
            response => $"{(int)response.StatusCode} {response.StatusCode}");

    /// <summary>Expects an exact status code.</summary>
    public static Task ToHaveStatusAsync(this Subject<ApiResponse> subject, int expected) =>
        subject.ToHaveStatusAsync((HttpStatusCode)expected);

    /// <summary>Expects any 2xx status.</summary>
    public static Task ToBeSuccessfulAsync(this Subject<ApiResponse> subject) =>
        subject.Expect(
            "be successful",
            response => response.IsSuccess,
            response => $"{(int)response.StatusCode} {response.StatusCode}");

    /// <summary>Expects a header to be present, and to have <paramref name="expected"/> when one is given.</summary>
    public static Task ToHaveHeaderAsync(this Subject<ApiResponse> subject, string name, string? expected = null) =>
        subject.Expect(
            expected is null ? $"have a '{name}' header" : $"have '{name}: {expected}'",
            response => response.Headers.TryGetValue(name, out var actual)
                && (expected is null || string.Equals(actual, expected, StringComparison.Ordinal)),
            response => response.Headers.TryGetValue(name, out var actual)
                ? $"'{name}: {actual}'"
                : $"only {string.Join(", ", response.Headers.Keys)}");

    /// <summary>Expects the body to contain <paramref name="expected"/>.</summary>
    public static Task ToContainAsync(this Subject<ApiResponse> subject, string expected) =>
        subject.Expect(
            $"contain \"{expected}\"",
            response => response.Body.Contains(expected, StringComparison.Ordinal),
            _ => "it did not");

    /// <summary>
    /// Expects the JSON value at <paramref name="path"/> to be <paramref name="expected"/>.
    /// </summary>
    /// <param name="subject">The response under assertion.</param>
    /// <param name="path">Dotted property path, array indexes included: <c>data.items.0.id</c>.</param>
    /// <param name="expected">The value, as text. A JSON string is compared unquoted.</param>
    public static Task ToHaveJsonValueAsync(this Subject<ApiResponse> subject, string path, string expected) =>
        subject.Expect(
            $"have \"{expected}\" at '{path}'",
            response => string.Equals(JsonText(response, path), expected, StringComparison.Ordinal),
            response => JsonText(response, path) is { } actual ? $"\"{actual}\"" : "nothing there");

    /// <summary>
    /// Expects the value an XPath selects from an XML body to be <paramref name="expected"/>.
    /// </summary>
    /// <param name="subject">The response under assertion.</param>
    /// <param name="xpath">An XPath 1.0 expression; prefixes resolve through <c>Api:XmlNamespaces</c>.</param>
    /// <param name="expected">The value, as text — an element's text, an attribute's value, or what a function returns.</param>
    public static Task ToHaveXmlValueAsync(this Subject<ApiResponse> subject, string xpath, string expected) =>
        subject.Expect(
            $"have \"{expected}\" at '{xpath}'",
            response => string.Equals(response.XmlAt(xpath), expected, StringComparison.Ordinal),
            response => response.XmlAt(xpath) is { } actual ? $"\"{actual}\"" : "nothing there");

    /// <summary>Expects the request to have completed within <paramref name="maximum"/>.</summary>
    public static Task ToRespondWithinAsync(this Subject<ApiResponse> subject, TimeSpan maximum) =>
        subject.Expect(
            $"respond within {maximum.TotalMilliseconds:F0} ms",
            response => response.Duration <= maximum,
            response => $"{response.Duration.TotalMilliseconds:F0} ms");

    /// <summary>Narrows to the status code, for the assertions in <see cref="AssertionExtensions"/>.</summary>
    public static Subject<HttpStatusCode> Status(this Subject<ApiResponse> subject)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.Map(response => response.StatusCode, "status");
    }

    /// <summary>Narrows to the body text.</summary>
    public static Subject<string?> Body(this Subject<ApiResponse> subject)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.Map(response => (string?)response.Body, "body");
    }

    /// <summary>Narrows to how long the request took.</summary>
    public static Subject<TimeSpan> Duration(this Subject<ApiResponse> subject)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.Map(response => response.Duration, "duration");
    }

    /// <summary>Narrows to the JSON value at <paramref name="path"/>, as text.</summary>
    /// <example>
    /// <code>
    /// await Assert.That(response).JsonAt("customer.email").ToEndWithAsync("@example.com");
    /// </code>
    /// </example>
    public static Subject<string?> JsonAt(this Subject<ApiResponse> subject, string path)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.Map(response => JsonText(response, path), $"at '{path}'");
    }

    /// <summary>Narrows to the body deserialized as <typeparamref name="T"/>.</summary>
    public static Subject<T> Json<T>(this Subject<ApiResponse> subject)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.Map(response => response.Json<T>(), $"as {typeof(T).Name}");
    }

    /// <summary>Narrows to the value an XPath selects from an XML body, as text.</summary>
    /// <example>
    /// <code>
    /// await Assert.That(response).XmlAt("/s:policy/s:status").ToBeEqualAsync("Issued");
    /// </code>
    /// </example>
    public static Subject<string?> XmlAt(this Subject<ApiResponse> subject, string xpath)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.Map(response => response.XmlAt(xpath), $"at '{xpath}'");
    }

    /// <summary>Narrows to the body deserialized as <typeparamref name="T"/> by its data contract.</summary>
    public static Subject<T> Xml<T>(this Subject<ApiResponse> subject)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.Map(response => response.Xml<T>(), $"as {typeof(T).Name}");
    }

    /// <summary>
    /// The shared shape of these assertions: the request line and body are attached to every
    /// failure, so the message says what was asked for as well as what came back.
    /// </summary>
    private static Task Expect(
        this Subject<ApiResponse> subject,
        string description,
        Func<ApiResponse, bool> predicate,
        Func<ApiResponse, string> describeActual)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(new Expectation<ApiResponse>(description, (response, context) =>
            new ValueTask<AssertionOutcome>(predicate(response) != context.IsNegated
                ? AssertionOutcome.Satisfied
                : AssertionOutcome.Failed(describeActual(response), Detail(response)))));
    }

    private static string? JsonText(ApiResponse response, string path)
    {
        var element = response.JsonAt(path);
        if (element is not { } value)
        {
            return null;
        }

        return value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : value.GetRawText();
    }

    private static string Detail(ApiResponse response)
    {
        var request = $"{response.RequestMethod} {response.RequestUri}";

        return string.IsNullOrWhiteSpace(response.Body)
            ? request
            : $"{request}{Environment.NewLine}Body: {(response.Body.Length > 2000 ? response.Body[..2000] + "…" : response.Body)}";
    }
}

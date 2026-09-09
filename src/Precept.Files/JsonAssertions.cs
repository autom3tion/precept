using System.Text.Json.Nodes;
using Precept.Assertions;

namespace Precept.Files;

/// <summary>
/// Assertions over a JSON document: <c>await Assert.That(doc).ToHaveValueAsync("order.id", 42)</c>,
/// and — for a document or a part of one that is an array of objects — the row assertions a sheet
/// has: <c>await Assert.That(doc.At("lines")).ToContainRowsAsync(table.Rows)</c>.
/// </summary>
/// <example>
/// <code>
/// var response = Json.Parse(body);
///
/// await Assert.That(response).ToHaveNodeAsync("confirmation");
/// await Assert.That(response).ToHaveValueAsync("confirmation.status", "accepted");
/// await Assert.That(response).ToHaveCountAsync("confirmation.lines", 3);
/// await Assert.That(response.At("confirmation.lines")).ToContainRowsAsync(table.Rows);
/// await Assert.That(response).ToBeEquivalentToAsync(expectedJson);
/// </code>
/// </example>
public static class JsonAssertions
{
    /// <summary>Expects something at <paramref name="path"/>, a JSON null included.</summary>
    public static Task ToHaveNodeAsync(this Subject<JsonFile> subject, string path)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<JsonFile>(
            $"have a node at {path}",
            document => document.Exists(path),
            document => document.Exists(path) ? "one" : "nothing"));
    }

    /// <summary>Expects the array or object at <paramref name="path"/> to have <paramref name="expected"/> elements or properties.</summary>
    public static Task ToHaveCountAsync(this Subject<JsonFile> subject, string path, int expected)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<JsonFile>(
            $"have {expected} at {path}",
            document => document.Count(path) == expected,
            document => document.Exists(path) ? $"{document.Count(path)}" : "nothing there"));
    }

    /// <summary>
    /// Expects what is at <paramref name="path"/> to read as <paramref name="expected"/> — compared
    /// as text, the way a data table would, so <c>42</c> and <c>"42"</c> are one value.
    /// </summary>
    public static Task ToHaveValueAsync(this Subject<JsonFile> subject, string path, object? expected)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<JsonFile>(
            $"have \"{RowSource.Text(expected)}\" at {path}",
            document => document.Value(path) is { } value && RowSource.Same(expected, value),
            document => document.Value(path) is { } value ? $"\"{value}\"" : document.Exists(path) ? "null" : "nothing there"));
    }

    /// <summary>
    /// Expects the document to say the same as <paramref name="expected"/>: the same properties,
    /// whatever their order, the same array elements in the same order, the same values.
    /// </summary>
    public static Task ToBeEquivalentToAsync(this Subject<JsonFile> subject, string expected)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(expected);

        return subject.ToBeEquivalentToAsync(Json.Parse(expected));
    }

    /// <inheritdoc cref="ToBeEquivalentToAsync(Subject{JsonFile}, string)"/>
    public static Task ToBeEquivalentToAsync(this Subject<JsonFile> subject, JsonFile expected)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(expected);

        return subject.ExpectAsync(new Expectation<JsonFile>("be equivalent to the expected document", (document, context) =>
        {
            var same = JsonNode.DeepEquals(document.Node("$"), expected.Node("$"));

            if (same != context.IsNegated)
            {
                return new ValueTask<AssertionOutcome>(AssertionOutcome.Satisfied);
            }

            var detail = context.IsNegated
                ? null
                : $"Expected:{Environment.NewLine}{expected.ToText()}{Environment.NewLine}Actual:{Environment.NewLine}{document.ToText()}";

            return new ValueTask<AssertionOutcome>(AssertionOutcome.Failed(
                context.IsNegated ? "the same document" : "a different one",
                detail));
        }));
    }

    /// <summary>Expects the root array to have exactly that many elements.</summary>
    public static Task ToHaveRowCountAsync(this Subject<JsonFile> subject, int expected)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return TableAssertions.HaveRowCount(subject, expected);
    }

    /// <summary>Expects the root array's objects to have, between them, every one of <paramref name="columns"/> as a property.</summary>
    public static Task ToHaveColumnsAsync(this Subject<JsonFile> subject, params string[] columns)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(columns);

        return TableAssertions.HaveColumns(subject, columns);
    }

    /// <summary>
    /// Expects some object of the root array to carry every cell of <paramref name="expected"/> —
    /// a dictionary, or an object whose properties are the columns. Properties it does not name
    /// are not compared.
    /// </summary>
    public static Task ToContainRowAsync(this Subject<JsonFile> subject, object expected)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(expected);

        return TableAssertions.ContainRows(subject, [RowSource.FromObject(expected)]);
    }

    /// <summary>
    /// Expects every one of <paramref name="expected"/> to be present as an object of the root
    /// array — <c>Assert.That(doc.At("lines")).ToContainRowsAsync(table.Rows)</c> for a nested
    /// one. Elements beyond those are allowed; pair it with <see cref="ToHaveRowCountAsync"/> when
    /// they are not.
    /// </summary>
    public static Task ToContainRowsAsync<T>(this Subject<JsonFile> subject, IEnumerable<T> expected)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return TableAssertions.ContainRows(subject, RowSource.From(expected));
    }
}

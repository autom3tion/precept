using System.Xml.Linq;
using Precept.Assertions;

namespace Precept.Files;

/// <summary>
/// Assertions over an XML document: <c>await Assert.That(doc).ToHaveValueAsync("/order/@id", "42")</c>.
/// </summary>
/// <remarks>
/// A failure shows what the XPath found — or, when it found nothing, whether a default namespace is
/// the reason — because "expected 42" is no help when the real problem is the path.
/// </remarks>
/// <example>
/// <code>
/// var response = Xml.Parse(body);
///
/// await Assert.That(response).ToHaveNodeAsync("//confirmation");
/// await Assert.That(response).ToHaveValueAsync("//confirmation/status", "accepted");
/// await Assert.That(response).ToHaveCountAsync("//line", 3);
/// await Assert.That(response).ToBeEquivalentToAsync(expected);
/// await Assert.That(response).ToBeValidAgainstAsync("schemas/confirmation.xsd");
/// </code>
/// </example>
public static class XmlAssertions
{
    /// <summary>Expects <paramref name="xpath"/> to select at least one node.</summary>
    public static Task ToHaveNodeAsync(this Subject<XmlFile> subject, string xpath)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<XmlFile>(
            $"have a node at {xpath}",
            document => document.Exists(xpath),
            document => document.Exists(xpath) ? $"{document.Count(xpath)} node(s)" : Nothing(document, xpath)));
    }

    /// <summary>Expects <paramref name="xpath"/> to select exactly <paramref name="expected"/> nodes.</summary>
    public static Task ToHaveCountAsync(this Subject<XmlFile> subject, string xpath, int expected)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<XmlFile>(
            $"have {expected} node(s) at {xpath}",
            document => document.Count(xpath) == expected,
            document => document.Count(xpath) is 0 ? Nothing(document, xpath) : $"{document.Count(xpath)}"));
    }

    /// <summary>
    /// Expects the first thing <paramref name="xpath"/> selects to read as <paramref name="expected"/>
    /// — compared as text, the way a data table would, so <c>42</c> and <c>"42"</c> are one value.
    /// </summary>
    public static Task ToHaveValueAsync(this Subject<XmlFile> subject, string xpath, object? expected)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<XmlFile>(
            $"have \"{RowSource.Text(expected)}\" at {xpath}",
            document => document.Value(xpath) is { } value && RowSource.Same(expected, value),
            document => document.Value(xpath) is { } value ? $"\"{value}\"" : Nothing(document, xpath)));
    }

    /// <summary>
    /// Expects the document to say the same as <paramref name="expected"/>: the same elements,
    /// attributes and text, whatever the indentation, comments and attribute order.
    /// </summary>
    public static Task ToBeEquivalentToAsync(this Subject<XmlFile> subject, string expected)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(expected);

        return subject.ToBeEquivalentToAsync(Xml.Parse(expected));
    }

    /// <inheritdoc cref="ToBeEquivalentToAsync(Subject{XmlFile}, string)"/>
    public static Task ToBeEquivalentToAsync(this Subject<XmlFile> subject, XmlFile expected)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(expected);

        var wanted = expected.Normalised();

        return subject.ExpectAsync(new Expectation<XmlFile>("be equivalent to the expected document", (document, context) =>
        {
            var actual = document.Normalised();
            var same = XNode.DeepEquals(actual, wanted);

            if (same != context.IsNegated)
            {
                return new ValueTask<AssertionOutcome>(AssertionOutcome.Satisfied);
            }

            var detail = context.IsNegated
                ? null
                : $"Expected:{Environment.NewLine}{wanted}{Environment.NewLine}Actual:{Environment.NewLine}{actual}";

            return new ValueTask<AssertionOutcome>(AssertionOutcome.Failed(
                context.IsNegated ? "the same document" : "a different one",
                detail));
        }));
    }

    /// <summary>Expects the document to validate against the schema at <paramref name="schemaPath"/>, and any further ones given.</summary>
    public static Task ToBeValidAgainstAsync(this Subject<XmlFile> subject, string schemaPath, params string[] moreSchemaPaths)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaPath);
        ArgumentNullException.ThrowIfNull(moreSchemaPaths);

        string[] schemas = [schemaPath, .. moreSchemaPaths];

        return subject.ExpectAsync(new Expectation<XmlFile>($"be valid against {string.Join(", ", schemas)}", (document, context) =>
        {
            var errors = document.SchemaErrors(schemas);

            if ((errors.Count == 0) != context.IsNegated)
            {
                return new ValueTask<AssertionOutcome>(AssertionOutcome.Satisfied);
            }

            return new ValueTask<AssertionOutcome>(context.IsNegated
                ? AssertionOutcome.Failed("a valid document")
                : AssertionOutcome.Failed($"{errors.Count} error(s)", string.Join(Environment.NewLine, errors.Select(error => "  " + error))));
        }));
    }

    /// <summary>Why an XPath found nothing, when the module can tell.</summary>
    private static string Nothing(XmlFile document, string xpath) =>
        document.Root.GetDefaultNamespace().NamespaceName.Length > 0 && !xpath.Contains(':')
            ? "nothing — the root element is in a default namespace, which an unprefixed XPath cannot see; see WithDefaultNamespace"
            : "nothing";
}

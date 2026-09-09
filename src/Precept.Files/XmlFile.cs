using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using System.Xml.XPath;

namespace Precept.Files;

/// <summary>
/// An XML document — parsed, loaded or built — queried and changed through XPath.
/// </summary>
/// <remarks>
/// <para>
/// Every prefix the document declares is usable in an XPath as it stands: a document that says
/// <c>xmlns:soap="…"</c> answers <c>//soap:Body</c>. A <em>default</em> namespace has no prefix,
/// and XPath 1.0 has no way to name it, so <see cref="WithDefaultNamespace"/> gives it one:
/// <c>Xml.Load("order.xml").WithDefaultNamespace("o").Value("/o:order/o:id")</c>. That is the single
/// most common reason an XPath that looks right finds nothing.
/// </para>
/// <para>
/// <see cref="Document"/> is the <see cref="XDocument"/> underneath, for LINQ to XML.
/// </para>
/// </remarks>
public sealed class XmlFile
{
    private readonly XmlNamespaceManager _namespaces = new(new NameTable());

    internal XmlFile(XDocument document, string? path)
    {
        FileLocations.EnsureRegistered();

        Document = document;
        Path = path;

        foreach (var attribute in document.Root?.DescendantsAndSelf().Attributes().Where(a => a.IsNamespaceDeclaration) ?? [])
        {
            if (attribute.Name.LocalName != "xmlns" && !_namespaces.HasNamespace(attribute.Name.LocalName))
            {
                _namespaces.AddNamespace(attribute.Name.LocalName, attribute.Value);
            }
        }
    }

    /// <summary>The LINQ to XML document, for anything this type does not offer.</summary>
    public XDocument Document { get; }

    /// <summary>The root element.</summary>
    /// <exception cref="InvalidOperationException">The document is empty.</exception>
    public XElement Root => Document.Root ?? throw new InvalidOperationException("The document has no root element.");

    /// <summary>Where the document was loaded from or last saved to, or <see langword="null"/> for one never on disk.</summary>
    public string? Path { get; private set; }

    /// <summary>Binds a prefix for use in XPaths, for a namespace the document does not declare a prefix for.</summary>
    public XmlFile WithNamespace(string prefix, string uri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        ArgumentNullException.ThrowIfNull(uri);

        _namespaces.AddNamespace(prefix, uri);
        return this;
    }

    /// <summary>
    /// Binds a prefix to the root element's default namespace, so XPaths can name elements in it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The root is in no namespace.</exception>
    public XmlFile WithDefaultNamespace(string prefix)
    {
        var uri = Root.GetDefaultNamespace().NamespaceName;

        if (uri.Length == 0)
        {
            throw new InvalidOperationException(
                $"The root element <{Root.Name.LocalName}> declares no default namespace, so there is nothing to bind '{prefix}' to.");
        }

        return WithNamespace(prefix, uri);
    }

    /// <summary>
    /// The text of the first thing <paramref name="xpath"/> selects — an element's content, an
    /// attribute's value, or the result of a function such as <c>count(//line)</c> — or
    /// <see langword="null"/> when it selects nothing.
    /// </summary>
    public string? Value(string xpath) => Values(xpath).FirstOrDefault();

    /// <summary>The text of everything <paramref name="xpath"/> selects, in document order.</summary>
    public IReadOnlyList<string> Values(string xpath)
    {
        var result = Evaluate(xpath);

        return result switch
        {
            IEnumerable<object> nodes => [.. nodes.Select(TextOf)],
            null => [],
            _ => [RowSource.Text(result)],
        };
    }

    /// <summary>The first element <paramref name="xpath"/> selects, or <see langword="null"/>.</summary>
    public XElement? Element(string xpath) => Elements(xpath).FirstOrDefault();

    /// <summary>Every element <paramref name="xpath"/> selects, in document order.</summary>
    public IReadOnlyList<XElement> Elements(string xpath) =>
        Evaluate(xpath) is IEnumerable<object> nodes ? [.. nodes.OfType<XElement>()] : [];

    /// <summary>How many nodes <paramref name="xpath"/> selects.</summary>
    public int Count(string xpath) => Evaluate(xpath) is IEnumerable<object> nodes ? nodes.Count() : 0;

    /// <summary>Whether <paramref name="xpath"/> selects anything.</summary>
    public bool Exists(string xpath) => Count(xpath) > 0;

    /// <summary>
    /// Sets the text of every element or attribute <paramref name="xpath"/> selects.
    /// </summary>
    /// <exception cref="InvalidOperationException">It selects nothing — a silent no-op here would be a test that checks nothing.</exception>
    public XmlFile Set(string xpath, object? value)
    {
        var nodes = Nodes(xpath);
        var text = RowSource.Text(value);

        foreach (var node in nodes)
        {
            switch (node)
            {
                case XElement element:
                    element.Value = text;
                    break;
                case XAttribute attribute:
                    attribute.Value = text;
                    break;
                case XText textNode:
                    textNode.Value = text;
                    break;
            }
        }

        return this;
    }

    /// <summary>
    /// Adds content to every element <paramref name="xpath"/> selects, the way
    /// <see cref="XContainer.Add(object[])"/> does: elements, attributes, text, or a sequence of them
    /// such as <see cref="Xml.Elements{T}"/> returns.
    /// </summary>
    /// <exception cref="InvalidOperationException">It selects no element.</exception>
    public XmlFile Add(string xpath, params object?[] content)
    {
        var elements = Nodes(xpath).OfType<XElement>().ToArray();

        if (elements.Length == 0)
        {
            throw new InvalidOperationException($"'{xpath}' selects no element to add to.");
        }

        foreach (var element in elements)
        {
            // Content is cloned for every target after the first: an XNode can have one parent, and
            // handing the same instance to two elements moves it rather than duplicating it.
            element.Add(ReferenceEquals(element, elements[0]) ? content : Clone(content));
        }

        return this;
    }

    /// <summary>Removes every element or attribute <paramref name="xpath"/> selects.</summary>
    /// <exception cref="InvalidOperationException">It selects nothing.</exception>
    public XmlFile Remove(string xpath)
    {
        foreach (var node in Nodes(xpath))
        {
            switch (node)
            {
                case XNode child:
                    child.Remove();
                    break;
                case XAttribute attribute:
                    attribute.Remove();
                    break;
            }
        }

        return this;
    }

    /// <summary>
    /// The document as text, indented unless asked otherwise. The declaration is kept when the
    /// document has one, and says UTF-8, which is what <see cref="SaveAsync"/> writes.
    /// </summary>
    public string ToText(bool indent = true)
    {
        var settings = new XmlWriterSettings
        {
            Indent = indent,
            OmitXmlDeclaration = Document.Declaration is null,
        };

        // XmlWriter takes the encoding it declares from the TextWriter, not from the settings, and a
        // StringWriter says UTF-16 — a declaration that would then lie about the file the text is
        // saved to.
        using var text = new Utf8StringWriter();
        using (var writer = XmlWriter.Create(text, settings))
        {
            Document.Save(writer);
        }

        return text.ToString();
    }

    /// <summary>
    /// The errors <paramref name="schemaPaths"/> find in the document — empty when it is valid. Each
    /// schema is resolved as <see cref="Xml.Load(string)"/> resolves a file.
    /// </summary>
    public IReadOnlyList<string> SchemaErrors(params string[] schemaPaths)
    {
        ArgumentNullException.ThrowIfNull(schemaPaths);

        if (schemaPaths.Length == 0)
        {
            throw new ArgumentException("At least one schema is needed to validate against.", nameof(schemaPaths));
        }

        var schemas = new XmlSchemaSet();

        foreach (var path in schemaPaths)
        {
            schemas.Add(null, FileLocations.ForReading(path));
        }

        var errors = new List<string>();

        Document.Validate(schemas, (_, e) =>
        {
            var where = e.Exception is { LineNumber: > 0 } exception ? $" (line {exception.LineNumber})" : string.Empty;
            errors.Add($"{e.Severity}: {e.Message}{where}");
        });

        return errors;
    }

    /// <summary>
    /// Saves the document and returns the path. A relative <paramref name="fileName"/> lands in the
    /// running test's artifact directory, where the file is attached to the test's result; with no
    /// name, the document is saved back where it was loaded from.
    /// </summary>
    /// <param name="fileName">Where to write, or <see langword="null"/> for <see cref="Path"/>.</param>
    /// <param name="description">How the attachment is labelled in reports. Defaults to the file name.</param>
    /// <exception cref="InvalidOperationException">No name was given and the document has never been on disk.</exception>
    public async Task<string> SaveAsync(string? fileName = null, string? description = null)
    {
        var target = fileName is null
            ? Path ?? throw new InvalidOperationException(
                "This document was not loaded from a file, so SaveAsync needs a file name to write it to.")
            : FileLocations.ForWriting(fileName);

        var token = PreceptTestContext.Current?.CancellationToken ?? CancellationToken.None;
        await File.WriteAllTextAsync(target, ToText(), token).ConfigureAwait(false);
        Path = target;

        FileLocations.Written(target, description ?? System.IO.Path.GetFileName(target));
        return target;
    }

    /// <summary>
    /// The document with nothing but its meaning left: comments, processing instructions and
    /// whitespace-only text dropped, text trimmed, attributes in name order. Two documents that are
    /// equal here say the same thing, however they were laid out.
    /// </summary>
    public XDocument Normalised()
    {
        var copy = new XDocument(Document);
        copy.Declaration = null;

        foreach (var node in copy.DescendantNodes().Where(n => n is XComment or XProcessingInstruction).ToArray())
        {
            node.Remove();
        }

        foreach (var element in copy.Descendants().ToArray())
        {
            var attributes = element.Attributes()
                .OrderBy(a => a.IsNamespaceDeclaration ? 0 : 1)
                .ThenBy(a => a.Name.NamespaceName, StringComparer.Ordinal)
                .ThenBy(a => a.Name.LocalName, StringComparer.Ordinal)
                .ToArray();
            element.RemoveAttributes();
            element.Add(attributes);

            foreach (var text in element.Nodes().OfType<XText>().ToArray())
            {
                var trimmed = text.Value.Trim();

                if (trimmed.Length == 0 && element.HasElements)
                {
                    text.Remove();
                }
                else
                {
                    text.Value = trimmed;
                }
            }
        }

        return copy;
    }

    /// <inheritdoc />
    public override string ToString() => Path ?? $"<{Document.Root?.Name.LocalName}> document";

    private object? Evaluate(string xpath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xpath);

        try
        {
            return Document.XPathEvaluate(xpath, _namespaces);
        }
        catch (XPathException ex)
        {
            throw new ArgumentException($"'{xpath}' is not a valid XPath: {ex.Message}", nameof(xpath), ex);
        }
    }

    private object[] Nodes(string xpath)
    {
        var nodes = Evaluate(xpath) is IEnumerable<object> selected ? selected.ToArray() : [];

        if (nodes.Length == 0)
        {
            var hint = Root.GetDefaultNamespace().NamespaceName.Length > 0 && !xpath.Contains(':')
                ? " The root element is in a default namespace, which an unprefixed XPath cannot see — see WithDefaultNamespace."
                : string.Empty;

            throw new InvalidOperationException($"'{xpath}' selects nothing in {this}.{hint}");
        }

        return nodes;
    }

    private static string TextOf(object node) => node switch
    {
        XElement element => element.Value,
        XAttribute attribute => attribute.Value,
        XText text => text.Value,
        XDocument document => document.Root?.Value ?? string.Empty,
        _ => node.ToString() ?? string.Empty,
    };

    private sealed class Utf8StringWriter : StringWriter
    {
        public override System.Text.Encoding Encoding => new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    }

    private static object?[] Clone(object?[] content) =>
        [.. content.Select(item => item switch
        {
            XElement element => new XElement(element),
            XAttribute attribute => new XAttribute(attribute),
            XText text => new XText(text),
            IEnumerable<XElement> elements => elements.Select(e => new XElement(e)).ToArray(),
            _ => item,
        })];
}

using System.Xml.Linq;

namespace Precept.Files;

/// <summary>
/// XML for tests: a document built for the system under test to consume, one it produced read back
/// and queried by XPath, and one it already has changed in place.
/// </summary>
/// <remarks>
/// The document is an <see cref="XDocument"/> underneath and is handed out as one, so LINQ to XML
/// does everything this type does not name. What the type adds is the part LINQ to XML makes hard:
/// XPath with the document's own namespaces already registered, one call to read or set a value,
/// element rows from a data table, and a save that lands in the test's artifacts.
/// </remarks>
/// <example>
/// <code>
/// [When("an order is submitted with")]
/// public async Task SubmitOrder(DataTable table)
/// {
///     var order = Xml.New("order")
///         .Add("/order", Xml.Elements("line", table.Rows));   // table is a Reqnroll DataTable
///
///     await Rest.Post("/orders").WithBody(order.ToText(), "application/xml").SendAsync();
/// }
///
/// [Then("the confirmation names the order")]
/// public async Task ConfirmationNamesTheOrder()
/// {
///     var confirmation = Xml.Load("confirmation.xml");
///     await Assert.That(confirmation).ToHaveValueAsync("/confirmation/order/@id", "42");
/// }
/// </code>
/// </example>
public static class Xml
{
    /// <summary>Parses XML text.</summary>
    public static XmlFile Parse(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        FileLocations.EnsureRegistered();

        return new XmlFile(XDocument.Parse(xml, LoadOptions.SetLineInfo), path: null);
    }

    /// <summary>
    /// Loads an XML file. A relative <paramref name="path"/> is looked for in the running test's
    /// artifact directory, then beside the test binary, then in the current directory.
    /// </summary>
    /// <exception cref="FileNotFoundException">None of those places has it.</exception>
    public static XmlFile Load(string path)
    {
        FileLocations.EnsureRegistered();
        var resolved = FileLocations.ForReading(path);
        return new XmlFile(XDocument.Load(resolved, LoadOptions.SetLineInfo), resolved);
    }

    /// <summary>Loads XML from a stream — a download, an API response body.</summary>
    public static XmlFile Load(Stream content)
    {
        ArgumentNullException.ThrowIfNull(content);
        FileLocations.EnsureRegistered();

        return new XmlFile(XDocument.Load(content, LoadOptions.SetLineInfo), path: null);
    }

    /// <summary>A new document with an empty root element of that name.</summary>
    public static XmlFile New(string rootName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootName);

        return New(new XElement(rootName));
    }

    /// <summary>A new document around a root built with LINQ to XML.</summary>
    public static XmlFile New(XElement root)
    {
        ArgumentNullException.ThrowIfNull(root);

        return new XmlFile(new XDocument(root), path: null);
    }

    /// <summary>Wraps a document the test already holds.</summary>
    public static XmlFile From(XDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        return new XmlFile(document, path: null);
    }

    /// <summary>
    /// One element per row, named <paramref name="name"/>, with a child element per column holding
    /// the cell as text — the shape most XML imports take. Rows are anything dictionary-shaped — a
    /// Reqnroll <c>table.Rows</c>, a query result, dictionaries — or objects, one column per public
    /// property.
    /// </summary>
    /// <param name="name">The element each row becomes.</param>
    /// <param name="rows">The rows.</param>
    /// <param name="asAttributes">Write each column as an attribute of the element rather than a child element.</param>
    public static IReadOnlyList<XElement> Elements<T>(string name, IEnumerable<T> rows, bool asAttributes = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        FileLocations.EnsureRegistered();

        return Elements(name, RowSource.From(rows), asAttributes);
    }

    private static IReadOnlyList<XElement> Elements(string name, List<Row> rows, bool asAttributes) =>
        [.. rows.Select(row => new XElement(name, row.Cells.Select(cell => asAttributes
            ? new XAttribute(ElementName(cell.Key), RowSource.Text(cell.Value))
            : (object)new XElement(ElementName(cell.Key), RowSource.Text(cell.Value)))))];

    /// <summary>
    /// A column name as an element name. A data table column can say <c>Unit price</c>; an element
    /// cannot, so spaces are dropped and anything else XML would refuse becomes an underscore.
    /// </summary>
    private static string ElementName(string column)
    {
        var name = string.Concat(column.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        if (name.Length == 0)
        {
            return "value";
        }

        var chars = name.Select((c, i) => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_').ToArray();

        return char.IsLetter(chars[0]) || chars[0] == '_' ? new string(chars) : "_" + new string(chars);
    }
}

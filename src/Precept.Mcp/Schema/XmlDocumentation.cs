using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Precept.Mcp.Schema;

/// <summary>
/// The <c>&lt;summary&gt;</c> prose the compiler wrote out beside each Precept assembly, keyed by
/// the member it documents.
/// </summary>
/// <remarks>
/// This is what turns the generated schema into something worth installing: an editor shows the
/// description of a key as its hover text, so the same sentence that documents
/// <c>PreceptWebSettings.InstallBrowsers</c> in the API documentation appears under the cursor in
/// <c>precept.json</c>. Writing those sentences a second time in a schema generator would be a copy
/// to keep in step, and the copy would lose. <c>GenerateDocumentationFile</c> is on repository-wide,
/// so the files are always there to read.
/// </remarks>
internal sealed partial class XmlDocumentation
{
    private readonly Dictionary<string, string> summaries;

    private XmlDocumentation(Dictionary<string, string> summaries) => this.summaries = summaries;

    /// <summary>Reads every <c>Precept*.xml</c> in a directory — normally the build output.</summary>
    /// <remarks>
    /// A missing or malformed file is skipped rather than fatal. The schema is still correct without
    /// descriptions, and a generator that refuses to run because one assembly was built without
    /// documentation would fail a build for a cosmetic reason.
    /// </remarks>
    public static XmlDocumentation LoadFrom(string directory)
    {
        var summaries = new Dictionary<string, string>(StringComparer.Ordinal);

        if (!Directory.Exists(directory))
        {
            return new XmlDocumentation(summaries);
        }

        foreach (var file in Directory.EnumerateFiles(directory, "Precept*.xml"))
        {
            XDocument document;

            try
            {
                document = XDocument.Load(file);
            }
            catch (System.Xml.XmlException)
            {
                continue;
            }

            foreach (var member in document.Descendants("member"))
            {
                if ((string?)member.Attribute("name") is not { Length: > 0 } name ||
                    member.Element("summary") is not { } summary)
                {
                    continue;
                }

                var text = Flatten(summary);

                if (text.Length > 0)
                {
                    summaries[name] = text;
                }
            }
        }

        return new XmlDocumentation(summaries);
    }

    /// <summary>The summary documenting a settings class, or <see langword="null"/>.</summary>
    public string? Summary(Type type) => Lookup($"T:{type.FullName}");

    /// <summary>The summary documenting a settings property, or <see langword="null"/>.</summary>
    public string? Summary(PropertyInfo property) =>
        Lookup($"P:{property.DeclaringType?.FullName}.{property.Name}");

    private string? Lookup(string key) => summaries.GetValueOrDefault(key);

    /// <summary>
    /// The readable text of a documentation element: markup dropped, cross-references replaced by
    /// the name they point at, and whitespace collapsed onto one line.
    /// </summary>
    /// <remarks>
    /// A description is a JSON string an editor renders in a tooltip, so the source's line breaks and
    /// indentation are noise. <c>&lt;see cref="PreceptWebSettings.Resolution"/&gt;</c> becomes
    /// "Resolution", which is what the reader of a settings file can act on — the fully qualified
    /// name names a type they are not looking at.
    /// </remarks>
    private static string Flatten(XElement element)
    {
        var text = new StringBuilder();
        Append(element, text);

        return Whitespace().Replace(text.ToString(), " ").Trim();
    }

    private static void Append(XNode node, StringBuilder text)
    {
        switch (node)
        {
            case XText content:
                text.Append(content.Value);
                break;

            case XElement { Name.LocalName: "see" or "seealso" } reference:
                if ((string?)reference.Attribute("cref") is { Length: > 0 } cref)
                {
                    text.Append(Simplify(cref));
                }
                else if ((string?)reference.Attribute("langword") is { Length: > 0 } langword)
                {
                    text.Append(langword);
                }
                else
                {
                    AppendChildren(reference, text);
                }

                break;

            case XElement { Name.LocalName: "paramref" or "typeparamref" } reference:
                text.Append((string?)reference.Attribute("name"));
                break;

            case XElement element:
                AppendChildren(element, text);
                break;
        }
    }

    private static void AppendChildren(XElement element, StringBuilder text)
    {
        foreach (var child in element.Nodes())
        {
            Append(child, text);
        }
    }

    /// <summary>A documentation comment's cref reduced to the member name it names.</summary>
    private static string Simplify(string cref)
    {
        var name = cref.AsSpan();

        if (name.Length > 2 && name[1] == ':')
        {
            name = name[2..];
        }

        var parenthesis = name.IndexOf('(');

        if (parenthesis >= 0)
        {
            name = name[..parenthesis];
        }

        var dot = name.LastIndexOf('.');

        return dot >= 0 ? name[(dot + 1)..].ToString() : name.ToString();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}

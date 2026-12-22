using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Precept;

/// <summary>What a variables file holds, or why it could not be read.</summary>
/// <param name="Variables">The variables, in file order. Empty when <paramref name="Error"/> is set.</param>
/// <param name="HasOtherSettings">Whether a <c>.runsettings</c> file also configures something else, which Precept never applies.</param>
/// <param name="Error">The reason the file was refused, naming a line and never quoting the file.</param>
internal sealed record VariablesFileResult(
    IReadOnlyDictionary<string, string> Variables,
    bool HasOtherSettings,
    string? Error)
{
    /// <summary>A refusal. One bad line refuses the whole file, so a run never starts with half of its secrets.</summary>
    public static VariablesFileResult Refused(string error) => new(new Dictionary<string, string>(), false, error);
}

/// <summary>
/// Reads environment variables from the two files teams already keep them in: a <c>.runsettings</c>
/// file's <c>RunConfiguration/EnvironmentVariables</c>, and the <c>KEY=VALUE</c> lines of a <c>.env</c>.
/// </summary>
/// <remarks>
/// The rules are those of the Precept Test Explorer for VS Code, which exports both formats: the two
/// have to agree on what an exported file says. Every value here may be a password, so an error
/// states the line and the problem and nothing from the file. That includes an invalid name, which on
/// a malformed line is as likely to be part of a value, and the XML parser's own message.
/// </remarks>
internal static partial class VariablesFile
{
    private const string InvalidName =
        "a variable name may hold only letters, digits and underscores, and may not start with a digit";

    /// <summary>Reads a file. One that cannot be opened is a refusal like any other, not an exception.</summary>
    public static VariablesFileResult Read(string path)
    {
        if (Directory.Exists(path))
        {
            return VariablesFileResult.Refused($"'{path}' is a folder, not a file.");
        }

        if (!File.Exists(path))
        {
            return VariablesFileResult.Refused($"'{path}' does not exist.");
        }

        string text;
        try
        {
            using var file = File.OpenRead(path);
            text = Decode(file);
        }
        catch (DecoderFallbackException)
        {
            return VariablesFileResult.Refused($"'{path}' is not UTF-8 text. Save it as UTF-8 and try again.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return VariablesFileResult.Refused($"'{path}' could not be read: {ex.Message}");
        }

        var result = Parse(text);
        return result.Error is { } error ? VariablesFileResult.Refused($"'{path}', {error}") : result;
    }

    /// <summary>The text of a file, or a <see cref="DecoderFallbackException"/> when it is not text.</summary>
    /// <remarks>
    /// Strict, because the lenient default swaps a byte it cannot read for U+FFFD, and a password
    /// with one wrong character fails at a login page with nothing pointing here. A byte order mark
    /// still selects UTF-16, which is how some Windows editors save.
    /// </remarks>
    public static string Decode(Stream file)
    {
        using var reader = new StreamReader(
            file,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>Whether text is read as <c>.runsettings</c> rather than <c>KEY=VALUE</c> lines.</summary>
    /// <remarks>
    /// The extension cannot decide: <c>.env.stage</c> has one that means nothing. A leading
    /// <c>&lt;</c> can, because no variable name starts with it.
    /// </remarks>
    public static bool IsXml(string text) => text.TrimStart('\uFEFF').TrimStart().StartsWith('<');

    /// <summary>Reads the text of a file, telling the formats apart by content.</summary>
    public static VariablesFileResult Parse(string text)
    {
        text = text.TrimStart('\uFEFF');
        var body = text.TrimStart();

        // An XML declaration is legal only at the very start, so the space before it goes, and the
        // lines it took are added back to whatever line an error names.
        return IsXml(text)
            ? ParseXml(body, text[..^body.Length].Count(c => c == '\n'))
            : ParseLines(text);
    }

    private static VariablesFileResult ParseLines(string text)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        var offset = 0;
        var line = 1;

        while (offset < text.Length)
        {
            if (BlankOrComment().Match(text, offset) is { Length: > 0 } skipped)
            {
                offset += skipped.Length;
                line++;
                continue;
            }

            var head = Assignment().Match(text, offset);
            if (!head.Success)
            {
                return Refused(line, "expected KEY=VALUE");
            }

            var name = head.Groups[1].Value;
            if (!Name().IsMatch(name))
            {
                return Refused(line, InvalidName);
            }

            var value = Value().Match(text, offset + head.Length);
            if (!value.Success)
            {
                return Refused(line, "check for an unclosed quote, or extra text after a quoted value");
            }

            // The last line of a base64 value that was wrapped: its text would become a name, and
            // names are printed.
            if (value.Groups["bare"].Value.TrimEnd() == "=")
            {
                return Refused(line, "the value is a lone '='. Put a value that spans lines in quotes, and this one too if it is meant");
            }

            if (!variables.TryAdd(name, Unquoted(value)))
            {
                return Refused(line, $"{name} is defined more than once");
            }

            line += value.Value.Count(c => c == '\n');
            offset = value.Index + value.Length;
        }

        return new VariablesFileResult(variables, false, null);
    }

    private static string Unquoted(Match value) =>
        value.Groups["double"] is { Success: true } quoted
            ? Escape().Replace(quoted.Value, escape => escape.Groups[1].Value switch
            {
                "n" => "\n",
                "r" => "\r",
                var literal => literal,
            })
            : value.Groups["literal"] is { Success: true } literal
                ? literal.Value
                : value.Groups["bare"].Value.TrimEnd();

    private static VariablesFileResult ParseXml(string text, int linesBefore)
    {
        XElement root;
        try
        {
            // A DTD can define entities that expand without limit or read other files, and no
            // .runsettings file has a use for one.
            using var reader = XmlReader.Create(
                new StringReader(text),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });

            // Whitespace is kept because a value made only of spaces is still a value.
            root = XDocument.Load(reader, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace).Root!;
        }
        catch (XmlException ex)
        {
            return Refused(linesBefore + Math.Max(ex.LineNumber, 1), "this is not valid XML");
        }

        if (root.Name != "RunSettings")
        {
            return Refused(Line(root), "expected a RunSettings root element");
        }

        var configurations = root.Elements("RunConfiguration").ToArray();
        var sections = configurations.Elements("EnvironmentVariables").ToArray();
        if (sections.Length > 1)
        {
            return Refused(Line(sections[1]), "EnvironmentVariables appears more than once");
        }

        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var element in sections.Elements())
        {
            if (element.Name.Namespace != XNamespace.None || !Name().IsMatch(element.Name.LocalName))
            {
                return Refused(Line(element), InvalidName);
            }

            if (element.HasElements)
            {
                return Refused(Line(element), "a variable must hold text only");
            }

            if (!variables.TryAdd(element.Name.LocalName, element.Value))
            {
                return Refused(Line(element), $"{element.Name.LocalName} is defined more than once");
            }
        }

        var others = root.Elements().Any(element => element.Name != "RunConfiguration") ||
                     configurations.Elements().Any(element => element.Name != "EnvironmentVariables");

        return new VariablesFileResult(variables, others, null);

        int Line(IXmlLineInfo node) => linesBefore + node.LineNumber;
    }

    private static VariablesFileResult Refused(int line, string problem) =>
        VariablesFileResult.Refused($"line {line}: {problem}.");

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z")]
    private static partial Regex Name();

    [GeneratedRegex(@"\G[ \t]*(?:#[^\r\n]*)?(?:\r?\n|\z)")]
    private static partial Regex BlankOrComment();

    [GeneratedRegex(@"\G[ \t]*(?:export[ \t]+)?([^=\s]+)[ \t]*=[ \t]*")]
    private static partial Regex Assignment();

    [GeneratedRegex("""
        \G(?:"(?<double>(?:\\[^\r\n]|[^"\\])*)"|'(?<literal>[^']*)'|`(?<literal>[^`]*)`|(?<bare>[^"'`#\r\n][^#\r\n]*)?)[ \t]*(?:#[^\r\n]*)?(?:\r?\n|\z)
        """)]
    private static partial Regex Value();

    [GeneratedRegex("""\\([nr"\\])""")]
    private static partial Regex Escape();
}

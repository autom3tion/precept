using System.Text.RegularExpressions;

namespace Precept.Dashboard.Client.Catalog;

/// <summary>One coloured piece of a source line: its app.css class (null for plain text) and its text.</summary>
public readonly record struct Token(string? Class, string Text);

/// <summary>
/// Colours a test's source for the detail panel. It only ever produces text tokens, which Razor writes
/// as text: the source is the project's own, and whatever a scenario or a string literal holds is
/// never parsed as markup.
/// </summary>
public static partial class SourceHighlighter
{
    private static readonly HashSet<string> CSharpKeywords =
    [
        .. "abstract as async await base bool break byte case catch char class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach get goto if implicit in init int interface internal is lock long namespace new null object operator out override params private protected public readonly record ref return sealed set short sizeof static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile when where while with yield".Split(' '),
    ];

    public static IReadOnlyList<IReadOnlyList<Token>> Highlight(string language, IReadOnlyList<string> lines) =>
        language == "gherkin" ? Gherkin(lines) : CSharp(lines);

    public static IReadOnlyList<IReadOnlyList<Token>> Gherkin(IReadOnlyList<string> lines) => [.. lines.Select(GherkinLine)];

    /// <summary>A block comment carries over from line to line, so the lines are coloured in order.</summary>
    public static IReadOnlyList<IReadOnlyList<Token>> CSharp(IReadOnlyList<string> lines)
    {
        var inBlock = false;
        var result = new List<IReadOnlyList<Token>>(lines.Count);
        foreach (var line in lines)
        {
            result.Add(CSharpLine(line, ref inBlock));
        }

        return result;
    }

    private static List<Token> GherkinLine(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.StartsWith('#'))
        {
            return [new("tok-cm", line)];
        }

        if (trimmed.StartsWith('@'))
        {
            return [new("tok-tag", line)];
        }

        if (trimmed.StartsWith('|'))
        {
            return [new("tok-table", line)];
        }

        var tokens = new List<Token>();
        var rest = line;
        var keyword = GherkinKeyword().Match(rest);
        if (keyword.Success)
        {
            tokens.Add(new(null, keyword.Groups[1].Value));
            tokens.Add(new("tok-kw", keyword.Groups[2].Value));
            rest = rest[keyword.Length..];
        }

        // <[^<>]+> rather than <[^>]+>: on a line of unclosed "<" the looser one rescans to the end from each.
        foreach (var part in GherkinArgument().Split(rest))
        {
            if (part.Length > 0)
            {
                tokens.Add(new(part[0] == '"' ? "tok-str" : part[0] == '<' ? "tok-num" : null, part));
            }
        }

        return tokens;
    }

    private static List<Token> CSharpLine(string line, ref bool inBlock)
    {
        var tokens = new List<Token>();
        var plain = new System.Text.StringBuilder();

        // Runs of plain characters are joined into one token rather than one per character.
        void Push(string? cls, string text)
        {
            if (cls is null)
            {
                plain.Append(text);
                return;
            }

            if (plain.Length > 0)
            {
                tokens.Add(new(null, plain.ToString()));
                plain.Clear();
            }

            tokens.Add(new(cls, text));
        }

        var i = 0;
        while (i < line.Length)
        {
            if (inBlock)
            {
                var end = line.IndexOf("*/", i, StringComparison.Ordinal);
                var stop = end < 0 ? line.Length : end + 2;
                Push("tok-cm", line[i..stop]);
                i = stop;
                inBlock = end < 0;
                continue;
            }

            if (string.CompareOrdinal(line, i, "//", 0, 2) == 0)
            {
                Push("tok-cm", line[i..]);
                break;
            }

            if (string.CompareOrdinal(line, i, "/*", 0, 2) == 0)
            {
                inBlock = true;
                continue;
            }

            // Matched at i rather than on the rest of the line: slicing for every token made a long
            // line of punctuation quadratic, and a source file can be a megabyte on one line.
            if (Match(StringLiteral(), line, i) is { } str)
            {
                Push("tok-str", str);
                i += str.Length;
            }
            else if (line[i] == '[' && Match(AttributeStart(), line, i) is not null && Match(Attribute(), line, i) is { } attribute)
            {
                Push("tok-attr", attribute);
                i += attribute.Length;
            }
            else if (Match(Word(), line, i) is { } word)
            {
                Push(CSharpKeywords.Contains(word) ? "tok-kw" : null, word);
                i += word.Length;
            }
            else if (Match(Number(), line, i) is { } number)
            {
                Push("tok-num", number);
                i += number.Length;
            }
            else
            {
                Push(null, line[i].ToString());
                i++;
            }
        }

        if (plain.Length > 0)
        {
            tokens.Add(new(null, plain.ToString()));
        }

        return tokens;
    }

    private static string? Match(Regex regex, string line, int at) =>
        regex.Match(line, at) is { Success: true } m && m.Index == at && m.Length > 0 ? m.Value : null;

    [GeneratedRegex(@"^(\s*)(Feature:|Rule:|Background:|Scenario Outline:|Scenario Template:|Scenario:|Example:|Examples:|Given |When |Then |And |But |\* )")]
    private static partial Regex GherkinKeyword();

    [GeneratedRegex(@"(""[^""]*""|<[^<>]+>)")]
    private static partial Regex GherkinArgument();

    [GeneratedRegex(@"\G(?:\$?@?""(?:[^""\\]|\\.|"""")*""?|'(?:[^'\\]|\\.)*'?)")]
    private static partial Regex StringLiteral();

    [GeneratedRegex(@"\G\[\s*[A-Z]\w*")]
    private static partial Regex AttributeStart();

    [GeneratedRegex(@"\G\[[^\]]*\]?")]
    private static partial Regex Attribute();

    [GeneratedRegex(@"\G[A-Za-z_]\w*")]
    private static partial Regex Word();

    [GeneratedRegex(@"\G\d[\d_.]*[a-zA-Z]*")]
    private static partial Regex Number();
}

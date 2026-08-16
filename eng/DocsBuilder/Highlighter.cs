using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Precept.DocsBuilder;

/// <summary>
/// Colours fenced code blocks while the site is generated, so a page needs no highlighting library
/// and no script to become readable. It tokenises just enough to be useful — comments, strings,
/// keywords, numbers — and leaves an unrecognised language plain rather than guessing at it.
/// </summary>
internal static class Highlighter
{
    private const RegexOptions Options =
        RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.CultureInvariant;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private const string CSharpKeywords =
        "abstract|as|async|await|base|bool|break|byte|case|catch|char|checked|class|const|continue|" +
        "decimal|default|delegate|do|double|dynamic|else|enum|event|explicit|extern|false|finally|" +
        "fixed|float|for|foreach|get|global|goto|if|implicit|in|init|int|interface|internal|is|lock|" +
        "long|namespace|new|null|object|operator|out|override|params|private|protected|public|" +
        "readonly|record|ref|required|return|sealed|set|short|sizeof|stackalloc|static|string|" +
        "struct|switch|this|throw|true|try|typeof|uint|ulong|ushort|using|var|virtual|void|when|" +
        "where|while|yield";

    private static readonly Dictionary<string, Regex> Grammars = new(StringComparer.OrdinalIgnoreCase)
    {
        ["csharp"] = new Regex(
            """
            (?<comment>//[^\n]*|/\*.*?\*/)
            |(?<str>@"(?:[^"]|"")*"|\$?"(?:[^"\\\n]|\\.)*"|'(?:[^'\\\n]|\\.)*')
            |(?<attr>^[ \t]*\[[A-Z][^\]\n]*\])
            |(?<keyword>\b(?:KEYWORDS)\b)
            |(?<number>\b\d[\d_]*(?:\.\d+)?[mMdDfFlLuU]*\b)
            """.Replace("KEYWORDS", CSharpKeywords, StringComparison.Ordinal),
            Options | RegexOptions.IgnorePatternWhitespace,
            Timeout),

        ["json"] = new Regex(
            """
            (?<comment>//[^\n]*)
            |(?<key>"(?:[^"\\\n]|\\.)*")(?=\s*:)
            |(?<str>"(?:[^"\\\n]|\\.)*")
            |(?<keyword>\b(?:true|false|null)\b)
            |(?<number>-?\b\d+(?:\.\d+)?\b)
            """,
            Options | RegexOptions.IgnorePatternWhitespace,
            Timeout),

        ["xml"] = new Regex(
            """
            (?<comment><!--.*?-->)
            |(?<str>"[^"\n]*")
            |(?<keyword></?[A-Za-z_][\w.:-]*|/?>)
            """,
            Options | RegexOptions.IgnorePatternWhitespace,
            Timeout),

        ["yaml"] = new Regex(
            """
            (?<comment>\#[^\n]*)
            |(?<str>'[^'\n]*'|"[^"\n]*")
            |(?<key>^[ \t]*-?[ \t]*[\w.$-]+(?=\s*:))
            |(?<number>\b\d+(?:\.\d+)?\b)
            """,
            Options | RegexOptions.IgnorePatternWhitespace,
            Timeout),

        ["bash"] = new Regex(
            """
            (?<comment>\#[^\n]*)
            |(?<str>'[^'\n]*'|"(?:[^"\\\n]|\\.)*")
            |(?<keyword>^[ \t]*(?:dotnet|pwsh|npm|npx|git|cd|export|curl|docker|sudo)\b)
            |(?<attr>(?<=\s)--?[A-Za-z][\w-]*)
            """,
            Options | RegexOptions.IgnorePatternWhitespace,
            Timeout),

        ["gherkin"] = new Regex(
            """
            (?<comment>^[ \t]*\#[^\n]*)
            |(?<keyword>^[ \t]*(?:Feature|Background|Rule|Scenario\ Outline|Scenario\ Template|Scenario|Examples|Given|When|Then|And|But)\b:?)
            |(?<attr>@[\w:.-]+)
            |(?<str>"[^"\n]*")
            |(?<number><[^>\n]+>)
            """,
            Options | RegexOptions.IgnorePatternWhitespace,
            Timeout),
    };

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cs"] = "csharp",
        ["c#"] = "csharp",
        ["jsonc"] = "json",
        ["sh"] = "bash",
        ["shell"] = "bash",
        ["console"] = "bash",
        ["yml"] = "yaml",
        ["msbuild"] = "xml",
        ["feature"] = "gherkin",
    };

    /// <summary>
    /// Returns HTML-escaped <paramref name="code"/> with token spans, or plain escaped text when
    /// the language is unknown.
    /// </summary>
    public static string Highlight(string code, string? language)
    {
        if (language is null)
        {
            return WebUtility.HtmlEncode(code);
        }

        var name = Aliases.TryGetValue(language, out var alias) ? alias : language;
        if (!Grammars.TryGetValue(name, out var grammar))
        {
            return WebUtility.HtmlEncode(code);
        }

        var html = new StringBuilder(code.Length + 64);
        var position = 0;

        foreach (Match match in grammar.Matches(code))
        {
            var group = match.Groups.Keys.FirstOrDefault(k => !char.IsDigit(k[0]) && match.Groups[k].Success);
            if (group is null)
            {
                continue;
            }

            html.Append(WebUtility.HtmlEncode(code[position..match.Index]));
            html.Append("<span class=\"tok-").Append(group).Append("\">")
                .Append(WebUtility.HtmlEncode(match.Value))
                .Append("</span>");

            position = match.Index + match.Length;
        }

        html.Append(WebUtility.HtmlEncode(code[position..]));
        return html.ToString();
    }
}

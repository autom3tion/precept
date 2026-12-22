namespace Precept.DocsBuilder;

/// <summary>
/// Makes the plain Markdown copy of a page that is published beside it, for a coding agent to read
/// instead of the HTML.
/// </summary>
internal static partial class MarkdownCopy
{
    /// <summary>
    /// Points links between pages at their copies and drops the marks only this builder reads. A
    /// relative link needs nothing, because every copy lands in one folder under the page's name.
    /// </summary>
    public static string Create(string markdown, string baseUrl)
    {
        var absolute = new Regex(Regex.Escape(baseUrl) + @"/(?<page>[\w.-]+)\.html\b");
        var copy = new StringBuilder(markdown.Length);
        string? fence = null;

        foreach (var line in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            var mark = Fence().Match(line);

            if (fence is not null)
            {
                // Only a fence of the same character, at least as long and with nothing after it,
                // closes the block. A page that shows Markdown has shorter ones inside.
                if (mark.Success && mark.Groups["info"].Value.Trim().Length == 0
                    && mark.Groups["mark"].Value.StartsWith(fence, StringComparison.Ordinal))
                {
                    fence = null;
                }

                copy.Append(line).Append('\n');
                continue;
            }

            if (mark.Success)
            {
                fence = mark.Groups["mark"].Value;
                copy.Append(line).Append('\n');
                continue;
            }

            if (GeneratedMarker().IsMatch(line))
            {
                continue;
            }

            var text = HeadingId().Replace(line, string.Empty);
            text = absolute.Replace(text, $"{baseUrl}/${{page}}.md");
            copy.Append(RelativeHref().Replace(text, "href=\"${page}.md")).Append('\n');
        }

        // Splitting gives one piece more than there are line endings.
        copy.Length--;
        return copy.ToString();
    }

    [GeneratedRegex(@"^\s*(?<mark>`{3,}|~{3,})(?<info>[^`]*)$")]
    private static partial Regex Fence();

    [GeneratedRegex(@"^\s*<!-- /?generated\b.*-->\s*$")]
    private static partial Regex GeneratedMarker();

    [GeneratedRegex(@"(?<=^#{1,6} .*)\s*\{#[\w.-]+\}\s*$")]
    private static partial Regex HeadingId();

    [GeneratedRegex("href=\"(?<page>[\\w.-]+)\\.html\\b")]
    private static partial Regex RelativeHref();
}

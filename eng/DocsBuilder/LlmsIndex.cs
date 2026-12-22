namespace Precept.DocsBuilder;

/// <summary>
/// Writes <c>llms.txt</c>: every page of the site by group, with what it answers, for a coding agent
/// to choose from. The format is the one described at https://llmstxt.org.
/// </summary>
internal static class LlmsIndex
{
    public const string FileName = "llms.txt";

    public static string Create(Nav nav, IReadOnlyList<Page> pages)
    {
        var text = new StringBuilder($"# {nav.Title}\n\n> {nav.Tagline}\n");

        foreach (var group in nav.Groups)
        {
            text.Append($"\n## {group.Name}\n\n");

            foreach (var page in pages.Where(page => page.Group == group.Name))
            {
                // Full addresses, because an agent is given this file on its own.
                text.Append($"- [{page.Title}]({nav.BaseUrl}/{page.Slug}.md): {page.Summary}\n");
            }
        }

        return text.ToString();
    }
}

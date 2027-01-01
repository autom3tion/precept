namespace Precept.DocsBuilder;

internal sealed record NavGroup(string Name, IReadOnlyList<string> Pages);

internal sealed record Nav(
    string Title,
    string Tagline,
    string BaseUrl,
    IReadOnlyList<NavGroup> Groups,
    IReadOnlyDictionary<string, string> Files,
    IReadOnlyDictionary<string, string>? Summaries,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? Moved);

internal sealed record Heading(string Id, string Text, int Level);

internal sealed class Page
{
    public required string Source { get; init; }
    public required string Slug { get; init; }
    public required string Url { get; init; }
    public required string Title { get; init; }
    public required string Group { get; init; }
    public required string Summary { get; init; }
    public required string Markdown { get; init; }
    public required MarkdownDocument Document { get; init; }
    public List<Heading> Headings { get; } = [];
    public string Html { get; set; } = string.Empty;

    /// <summary>
    /// Kept apart from <see cref="Html"/>, so neither search nor the table of contents offers a
    /// place that only points at another one.
    /// </summary>
    public string MovedHtml { get; set; } = string.Empty;
}

/// <summary>
/// Turns <c>docs/site</c> into a static site. Every internal link is resolved against the pages and
/// their headings and a broken one fails the build — the failure mode a hand-split document has is
/// a link that still points at a heading that moved, and nothing else would catch it.
/// </summary>
internal sealed class SiteBuilder(string root, string input, string output, string theme)
{
    private readonly List<string> _problems = [];

    public IReadOnlyList<string> Problems => _problems;

    public int PageCount { get; private set; }

    public int Build()
    {
        var nav = LoadNav();
        var pipeline = new MarkdownPipelineBuilder()
            .UseAdvancedExtensions()
            .UseAutoIdentifiers(AutoIdentifierOptions.GitHub)
            .Build();

        var pages = LoadPages(nav, pipeline);
        var byUrl = pages.ToDictionary(p => p.Url, StringComparer.OrdinalIgnoreCase);

        foreach (var page in pages)
        {
            RewriteLinks(page, byUrl, nav);
            page.Html = Render(page, pipeline);
        }

        foreach (var page in pages)
        {
            ValidateRendered(page, byUrl, nav);
        }

        ForwardMovedHeadings(nav, byUrl);

        Directory.CreateDirectory(output);
        var template = File.ReadAllText(Path.Combine(theme, "page.html"));
        var version = ReadVersion();

        for (var i = 0; i < pages.Count; i++)
        {
            WritePage(template, nav, pages, i, version);
        }

        // Without this GitHub Pages runs the output through Jekyll, which skips anything whose name
        // starts with an underscore and rewrites what it does not skip.
        File.WriteAllText(Path.Combine(output, ".nojekyll"), string.Empty);

        WriteSearchIndex(pages);
        WriteForAgents(nav, pages);
        CopyTheme();
        CopyImages();
        CopyFiles(nav);

        PageCount = pages.Count;
        return _problems.Count;
    }

    private Nav LoadNav()
    {
        var path = Path.Combine(input, "nav.json");
        var nav = JsonSerializer.Deserialize<Nav>(
            File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        return nav ?? throw new InvalidOperationException($"{path} is empty.");
    }

    private List<Page> LoadPages(Nav nav, MarkdownPipeline pipeline)
    {
        var pages = new List<Page>();

        foreach (var group in nav.Groups)
        {
            foreach (var file in group.Pages)
            {
                var source = Path.Combine(input, file);
                if (!File.Exists(source))
                {
                    _problems.Add($"nav.json lists {file}, which does not exist");
                    continue;
                }

                var markdown = File.ReadAllText(source);
                var document = Markdig.Markdown.Parse(markdown, pipeline);
                var slug = Path.GetFileNameWithoutExtension(file);
                var page = new Page
                {
                    Source = source,
                    Slug = slug,
                    Url = slug + ".html",
                    Title = FirstHeading(document) ?? slug,
                    Group = group.Name,
                    Summary = Summary(nav, file),
                    Markdown = markdown,
                    Document = document,
                };

                foreach (var heading in document.Descendants<HeadingBlock>())
                {
                    var id = heading.GetAttributes().Id;
                    if (id is not null)
                    {
                        page.Headings.Add(new Heading(id, Flatten(heading.Inline), heading.Level));
                    }
                }

                pages.Add(page);
            }
        }

        var listed = pages.Select(p => Path.GetFileName(p.Source)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(input, "*.md"))
        {
            if (!listed.Contains(Path.GetFileName(file)))
            {
                _problems.Add($"{Path.GetFileName(file)} is not listed in nav.json, so it would not be reachable");
            }
        }

        foreach (var file in nav.Summaries?.Keys.Where(file => !listed.Contains(file)) ?? [])
        {
            _problems.Add($"nav.json has a summary for {file}, which is not a page of the site");
        }

        return pages;
    }

    /// <summary>
    /// Written by hand in nav.json rather than taken from the page: several pages open with a code
    /// sample, or with a sentence that means nothing away from its heading.
    /// </summary>
    private string Summary(Nav nav, string file)
    {
        var name = Path.GetFileName(file);

        if (nav.Summaries?.GetValueOrDefault(name) is { } summary && !string.IsNullOrWhiteSpace(summary))
        {
            return summary;
        }

        _problems.Add($"{name} has no summary in nav.json, so llms.txt could not say what it is for");
        return string.Empty;
    }

    private void RewriteLinks(Page page, Dictionary<string, Page> byUrl, Nav nav)
    {
        foreach (var link in page.Document.Descendants<LinkInline>())
        {
            var url = link.Url;
            if (string.IsNullOrEmpty(url) || link.IsImage)
            {
                continue;
            }

            var original = url;

            // A package stub is read on nuget.org as well as here, so it links to the site by its
            // full address. Folding that back to a relative link is what puts it under the same
            // validation as everything else — a stub is exactly where a stale link survives longest.
            if (url.StartsWith(nav.BaseUrl, StringComparison.OrdinalIgnoreCase))
            {
                url = url[nav.BaseUrl.Length..].TrimStart('/');
                url = url.Length == 0 || url[0] == '#' ? "index.html" + url : url;
            }
            else if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var hash = url.IndexOf('#', StringComparison.Ordinal);
            var target = hash < 0 ? url : url[..hash];
            var anchor = hash < 0 ? null : url[(hash + 1)..];

            if (target.Length == 0)
            {
                Check(page, page, anchor, original);
                continue;
            }

            if (target == LlmsIndex.FileName || nav.Files.ContainsKey(target))
            {
                continue;
            }

            if (Path.GetExtension(target) is not (".md" or ".html"))
            {
                _problems.Add($"{page.Slug}: '{original}' does not point at a page of the site");
                continue;
            }

            var rewritten = Path.GetFileNameWithoutExtension(target) + ".html";
            if (!byUrl.TryGetValue(rewritten, out var destination))
            {
                _problems.Add($"{page.Slug}: '{original}' points at a page that is not in the site");
                continue;
            }

            Check(page, destination, anchor, original);
            link.Url = anchor is null ? rewritten : rewritten + "#" + anchor;
        }
    }

    /// <summary>
    /// Links written as raw HTML — the cards on the home page — never pass through the markdown
    /// rewriter, so they are checked against the rendered output instead. Otherwise the one kind of
    /// link the author had to spell out by hand is the one kind nothing verifies.
    /// </summary>
    private void ValidateRendered(Page page, Dictionary<string, Page> byUrl, Nav nav)
    {
        foreach (Match match in Regex.Matches(page.Html, "href=\"(?<url>[^\"]+)\""))
        {
            var url = match.Groups["url"].Value;
            if (url.Length == 0 || url[0] == '#' || url.Contains("://", StringComparison.Ordinal)
                || url.StartsWith("mailto:", StringComparison.Ordinal))
            {
                continue;
            }

            var hash = url.IndexOf('#', StringComparison.Ordinal);
            var target = hash < 0 ? url : url[..hash];

            if (target == LlmsIndex.FileName || nav.Files.ContainsKey(target))
            {
                continue;
            }

            if (!byUrl.TryGetValue(target, out var destination))
            {
                _problems.Add($"{page.Slug}: '{url}' points at a page that is not in the site");
                continue;
            }

            Check(page, destination, hash < 0 ? null : url[(hash + 1)..], url);
        }
    }

    /// <summary>
    /// The package pages of released versions link to headings by address, and nuget.org never
    /// changes them. A heading that moves to another page therefore leaves a line with its old id
    /// behind: a browser scrolls to it, and <c>site.js</c> follows it at once.
    /// </summary>
    private void ForwardMovedHeadings(Nav nav, Dictionary<string, Page> byUrl)
    {
        foreach (var (file, headings) in nav.Moved ?? new Dictionary<string, IReadOnlyDictionary<string, string>>())
        {
            if (!byUrl.TryGetValue(Path.GetFileNameWithoutExtension(file) + ".html", out var page))
            {
                _problems.Add($"nav.json moves headings of {file}, which is not a page of the site");
                continue;
            }

            var lines = new StringBuilder();
            foreach (var (id, target) in headings)
            {
                if (page.Headings.Any(h => h.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                {
                    _problems.Add($"nav.json moves {file}#{id}, but the page still has that heading");
                }
                else if (Destination(target, byUrl) is not var (to, heading))
                {
                    _problems.Add($"nav.json moves {file}#{id} to {target}, which is not a heading of the site");
                }
                else
                {
                    lines.Append($"<li id=\"{id}\"><a href=\"{to.Url}#{heading.Id}\">")
                        .Append(WebUtility.HtmlEncode(heading.Text)).Append("</a></li>\n");
                }
            }

            page.MovedHtml = $"<section class=\"moved\">\n<p>Moved from this page</p>\n<ul>\n{lines}</ul>\n</section>\n";
        }
    }

    private static (Page Page, Heading Heading)? Destination(string target, Dictionary<string, Page> byUrl) =>
        target.Split('#') is [var file, var id]
            && byUrl.TryGetValue(Path.GetFileNameWithoutExtension(file) + ".html", out var page)
            && page.Headings.FirstOrDefault(h => h.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } heading
                ? (page, heading)
                : null;

    private void Check(Page from, Page to, string? anchor, string url)
    {
        if (anchor is not null && !to.Headings.Any(h => h.Id.Equals(anchor, StringComparison.OrdinalIgnoreCase)))
        {
            _problems.Add($"{from.Slug}: '{url}' points at a heading {to.Slug} does not have");
        }
    }

    private string Render(Page page, MarkdownPipeline pipeline)
    {
        var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer);
        pipeline.Setup(renderer);
        renderer.ObjectRenderers.Replace<Markdig.Renderers.Html.CodeBlockRenderer>(new HighlightedCodeBlockRenderer(
            problem => _problems.Add($"{page.Slug}: {problem}")));
        renderer.Render(page.Document);
        writer.Flush();
        return PostProcess(writer.ToString());
    }

    /// <summary>
    /// Two things Markdig has no extension for and that are wrong to leave to a script: a wide table
    /// has to scroll inside itself rather than push the page sideways, and a heading somebody wants
    /// to link to needs a visible way to copy that link.
    /// </summary>
    private static string PostProcess(string html)
    {
        html = html
            .Replace("<table>", "<div class=\"table-wrap\"><table>", StringComparison.Ordinal)
            .Replace("</table>", "</table></div>", StringComparison.Ordinal);

        return Regex.Replace(
            html,
            """<h(?<level>[23]) id="(?<id>[^"]+)">(?<text>.*?)</h\k<level>>""",
            m => $"""<h{m.Groups["level"].Value} id="{m.Groups["id"].Value}">{m.Groups["text"].Value}<a class="anchor" href="#{m.Groups["id"].Value}" aria-label="Link to this section">#</a></h{m.Groups["level"].Value}>""",
            RegexOptions.Singleline);
    }

    private void WritePage(string template, Nav nav, List<Page> pages, int index, string version)
    {
        var page = pages[index];
        var html = template
            .Replace("{{site-title}}", WebUtility.HtmlEncode(nav.Title), StringComparison.Ordinal)
            .Replace("{{tagline}}", WebUtility.HtmlEncode(nav.Tagline), StringComparison.Ordinal)
            .Replace("{{version}}", WebUtility.HtmlEncode(version), StringComparison.Ordinal)
            .Replace("{{title}}", WebUtility.HtmlEncode(page.Title), StringComparison.Ordinal)
            .Replace("{{slug}}", page.Slug, StringComparison.Ordinal)
            .Replace("{{nav}}", BuildNav(nav, pages, page), StringComparison.Ordinal)
            .Replace("{{toc}}", BuildToc(page), StringComparison.Ordinal)
            .Replace("{{pager}}", BuildPager(pages, index), StringComparison.Ordinal)
            .Replace("{{content}}", page.Html + page.MovedHtml, StringComparison.Ordinal)
            .Replace("{{year}}", DateTime.UtcNow.Year.ToString(), StringComparison.Ordinal);

        File.WriteAllText(Path.Combine(output, page.Url), html);
    }

    private static string BuildNav(Nav nav, List<Page> pages, Page current)
    {
        var html = new StringBuilder();

        foreach (var group in nav.Groups)
        {
            html.Append("<p class=\"nav-group\">").Append(WebUtility.HtmlEncode(group.Name)).Append("</p>\n<ul>\n");

            foreach (var page in pages.Where(p => p.Group == group.Name))
            {
                var active = page == current ? " class=\"active\"" : string.Empty;
                html.Append("<li><a href=\"").Append(page.Url).Append('"').Append(active).Append('>')
                    .Append(WebUtility.HtmlEncode(page.Title)).Append("</a></li>\n");
            }

            html.Append("</ul>\n");
        }

        return html.ToString();
    }

    private static string BuildToc(Page page)
    {
        var headings = page.Headings.Where(h => h.Level == 2).ToList();
        if (headings.Count < 2)
        {
            return string.Empty;
        }

        var html = new StringBuilder("<p class=\"toc-title\">On this page</p>\n<ul>\n");
        foreach (var heading in headings)
        {
            html.Append("<li><a href=\"#").Append(heading.Id).Append("\">")
                .Append(WebUtility.HtmlEncode(heading.Text)).Append("</a></li>\n");
        }

        return html.Append("</ul>").ToString();
    }

    private static string BuildPager(List<Page> pages, int index)
    {
        var html = new StringBuilder();

        if (index > 0)
        {
            html.Append("<a class=\"prev\" href=\"").Append(pages[index - 1].Url).Append("\"><span>Previous</span>")
                .Append(WebUtility.HtmlEncode(pages[index - 1].Title)).Append("</a>");
        }

        if (index < pages.Count - 1)
        {
            html.Append("<a class=\"next\" href=\"").Append(pages[index + 1].Url).Append("\"><span>Next</span>")
                .Append(WebUtility.HtmlEncode(pages[index + 1].Title)).Append("</a>");
        }

        return html.ToString();
    }

    private void WriteSearchIndex(List<Page> pages)
    {
        var entries = pages.Select(p => new
        {
            url = p.Url,
            title = p.Title,
            group = p.Group,
            headings = p.Headings.Where(h => h.Level is 2 or 3).Select(h => new { id = h.Id, text = h.Text }).ToArray(),
            text = PlainText(p.Html),
        });

        File.WriteAllText(
            Path.Combine(output, "search-index.json"),
            JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = false }));
    }

    private void WriteForAgents(Nav nav, List<Page> pages)
    {
        foreach (var page in pages)
        {
            File.WriteAllText(
                Path.Combine(output, page.Slug + ".md"),
                MarkdownCopy.Create(page.Markdown, nav.BaseUrl));
        }

        File.WriteAllText(Path.Combine(output, LlmsIndex.FileName), LlmsIndex.Create(nav, pages));
    }

    private void CopyTheme()
    {
        foreach (var file in Directory.EnumerateFiles(theme))
        {
            if (Path.GetFileName(file) != "page.html")
            {
                File.Copy(file, Path.Combine(output, Path.GetFileName(file)), overwrite: true);
            }
        }
    }

    /// <summary>
    /// Files a page links to rather than renders — the pipeline YAML the CI page tells a reader to
    /// copy. They are declared in nav.json so a link to one is checked like any other.
    /// </summary>
    private void CopyFiles(Nav nav)
    {
        foreach (var (destination, source) in nav.Files)
        {
            var path = Path.Combine(output, destination);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(Path.Combine(input, source), path, overwrite: true);
        }
    }

    private void CopyImages()
    {
        var assets = Path.Combine(output, "assets");
        Directory.CreateDirectory(assets);

        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "assets")))
        {
            File.Copy(file, Path.Combine(assets, Path.GetFileName(file)), overwrite: true);
        }
    }

    private string ReadVersion()
    {
        var props = File.ReadAllText(Path.Combine(root, "Directory.Build.props"));
        var match = Regex.Match(props, "<VersionPrefix>([^<]+)</VersionPrefix>");
        return match.Success ? match.Groups[1].Value : "0.0.0";
    }

    private static string? FirstHeading(MarkdownDocument document) =>
        document.Descendants<HeadingBlock>().FirstOrDefault(h => h.Level == 1) is { } heading
            ? Flatten(heading.Inline)
            : null;

    private static string Flatten(ContainerInline? inline)
    {
        if (inline is null)
        {
            return string.Empty;
        }

        var text = new StringBuilder();
        foreach (var descendant in inline.Descendants())
        {
            switch (descendant)
            {
                case LiteralInline literal:
                    text.Append(literal.Content.ToString());
                    break;
                case CodeInline code:
                    text.Append(code.Content);
                    break;
            }
        }

        return text.ToString();
    }

    private static string PlainText(string html)
    {
        var text = Regex.Replace(html, "<[^>]+>", " ");
        text = WebUtility.HtmlDecode(text);
        return Regex.Replace(text, @"\s+", " ").Trim();
    }
}

/// <summary>
/// Renders a fenced block through <see cref="Highlighter"/> instead of escaping it plain, and a
/// <c>mermaid</c> one as a <see cref="Diagram"/>.
/// </summary>
internal sealed class HighlightedCodeBlockRenderer(Action<string> report) : HtmlObjectRenderer<CodeBlock>
{
    protected override void Write(HtmlRenderer renderer, CodeBlock obj)
    {
        var language = (obj as FencedCodeBlock)?.Info;
        var code = new StringBuilder();

        for (var i = 0; i < obj.Lines.Count; i++)
        {
            code.AppendLine(obj.Lines.Lines[i].Slice.ToString());
        }

        if (language == "mermaid")
        {
            try
            {
                // Focusable, so a diagram wider than the page can be scrolled from the keyboard.
                renderer.Write("<div class=\"diagram\" tabindex=\"0\">").Write(Diagram.Render(code.ToString())).Write("</div>\n");
            }
            catch (FormatException problem)
            {
                report(problem.Message);
            }

            return;
        }

        renderer.Write("<pre");
        if (!string.IsNullOrEmpty(language))
        {
            renderer.Write(" data-lang=\"").Write(WebUtility.HtmlEncode(language)).Write('"');
        }

        renderer.Write("><code>");
        renderer.Write(Highlighter.Highlight(code.ToString().TrimEnd('\n', '\r'), language));
        renderer.Write("</code></pre>\n");
    }
}

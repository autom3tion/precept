namespace Precept.Tests;

/// <summary>
/// Covers what the documentation site publishes for a coding agent: a Markdown copy of every page,
/// and <c>llms.txt</c>, the list an agent starts from.
/// </summary>
/// <remarks>
/// Nobody looks at these files, so a mistake in one is not noticed the way a broken page is. The
/// worst would be a code sample changed on the way: an agent copies it as it stands.
/// </remarks>
[TestSuite("Documentation for agents")]
[TestCategory("unit")]
public sealed class DocsBuilderTests : IDisposable
{
    private const string BaseUrl = "https://example.test/docs";

    private readonly string _root = Directory.CreateTempSubdirectory("precept-docs").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [TestCase("[a](https://example.test/docs/filtering.html#x)", "[a](https://example.test/docs/filtering.md#x)")]
    [TestCase("[a](https://example.test/docs/Precept.Web.html)", "[a](https://example.test/docs/Precept.Web.md)")]
    [TestCase("<a href=\"installing.html\">", "<a href=\"installing.md\">")]
    [TestCase("<a href=\"installing.html#top\">", "<a href=\"installing.md#top\">")]
    [TestCase("[b](filtering.md)", "[b](filtering.md)")]
    [TestCase("[c](azure-pipelines.yml)", "[c](azure-pipelines.yml)")]
    [TestCase("[d](https://example.com/page.html)", "[d](https://example.com/page.html)")]
    [TestCase("<a href=\"https://example.com/page.html\">", "<a href=\"https://example.com/page.html\">")]
    public void CopyLinksToMarkdown(string line, string expected) =>
        Check.Equal(expected, MarkdownCopy.Create(line, BaseUrl), "only a link to a page of the site changes");

    [Test("A copy has none of the marks that only the builder reads")]
    public void CopyDropsWhatOnlyTheBuilderReads() =>
        Check.Equal(
            "Before\n\n## 0.16.0\n\nAfter\n",
            MarkdownCopy.Create(
                "Before\n<!-- generated: releases -->\n\n## 0.16.0 {#v0-16-0}\n\nAfter\n<!-- /generated: releases -->\n",
                BaseUrl),
            "a heading loses its id and the markers go");

    [TestCase("```", "```")]
    [TestCase("````", "````")]
    [TestCase("  ```", "  ```")]
    [TestCase("~~~", "~~~")]
    public void CopyLeavesCodeAlone(string open, string close)
    {
        var page =
            $"{open}markdown\n## 0.16.0 {{#v0-16-0}}\n<!-- generated: releases -->\n" +
            $"[a](https://example.test/docs/filtering.html)\n<a href=\"installing.html\">\n{close}\n";

        Check.Equal(page, MarkdownCopy.Create(page, BaseUrl), "a sample is copied as it was written");
    }

    [Test("A shorter fence inside a sample does not end it, and what follows the sample is a page again")]
    public void CopyKnowsWhereCodeEnds() =>
        Check.Equal(
            "````\n```\n[a](https://example.test/docs/a.html)\n````\n[a](https://example.test/docs/a.md)\n",
            MarkdownCopy.Create(
                "````\n```\n[a](https://example.test/docs/a.html)\n````\n[a](https://example.test/docs/a.html)\n",
                BaseUrl),
            "only the longer fence closes the block");

    [Test("A build writes a copy of each page, and an index of them in the order of the sidebar")]
    public void BuildWritesACopyOfEachPageAndTheIndex()
    {
        var builder = Site("""{ "one.md": "What one says.", "two.md": "What two says." }""");

        Check.Equal(0, builder.Build(), string.Join("; ", builder.Problems));

        Check.True(File.Exists(Output("one.html")) && File.Exists(Output("two.html")), "the pages are there");
        Check.Equal("# Page one\n\nSee [two](two.md).\n", File.ReadAllText(Output("one.md")), "the copy");
        Check.Contains("href=\"two.md\"", File.ReadAllText(Output("two.html")), "a page names its copy");
        Check.Equal(
            """
            # Precept

            > A tagline.

            ## First

            - [Page one](https://example.test/docs/one.md): What one says.

            ## Second

            - [Page two](https://example.test/docs/two.md): What two says.

            """.ReplaceLineEndings("\n"),
            File.ReadAllText(Output("llms.txt")),
            "the index");
    }

    [TestCase("""{ "one.md": "What one says." }""", "two.md")]
    [TestCase("""{ "one.md": "What one says.", "two.md": " " }""", "two.md")]
    [TestCase("""{ "one.md": "One.", "two.md": "Two.", "gone.md": "Gone." }""", "gone.md")]
    public void SummariesAndPagesHaveToMatch(string summaries, string named)
    {
        var builder = Site(summaries);

        Check.Equal(1, builder.Build(), "the build fails");
        Check.Contains(named, builder.Problems[0], "the problem names the page");
    }

    [Test("A heading that moved leaves a line behind, which leads to its new place")]
    public void MovedHeadingLeadsToItsNewPlace()
    {
        var builder = Site(BothSummaries, moved: """{ "one.md": { "old": "two.md#new-place" } }""");

        Check.Equal(0, builder.Build(), string.Join("; ", builder.Problems));

        Check.Contains(
            """<li id="old"><a href="two.html#new-place">New place</a></li>""",
            File.ReadAllText(Output("one.html")),
            "the old address still leads somewhere");
        Check.False(
            File.ReadAllText(Output("search-index.json")).Contains("Moved from this page", StringComparison.Ordinal),
            "search finds the text where it is now");
    }

    [TestCase("""{ "one.md": { "old": "gone.md#new-place" } }""", "gone.md")]
    [TestCase("""{ "one.md": { "old": "two.md#nowhere" } }""", "nowhere")]
    [TestCase("""{ "one.md": { "old": "two.md" } }""", "two.md")]
    [TestCase("""{ "one.md": { "page-one": "two.md#new-place" } }""", "page-one")]
    [TestCase("""{ "gone.md": { "old": "two.md#new-place" } }""", "gone.md")]
    public void MovedHeadingsAreChecked(string moved, string named)
    {
        var builder = Site(BothSummaries, moved);

        Check.Equal(1, builder.Build(), "the build fails");
        Check.Contains(named, builder.Problems[0], "the problem names the entry");
    }

    [Test("A page of the site links to where a heading is now, not to where it was")]
    public void OwnLinksDoNotUseAMovedHeading()
    {
        var builder = Site(
            BothSummaries, moved: """{ "one.md": { "old": "two.md#new-place" } }""", more: "[Late](one.md#old)");

        Check.True(builder.Build() > 0, "the build fails");
        Check.Contains("one.md#old", builder.Problems[0], "the problem names the link");
    }

    [Test("Search finds a word at the end of a long page")]
    public void SearchFindsTheEndOfALongPage()
    {
        Site(BothSummaries, more: string.Concat(Enumerable.Repeat("horse ", 2000)) + "zebra").Build();

        Check.Contains("zebra", File.ReadAllText(Output("search-index.json")), "the whole page is searched");
    }

    [Test("A page can link to the index for agents without writing its full address")]
    public void ARelativeLinkToTheIndexIsValid()
    {
        var builder = Site(BothSummaries, more: "[The index](llms.txt)");

        Check.Equal(0, builder.Build(), string.Join("; ", builder.Problems));
    }

    [Test("A diagram is drawn on the page, and its source stays in the copy for agents")]
    public void ADiagramIsDrawn()
    {
        const string diagram = """
            ```mermaid
            flowchart TD
                accTitle: A run & its record
                run["<b>The run</b><br/>List&lt;T&gt;"]
                record[("<b>The record</b>")]
                page["<b>The page</b>"]
                run -->|"writes"| record --> page
                run --> page
            ```
            """;
        var builder = Site(BothSummaries, more: diagram);

        Check.Equal(0, builder.Build(), string.Join("; ", builder.Problems));

        var html = File.ReadAllText(Output("two.html"));
        Check.True(html.Contains("aria-label=\"A run &amp; its record\"", StringComparison.Ordinal), "the title is there");
        Check.True(html.Contains(">List&lt;T&gt;</text>", StringComparison.Ordinal), "text is escaped once");
        Check.True(html.Contains(">writes</text>", StringComparison.Ordinal), "a label is drawn");
        Check.Equal(3, html.Split("class=\"d-head\"").Length - 1, "every arrow has one head");
        Check.False(html.Contains("flowchart", StringComparison.Ordinal), "the source is not shown");
        Check.True(
            File.ReadAllText(Output("two.md")).Contains("run -->|\"writes\"| record --> page", StringComparison.Ordinal),
            "an agent gets the source");
    }

    [TestCase("graph LR", "flowchart TD")]
    [TestCase("flowchart TD\na[\"A\"]", "accTitle")]
    [TestCase("flowchart TD\naccTitle: T\na[\"A\"]\nsubgraph s", "subgraph s")]
    [TestCase("flowchart TD\naccTitle: T\na[\"A\"]\na --> b", "'b'")]
    [TestCase("flowchart TD\naccTitle: T\na[\"<i>A</i>\"]", "<i>A</i>")]
    [TestCase("flowchart TD\naccTitle: T\na[\"A\"]\nb[\"B\"]\na --> b --> a", "circle")]
    public void ADiagramThatCannotBeDrawnFailsTheBuild(string source, string expected)
    {
        var builder = Site(BothSummaries, more: $"```mermaid\n{source}\n```");

        Check.Equal(1, builder.Build(), string.Join("; ", builder.Problems));
        Check.True(builder.Problems[0].StartsWith("two: ", StringComparison.Ordinal), "the page is named");
        Check.True(builder.Problems[0].Contains(expected, StringComparison.Ordinal), builder.Problems[0]);
    }

    private const string BothSummaries = """{ "one.md": "One.", "two.md": "Two." }""";

    private string Output(string file) => Path.Combine(_root, "output", file);

    private SiteBuilder Site(string summaries, string moved = "{}", string more = "")
    {
        Write("Directory.Build.props", "<Project><VersionPrefix>1.2.3</VersionPrefix></Project>");
        Write("assets/logo.svg", "<svg/>");
        Write("theme/page.html", """<head><link rel="alternate" href="{{slug}}.md"></head>{{content}}""");
        Write("input/one.md", "# Page one\n\nSee [two](two.md).\n");
        Write("input/two.md", $"# Page two\n\n[The index]({BaseUrl}/llms.txt).\n\n## New place\n\n{more}\n");
        Write("input/nav.json", $$"""
            {
              "title": "Precept", "tagline": "A tagline.", "baseUrl": "{{BaseUrl}}", "files": {},
              "groups": [ { "name": "First", "pages": [ "one.md" ] }, { "name": "Second", "pages": [ "two.md" ] } ],
              "summaries": {{summaries}},
              "moved": {{moved}}
            }
            """);

        return new SiteBuilder(
            _root, Path.Combine(_root, "input"), Path.Combine(_root, "output"), Path.Combine(_root, "theme"));
    }

    private void Write(string file, string content)
    {
        var path = Path.Combine(_root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}

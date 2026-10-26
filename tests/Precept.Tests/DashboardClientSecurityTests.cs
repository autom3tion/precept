using System.Text.RegularExpressions;

namespace Precept.Tests;

/// <summary>
/// The Blazor page shows test output, which can contain anything. Razor writes every value as text,
/// and these checks keep it that way: they read the page's sources and fail on any way around it.
/// </summary>
/// <remarks>
/// A source scan rather than a behavioural test, because the guarantee is an absence: no line of the
/// page may parse text as markup or run it as code, and only reading every line says so.
/// The scan reads the page's own sources. MudBlazor's are not read: the page hands it text through
/// parameters that render as text, and the one way to hand it markup is a MarkupString, which the
/// scan does catch here.
/// </remarks>
[TestSuite("Dashboard page security")]
[TestCategory("unit")]
public partial class DashboardClientSecurityTests
{
    private static readonly (string Pattern, string Why)[] Forbidden =
    [
        ("MarkupString", "renders a string as markup, bypassing Razor's encoding"),
        ("innerHTML", "parses a string as markup"),
        ("outerHTML", "parses a string as markup"),
        ("insertAdjacentHTML", "parses a string as markup"),
        ("document.write", "parses a string as markup"),
        ("eval(", "runs a string as code"),
        ("new Function", "runs a string as code"),
        ("RenderTreeBuilder.AddMarkupContent", "renders a string as markup"),
    ];

    [Test("No source of the page parses text as markup or runs it as code")]
    public void NoMarkupFromText()
    {
        var found = new List<string>();
        foreach (var file in ClientSources())
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (var (pattern, why) in Forbidden)
                {
                    if (lines[i].Contains(pattern, StringComparison.Ordinal))
                    {
                        found.Add($"{Path.GetFileName(file)}:{i + 1} uses {pattern}, which {why}");
                    }
                }
            }
        }

        Check.Equal(0, found.Count, string.Join(Environment.NewLine, found));
        Check.True(ClientSources().Any(f => f.EndsWith(".razor", StringComparison.Ordinal)), "the scan found the page's components");
    }

    [Test("The page's HTML has no inline script, style or event handler")]
    public void NoInlineCode()
    {
        var html = File.ReadAllText(Path.Combine(ClientRoot(), "wwwroot", "index.html"));

        Check.Equal(0, InlineScript().Count(html), "every script has a src: the policy allows no inline script");
        Check.Equal(0, InlineHandler().Count(html), "no on…= handler attributes");
        Check.Equal(0, InlineStyle().Count(html), "no style attributes or elements: the policy allows them for MudBlazor, and the page's own markup still has none");
    }

    // The policy allows inline styles because MudBlazor writes them. Our own components do not get to:
    // a style in markup is layout nobody can find from the stylesheet. The pattern is case-insensitive,
    // so it catches a Mud component's Style parameter as well.
    [Test("No component of the page sets an inline style")]
    public void NoInlineStyleInComponents()
    {
        var found = new List<string>();
        foreach (var file in ClientSources().Where(f => f.EndsWith(".razor", StringComparison.Ordinal)))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (InlineStyle().IsMatch(lines[i]))
                {
                    found.Add($"{Path.GetFileName(file)}:{i + 1}");
                }
            }
        }

        Check.Equal(0, found.Count, string.Join(Environment.NewLine, found));
    }

    private static IEnumerable<string> ClientSources() =>
        Directory.EnumerateFiles(ClientRoot(), "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => Path.GetExtension(f) is ".razor" or ".cs" or ".js" or ".html");

    private static string ClientRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Precept.slnx")))
            {
                return Path.Combine(dir.FullName, "src", "Precept.Dashboard.Client");
            }
        }

        throw new InvalidOperationException("These tests read the page's sources, and run from inside the repository.");
    }

    [GeneratedRegex(@"<script(?![^>]*\bsrc=)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex InlineScript();

    [GeneratedRegex(@"\son[a-z]+\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex InlineHandler();

    [GeneratedRegex(@"<style\b|\sstyle\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex InlineStyle();
}

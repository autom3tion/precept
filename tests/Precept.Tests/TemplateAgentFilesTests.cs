namespace Precept.Tests;

/// <summary>
/// The templates scaffold the <c>AGENTS.md</c> and <c>.mcp.json</c> that the documentation tells
/// everybody else to copy. Each is written out in all three places, because <c>dotnet new</c> copies
/// files and the page has to show them, so this is what keeps them the same.
/// </summary>
[TestSuite("Template agent files")]
[TestCategory("unit")]
public class TemplateAgentFilesTests
{
    [Test("Both templates carry the agent files the documentation shows")]
    public void TemplatesMatchTheDocumentation()
    {
        var root = RepositoryRoot();
        var page = Read(root, "docs/site/coding-agents.md");

        foreach (var template in new[] { "precept-web", "precept-web-reqnroll" })
        {
            var folder = $"src/Precept.Templates/templates/{template}";

            Check.Equal(FirstBlock(page, "markdown"), Read(root, $"{folder}/AGENTS.md"), $"{template}'s AGENTS.md");
            Check.Equal(FirstBlock(page, "json"), Read(root, $"{folder}/.mcp.json"), $"{template}'s .mcp.json");
        }
    }

    private static string FirstBlock(string page, string language) =>
        Regex.Match(page, $"^```{language}\n(.*?)^```$", RegexOptions.Singleline | RegexOptions.Multiline).Groups[1].Value;

    // A checkout on Windows may have either line ending.
    private static string Read(string root, string path) =>
        File.ReadAllText(Path.Combine(root, path)).ReplaceLineEndings("\n");

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);

        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Precept.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The tests do not run from inside the repository.");
    }
}

namespace Precept.Tests;

[TestSuite("Repository architecture")]
[TestCategory("unit")]
public class ArchitectureTests
{
    [Test("Core stands alone and the runner, modules and reporters depend only on Core")]
    public void LibraryDependencies()
    {
        foreach (var library in Libraries())
        {
            string[] allowed = library.Package switch
            {
                "Precept.Core" => [],
                "Precept.Screenplay" => ["Precept.Core", "Precept.Web"],
                _ => ["Precept.Core"],
            };

            foreach (var reference in library.Project.Descendants("ProjectReference"))
            {
                var target = ProjectName(reference);
                // Core packs the analyzer and Reqnroll packs the generator. Neither loads it at runtime.
                if ((string?)reference.Attribute("ReferenceOutputAssembly") == "false" &&
                    (library.Package, target) is ("Precept.Core", "Precept.Analyzers") or ("Precept.Reqnroll", "Precept.Reqnroll.Generator"))
                {
                    continue;
                }

                Check.True(allowed.Contains(target), $"{library.Package} must not reference {target}");
            }

            foreach (var reference in library.Project.Descendants("PackageReference"))
            {
                var package = (string?)reference.Attribute("Include");
                Check.False(package?.StartsWith("Precept.", StringComparison.OrdinalIgnoreCase) == true,
                    $"{library.Package} must use a project reference for {package}");
            }
        }
    }

    [Test("MCP references and lists every packable library exactly once")]
    public void ModuleCatalogue()
    {
        var libraries = Libraries().ToArray();
        var server = XDocument.Load(Path.Combine(SourceDirectory(), "Precept.Mcp", "Precept.Mcp.csproj"));
        var references = server.Descendants("ProjectReference").Select(ProjectName).ToArray();
        foreach (var library in libraries)
        {
            Check.Equal(1, references.Count(name => name == library.Name), $"MCP must reference {library.Name}");
        }

        var headings = ModuleTools.Render(module: null, context: null).ReplaceLineEndings("\n").Split('\n')
            .Where(line => line.StartsWith("## ", StringComparison.Ordinal))
            .Select(line => line[3..]);
        Check.Equal(libraries.Select(l => l.Package).Order(StringComparer.Ordinal).ToArray(),
            headings.Order(StringComparer.Ordinal).ToArray(), "the module catalogue must match the library packages");
    }

    private static string SourceDirectory()
    {
        var solution = ProjectContext.FindUpwards(new DirectoryInfo(AppContext.BaseDirectory), "Precept.slnx")
            ?? throw new InvalidOperationException("The tests do not run from inside the repository.");
        return Path.Combine(solution.DirectoryName!, "src");
    }

    private static string ProjectName(XElement reference) =>
        Path.GetFileNameWithoutExtension(((string)reference.Attribute("Include")!).Replace('\\', '/'));

    private static IEnumerable<(string Name, string Package, XDocument Project)> Libraries()
    {
        foreach (var directory in Directory.EnumerateDirectories(SourceDirectory()))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.csproj"))
            {
                var project = XDocument.Load(file);
                if (project.Descendants("IsPackable").Any(e => e.Value == "true") &&
                    !project.Descendants("PackAsTool").Any(e => e.Value == "true") &&
                    !project.Descendants("PackageType").Any(e => e.Value == "Template"))
                {
                    yield return (Path.GetFileNameWithoutExtension(file), project.Descendants("PackageId").Single().Value, project);
                }
            }
        }
    }
}

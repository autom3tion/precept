namespace Precept.Tests;

/// <summary>
/// A throwaway consumer project on disk, for the MCP server's checks to be run against.
/// </summary>
/// <remarks>
/// <para>
/// The files are real, because the checks read real files — a feature file with no sibling
/// code-behind, a settings file that never reached <c>bin</c>, a stray <c>.feature</c> under an
/// output path. Stubbing the filesystem would leave the thing under test untested.
/// </para>
/// <para>
/// MSBuild is the exception: the evaluated values are supplied directly rather than by running
/// <c>dotnet msbuild</c> against a project that would first have to be restorable. That is what
/// <see cref="ProjectEvaluator"/> is a parameter for.
/// </para>
/// </remarks>
internal sealed class McpProject : IDisposable
{
    /// <summary>The framework the fake project claims to target.</summary>
    public const string Framework = "net10.0";

    private const string Name = "Consumer";

    // The project sits one level below the temp directory, so a test can put a repository root —
    // or a global.json — above it, which is where one of the checks looks.
    private readonly DirectoryInfo _temp;
    private readonly DirectoryInfo _root;
    private readonly List<string> _packages = [];

    private readonly Dictionary<string, string> _properties = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TargetFramework"] = Framework,
        ["OutputType"] = "Exe",
        ["AssemblyName"] = Name,
    };

    private bool _evaluated = true;

    public McpProject()
    {
        _temp = System.IO.Directory.CreateTempSubdirectory("precept-mcp-");
        _root = _temp.CreateSubdirectory(Name);
        File($"{Name}.csproj", """<Project Sdk="Microsoft.NET.Sdk" />""");
    }

    /// <summary>The project directory.</summary>
    public string Root => _root.FullName;

    /// <summary>The <c>.csproj</c> itself.</summary>
    public string ProjectFile => Path.Combine(_root.FullName, $"{Name}.csproj");

    /// <summary>Where a build would put the binary. Matches the fallback in <c>ProjectContext</c>.</summary>
    public string OutputDirectory => Path.Combine(_root.FullName, "bin", "Debug", Framework);

    /// <summary>Writes a file, creating any directories on the way.</summary>
    public McpProject File(string relativePath, string content = "")
    {
        var full = Path.Combine(_root.FullName, relativePath);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, content);

        return this;
    }

    /// <summary>Puts a Playwright beside the built app, as Microsoft.Playwright's targets do.</summary>
    public McpProject Playwright(string version)
    {
        var driver = Path.Combine("bin", "Debug", Framework, ".playwright");

        return File(Path.Combine(driver, "node", PlaywrightTrace.NodeFolder, PlaywrightTrace.NodeFile))
            .File(Path.Combine(driver, "package", "cli.js"))
            .File(Path.Combine(driver, "package", "package.json"), $$"""{ "version": "{{version}}" }""");
    }

    /// <summary>Writes an empty trace among a test's artifacts, and returns its path.</summary>
    public string Trace(string test, string fileName)
    {
        var path = Path.Combine("bin", "Debug", Framework, "PreceptArtifacts", test, fileName);
        File(path);

        return Path.Combine(Root, path);
    }

    /// <summary>Writes a file in the directory above the project — a repository's root.</summary>
    public McpProject Above(string relativePath, string content = "")
    {
        var full = Path.Combine(_temp.FullName, relativePath);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, content);

        return this;
    }

    /// <summary>Makes the directory above the project look like a repository root.</summary>
    public McpProject InRepository() => Above(Path.Combine(".git", "HEAD"), "ref: refs/heads/main");

    /// <summary>The directory above the project, where <see cref="InRepository"/> puts the root.</summary>
    public string RepositoryRoot => _temp.FullName;

    /// <summary>
    /// Makes the project look built: the output directory exists, holding whichever of its files
    /// were copied there. Several checks stay silent until this is true, so that a fresh clone is
    /// not reported as a fault.
    /// </summary>
    public McpProject Built(params string[] copiedToOutput)
    {
        System.IO.Directory.CreateDirectory(OutputDirectory);

        foreach (var name in copiedToOutput)
        {
            System.IO.File.Copy(Path.Combine(_root.FullName, name), Path.Combine(OutputDirectory, name), overwrite: true);
        }

        return this;
    }

    /// <summary>
    /// Writes the <c>project.assets.json</c> restore would have written, declaring the Precept the
    /// project is built against.
    /// </summary>
    /// <param name="version">The Precept version restored.</param>
    /// <param name="type">
    /// <c>package</c> for an ordinary consumer, <c>project</c> for one referencing Precept's own
    /// source. Both appear in <c>libraries</c>, and both are a version this server can be wrong about.
    /// </param>
    public McpProject Restored(string version, string type = "package") =>
        File(
            Path.Combine("obj", "project.assets.json"),
            $$"""
              {
                "version": 3,
                "libraries": {
                  "Precept.Core/{{version}}": { "type": "{{type}}" },
                  "Precept.TestPlatform/{{version}}": { "type": "{{type}}" }
                }
              }
              """);

    /// <summary>Sets an evaluated MSBuild property.</summary>
    public McpProject Property(string name, string value)
    {
        _properties[name] = value;

        return this;
    }

    /// <summary>Adds evaluated <c>PackageReference</c> identities.</summary>
    public McpProject Referencing(params string[] packages)
    {
        _packages.AddRange(packages);

        return this;
    }

    /// <summary>A project MSBuild could not evaluate — never restored, or broken outright.</summary>
    public McpProject NotEvaluated()
    {
        _evaluated = false;

        return this;
    }

    /// <summary>Gathers the context the checks read, without going near MSBuild.</summary>
    public Task<ProjectContext> LoadAsync() =>
        ProjectContext.LoadAsync(
            ProjectFile,
            CancellationToken.None,
            (_, _) => Task.FromResult(_evaluated
                ? new ProjectEvaluation(true, _properties, _packages)
                : ProjectEvaluation.Failed("MSBuild evaluation failed, so checks that need evaluated values were skipped: broken on purpose")));

    /// <summary>An environment-variable lookup that knows only what it is given.</summary>
    /// <remarks>
    /// Two checks read the machine — which environment wins, and whether this is CI — and the
    /// machine running these tests is a CI agent about half the time. Passing the lookup in is what
    /// stops the answer depending on where the suite runs.
    /// </remarks>
    public static Func<string, string?> Machine(params (string Name, string Value)[] variables)
    {
        var map = variables.ToDictionary(v => v.Name, v => v.Value, StringComparer.OrdinalIgnoreCase);

        return name => map.GetValueOrDefault(name);
    }

    public void Dispose() => _temp.Delete(recursive: true);
}

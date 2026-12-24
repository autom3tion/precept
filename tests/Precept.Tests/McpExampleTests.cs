// Not in GlobalUsings.cs: Roslyn's names clash with several others in this project.
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Precept.Tests;

/// <summary>
/// Covers what <c>precept_explain_module</c> hands an agent to copy. An example is text, so nothing
/// else notices when the API it shows is renamed, and an agent believes it over its own reading.
/// </summary>
[TestSuite("MCP module examples")]
[TestCategory("unit")]
public partial class McpExampleTests
{
    private const string Site = "https://autom3tion.github.io/precept-docs/";

    /// <summary>What the examples take for granted: names a suite has of its own, and the usings.</summary>
    private const string Surroundings = """
        global using System;
        global using System.Collections.Generic;
        global using System.Linq;
        global using System.Net;
        global using System.Threading.Tasks;
        global using Microsoft.Extensions.DependencyInjection;
        global using Microsoft.Playwright;
        global using Precept;
        global using Precept.Api;
        global using Precept.Containers;
        global using Precept.Data;
        global using Precept.Files;
        global using Precept.Grpc;
        global using Precept.Reporting.AzureDevOps;
        global using Precept.Reporting.ReportPortal;
        global using Precept.Reporting.Teams;
        global using Precept.Screenplay;
        global using Precept.Screenplay.Web;
        global using Precept.Web;
        global using Wait = DotNet.Testcontainers.Builders.Wait;   // Screenplay has a Wait too

        static class Basket { public static decimal Total => 42m; }
        class TestUser { }
        class Client { }
        class NpgsqlConnection(string cs) : Microsoft.Data.Sqlite.SqliteConnection(cs) { }

        static class SignInPage
        {
            public static Target Email => null!;
            public static Target Submit => null!;
        }

        static class Dashboard { public static Target Greeting => null!; }

        class HelloRequest { public string Name { get; set; } = ""; }
        class HelloReply { public string Message { get; set; } = ""; }

        static class Greeter
        {
            public class GreeterClient(global::Grpc.Core.CallInvoker invoker) : global::Grpc.Core.ClientBase<GreeterClient>(invoker)
            {
                public global::Grpc.Core.AsyncUnaryCall<HelloReply> SayHelloAsync(HelloRequest request, global::Grpc.Core.CallOptions options) => null!;
                protected override GreeterClient NewInstance(ClientBaseConfiguration configuration) => null!;
            }
        }
        """;

    [Test("Every C# example compiles")]
    public void ExamplesCompile()
    {
        var examples = ModuleCatalogue.Entries
            .SelectMany(entry => Blocks(entry, "csharp").Select(code => (entry.Package, Code: code)))
            .ToArray();

        Check.True(examples.Length > 0, "there are C# examples to check");

        foreach (var (package, code) in examples)
        {
            Check.Equal("", Errors(code.Contains(" class ", StringComparison.Ordinal) ? code : InMethod(code)), $"the example of {package}");
        }
    }

    [Test("Every registration line compiles")]
    public void RegistrationsCompile()
    {
        foreach (var entry in ModuleCatalogue.Entries.Where(entry => entry.Registration is not null))
        {
            // "..." stands for what the suite writes there, and the module's own example shows it.
            Check.Equal("", Errors(InMethod(entry.Registration!.Replace("host.Register(...)", "{ }", StringComparison.Ordinal))), $"the registration of {entry.Package}");
        }
    }

    [Test("Every settings example has only keys and values its module reads")]
    public void SettingsExamplesBind()
    {
        foreach (var entry in ModuleCatalogue.Entries)
        {
            foreach (var json in Blocks(entry, "json"))
            {
                var section = new ConfigurationBuilder()
                    .AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json)))
                    .Build()
                    .GetRequiredSection(entry.Section!);

                // Throws and names the key when the settings class has no such property.
                section.Bind(Activator.CreateInstance(entry.Settings!), options => options.ErrorOnUnknownConfiguration = true);
            }
        }
    }

    [Test("Every documentation link lands on a page and a heading")]
    public void LinksLand()
    {
        var repository = ProjectContext.FindUpwards(new DirectoryInfo(AppContext.BaseDirectory), "Precept.slnx")!.DirectoryName!;

        foreach (var entry in ModuleCatalogue.Entries)
        {
            Check.True(entry.Docs.StartsWith(Site, StringComparison.Ordinal), $"{entry.Package} links to the documentation site, not {entry.Docs}");

            var parts = entry.Docs[Site.Length..].Split('#');
            var file = Path.ChangeExtension(parts[0], ".md");
            var page = new[] { "site", "packages" }
                .Select(folder => Path.Combine(repository, "docs", folder, file))
                .FirstOrDefault(File.Exists);
            Check.True(page is not null, $"{entry.Package} links to a page that exists: {entry.Docs}");

            var anchors = File.ReadLines(page!)
                .Where(line => line.StartsWith('#'))
                .Select(line => line.TrimStart('#').Trim().ToLowerInvariant().Replace(' ', '-'));
            Check.True(parts.Length == 1 || anchors.Contains(parts[1]), $"{entry.Package} links to a heading that exists: {entry.Docs}");
        }
    }

    private static IEnumerable<string> Blocks(ModuleCatalogue.Module entry, string language) =>
        Fence().Matches(entry.Example.ReplaceLineEndings("\n"))
            .Where(match => match.Groups["language"].Value == language)
            .Select(match => match.Groups["code"].Value);

    private static string InMethod(string code) => $$"""
        class Example
        {
            async Task Run(IServiceCollection services, PreceptSettings settings, global::Reqnroll.DataTable table, string body)
            {
                {{code}}
                await Task.CompletedTask;
            }
        }
        """;

    private static string Errors(string code)
    {
        var options = new CSharpParseOptions(LanguageVersion.CSharp14);
        var compilation = CSharpCompilation.Create(
            "Example",
            [CSharpSyntaxTree.ParseText(Surroundings, options), CSharpSyntaxTree.ParseText(code, options)],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        return string.Join("; ", compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.GetMessage(CultureInfo.InvariantCulture)));
    }

    /// <summary>What this suite runs on, without the page, which compiles some of Core's types into itself.</summary>
    private static readonly ImmutableArray<MetadataReference> References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path) != "Precept.Dashboard.Client.dll")
            .Select(path => MetadataReference.CreateFromFile(path)),
    ];

    [GeneratedRegex(@"^```(?<language>\w+)\n(?<code>.*?)^```", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex Fence();
}

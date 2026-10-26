using System.ComponentModel;
using ModelContextProtocol.Server;
using Precept.Mcp.Diagnostics;
using Precept.Tooling.Projects;

namespace Precept.Mcp.Tools;

/// <summary>Whole-project inspection.</summary>
[McpServerToolType]
internal static class DiagnosticsTools
{
    [McpServerTool(Name = "precept_diagnose_project")]
    [Description("""
        Inspects a Precept test project for configuration faults that do not report themselves.

        Call this whenever a Precept project misbehaves without an error to go on: a build that is
        green but discovers no tests, scenarios that appear twice, a run that ignores precept.json,
        settings that seem not to apply, `dotnet test` failing where `dotnet run` works, or a
        reporter that posts nothing. Also worth running once after adding Precept to a project.

        Read-only. It reports findings and the edit that would fix each one; it never modifies the
        project.
        """)]
    public static async Task<string> DiagnoseProject(
        [Description("Path to the test project's .csproj, or a directory containing exactly one.")]
        string projectPath,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var context = await ProjectContext.LoadAsync(projectPath, cancellationToken);
            var diagnostics = ProjectDiagnostics.Run(context);

            // The provenance line goes out with every answer, not only with a skew: "which Precept
            // said this" is what makes the rest of the report checkable.
            return Diagnostic.Render(
                context.ProjectFile.FullName,
                diagnostics,
                [.. context.Notes, PreceptVersions.Provenance(context)]);
        }
        catch (ArgumentException ex)
        {
            return $"Could not inspect '{projectPath}': {ex.Message}";
        }
    }
}

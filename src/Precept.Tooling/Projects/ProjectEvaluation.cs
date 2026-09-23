using System.Diagnostics;
using System.Text.Json;

namespace Precept.Tooling.Projects;

/// <summary>What MSBuild said about a project, or why it said nothing.</summary>
/// <param name="Succeeded">Whether evaluation produced values. False leaves every evaluated check to skip itself.</param>
/// <param name="Properties">Evaluated properties, by name.</param>
/// <param name="PackageReferences">Evaluated <c>PackageReference</c> identities.</param>
/// <param name="Note">A caveat to carry alongside any answer built from this, when something was lost.</param>
internal sealed record ProjectEvaluation(
    bool Succeeded,
    IReadOnlyDictionary<string, string> Properties,
    IReadOnlyList<string> PackageReferences,
    string? Note = null)
{
    /// <summary>An evaluation that produced nothing, with the reason.</summary>
    public static ProjectEvaluation Failed(string note) =>
        new(false, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), [], note);
}

/// <summary>Produces a <see cref="ProjectEvaluation"/> for a project file.</summary>
/// <remarks>
/// A parameter rather than a call, because the default runs a process: every check that reads an
/// evaluated value would otherwise need a real project and a real <c>dotnet msbuild</c> to test,
/// which is seconds per case for values a dictionary states in one line.
/// </remarks>
internal delegate Task<ProjectEvaluation> ProjectEvaluator(FileInfo projectFile, CancellationToken ct);

/// <summary>The real evaluator: asks MSBuild.</summary>
internal static class MsBuildEvaluator
{
    /// <summary>
    /// Reads properties and items out of MSBuild rather than out of the XML, so that a value set in
    /// a <c>Directory.Build.props</c>, behind a <c>Condition</c>, or by an imported package's own
    /// build files is the value reported. <c>-getProperty</c> evaluates without restoring or
    /// building.
    /// </summary>
    public static async Task<ProjectEvaluation> EvaluateAsync(FileInfo projectFile, CancellationToken ct)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = projectFile.Directory!.FullName,
        };

        start.ArgumentList.Add("msbuild");
        start.ArgumentList.Add(projectFile.FullName);
        start.ArgumentList.Add($"-getProperty:{string.Join(',', PropertyNames)}");
        start.ArgumentList.Add("-getItem:PackageReference");

        try
        {
            using var process = Process.Start(start)
                ?? throw new InvalidOperationException("could not start dotnet");

            var stdout = await process.StandardOutput.ReadToEndAsync(ct);
            var stderr = await process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);

            return process.ExitCode == 0
                ? Parse(stdout)
                : ProjectEvaluation.Failed(
                    "MSBuild evaluation failed, so checks that need evaluated values were skipped: " +
                    FirstLine(stderr + stdout));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ProjectEvaluation.Failed(
                $"MSBuild could not be run, so checks that need evaluated values were skipped: {ex.Message}");
        }
    }

    private static readonly string[] PropertyNames =
    [
        "TargetFramework",
        "OutputPath",
        "OutputType",
        "PreceptEnvironment",
        "TestingPlatformDotnetTestSupport",
        "IsTestingPlatformApplication",
        "EnablePreceptSettingsCopy",
        "AssemblyName",
        "TargetPath",
        "TargetFrameworks",
    ];

    private static ProjectEvaluation Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<string> packages = [];

        if (root.TryGetProperty("Properties", out var evaluated))
        {
            foreach (var property in evaluated.EnumerateObject())
            {
                properties[property.Name] = property.Value.GetString() ?? string.Empty;
            }
        }

        if (root.TryGetProperty("Items", out var items) &&
            items.TryGetProperty("PackageReference", out var references))
        {
            packages =
            [
                .. references.EnumerateArray()
                    .Select(item => item.TryGetProperty("Identity", out var id) ? id.GetString() : null)
                    .Where(id => !string.IsNullOrEmpty(id))
                    .Select(id => id!),
            ];
        }

        return new ProjectEvaluation(true, properties, packages);
    }

    private static string FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? "no output";
}

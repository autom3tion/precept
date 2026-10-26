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
    /// How long one evaluation may take. Evaluation runs the project's own props and property
    /// functions, and one that hangs must not hold a dashboard card, or an MCP answer, for ever.
    /// </summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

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
            WorkingDirectory = projectFile.Directory!.FullName,
        };

        start.ArgumentList.Add("msbuild");
        start.ArgumentList.Add(projectFile.FullName);
        start.ArgumentList.Add($"-getProperty:{string.Join(',', PropertyNames)}");
        start.ArgumentList.Add("-getItem:PackageReference");

        try
        {
            var result = await RunAsync(start, Limit, ct);
            if (result is not { } finished)
            {
                return ProjectEvaluation.Failed(
                    $"MSBuild did not finish evaluating the project within {(int)Limit.TotalMinutes} minutes and was stopped, " +
                    "so checks that need evaluated values were skipped.");
            }

            return finished.ExitCode == 0
                ? Parse(finished.Output)
                : ProjectEvaluation.Failed(
                    "MSBuild evaluation failed, so checks that need evaluated values were skipped: " +
                    FirstLine(finished.Error + finished.Output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ProjectEvaluation.Failed(
                $"MSBuild could not be run, so checks that need evaluated values were skipped: {ex.Message}");
        }
    }

    /// <summary>
    /// Runs a process to its end and returns what it wrote, or null when it ran past
    /// <paramref name="limit"/>. Its whole tree is killed on the limit and on cancellation.
    /// </summary>
    /// <remarks>
    /// Both streams are read at once: reading one to its end first deadlocks as soon as the process
    /// fills the other's pipe and blocks writing to it.
    /// </remarks>
    internal static async Task<(int ExitCode, string Output, string Error)?> RunAsync(ProcessStartInfo start, TimeSpan limit, CancellationToken ct)
    {
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException($"could not start {start.FileName}");

        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bounded.CancelAfter(limit);

        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);

        try
        {
            await process.WaitForExitAsync(bounded.Token);
            return (process.ExitCode, await output.WaitAsync(bounded.Token), await error.WaitAsync(bounded.Token));
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                // Already gone.
            }

            ct.ThrowIfCancellationRequested();
            return null;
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

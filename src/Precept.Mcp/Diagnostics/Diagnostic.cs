using System.Text;

namespace Precept.Mcp.Diagnostics;

/// <summary>How much a finding matters.</summary>
internal enum Severity
{
    /// <summary>Worth knowing; nothing is wrong.</summary>
    Info,

    /// <summary>Works today but will surprise someone.</summary>
    Warning,

    /// <summary>Broken, usually without saying so.</summary>
    Error,
}

/// <summary>
/// One finding. <see cref="Fix"/> is phrased as the edit to make rather than as advice, because the
/// caller is an agent that will apply it with its own tools — the server never writes to the
/// project, so a finding that cannot be acted on is a finding that does nothing.
/// </summary>
/// <param name="Severity">How much it matters.</param>
/// <param name="Code">Stable identifier, so a finding can be referred to across runs.</param>
/// <param name="Title">One line naming the problem.</param>
/// <param name="Detail">Why it is a problem, and how it shows up.</param>
/// <param name="Fix">The change to make, or <see langword="null"/> for an informational finding.</param>
/// <param name="Location">File the finding is about, if it is about one.</param>
internal sealed record Diagnostic(
    Severity Severity,
    string Code,
    string Title,
    string Detail,
    string? Fix = null,
    string? Location = null)
{
    /// <summary>Renders a set of findings for a model to read.</summary>
    public static string Render(
        string projectPath,
        IReadOnlyList<Diagnostic> diagnostics,
        IReadOnlyList<string> notes)
    {
        var text = new StringBuilder();
        text.AppendLine($"# Precept diagnostics: {projectPath}");
        text.AppendLine();

        if (diagnostics.Count == 0)
        {
            text.AppendLine("No problems found.");
        }
        else
        {
            var errors = diagnostics.Count(d => d.Severity == Severity.Error);
            var warnings = diagnostics.Count(d => d.Severity == Severity.Warning);
            var infos = diagnostics.Count(d => d.Severity == Severity.Info);
            text.AppendLine($"{errors} error(s), {warnings} warning(s), {infos} note(s).");
            text.AppendLine();

            foreach (var diagnostic in diagnostics.OrderByDescending(d => d.Severity).ThenBy(d => d.Code, StringComparer.Ordinal))
            {
                text.AppendLine($"## [{diagnostic.Severity.ToString().ToUpperInvariant()}] {diagnostic.Code} — {diagnostic.Title}");

                if (diagnostic.Location is { } location)
                {
                    text.AppendLine($"Location: {location}");
                }

                text.AppendLine();
                text.AppendLine(diagnostic.Detail);

                if (diagnostic.Fix is { } fix)
                {
                    text.AppendLine();
                    text.AppendLine($"Fix: {fix}");
                }

                text.AppendLine();
            }
        }

        if (notes.Count > 0)
        {
            // The no-findings branch above leaves no trailing blank line of its own, and a heading
            // that butts up against the line before it renders as one paragraph in some readers.
            if (diagnostics.Count == 0)
            {
                text.AppendLine();
            }

            text.AppendLine("## Caveats");

            foreach (var note in notes)
            {
                text.AppendLine($"- {note}");
            }
        }

        return text.ToString().TrimEnd();
    }
}

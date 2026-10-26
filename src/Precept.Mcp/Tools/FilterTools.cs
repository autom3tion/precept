using System.ComponentModel;
using ModelContextProtocol.Server;
using Precept.Tooling.Projects;

namespace Precept.Mcp.Tools;

/// <summary>Filter-expression help that does not need a project or a process.</summary>
[McpServerToolType]
internal static class FilterTools
{
    [McpServerTool(Name = "precept_validate_filter")]
    [Description("""
        Checks a Precept filter expression before it is used, and explains what it selects.

        Call this before passing a value to --precept-filter or writing one into the Filter section
        of precept.json, and whenever a filter selects the wrong tests or is rejected. It parses the
        expression with the same parser the runner uses, so a pass here is a pass there.

        It also catches the one failure the parser cannot: a value that starts with '@' is read by
        the test platform as a response file, before Precept ever sees it.
        """)]
    public static string ValidateFilter(
        [Description("The filter expression, for example \"smoke and not @slow\" or \"name:*checkout*\".")]
        string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            return "A filter cannot be empty.";
        }

        if (expression.TrimStart().StartsWith('@'))
        {
            return $"""
                REJECTED (before parsing): the value starts with '@'.

                Microsoft.Testing.Platform reads a leading '@' on a command-line argument as a
                response file, so `--precept-filter "{expression}"` never reaches Precept's parser —
                the platform tries to open a file named after the rest of the expression.

                The '@' on a tag is optional everywhere, and only the *first* character is the
                problem. Rewrite as one of:

                  {expression.TrimStart().TrimStart('@')}
                  ({expression.Trim()})

                Both select exactly the same tests. Inside precept.json's Filter section there is no
                command line involved, so a leading '@' is fine there.
                """;
        }

        if (!TestFilterExpression.TryParse(expression, out var parsed, out var error))
        {
            return $"""
                REJECTED: {error}

                The expression language is: bare words are tags; `tag:`, `name:` and `class:` choose
                what a word matches against; `and`, `or`, `not` and parentheses combine them; `*` and
                `?` are wildcards, so a substring match is `name:*checkout*`. Quote anything with a
                space — `name:"A customer checks out"`.

                {Parser}
                """;
        }

        // Two '$' so that a literal brace in the JSON below is a brace and not an interpolation hole.
        return $$"""
            VALID: {{parsed!.Text}}

            Usage:
              dotnet run --project <project> -- --precept-filter "{{parsed.Text}}"

            Or, to exclude the matched tests from discovery altogether — so they are absent from the
            run, the report and the explorer rather than reported as skipped — put it in the Filter
            section of precept.json:

              "Filter": { "Exclude": "{{parsed.Text}}" }

            The two are applied at different stages. The precept.json filter runs in discovery, so an
            excluded test cannot be resurrected by uid from a stale explorer tree, and its
            [BeforeSuite]/[AfterSuite] hooks do not run. --precept-filter only selects among what
            discovery kept.

            {{Parser}}
            """;
    }

    /// <summary>
    /// Which parser gave the verdict. This tool takes no project, so it cannot compare itself against
    /// one — and a "pass here is a pass there" claim is only as good as the two being the same
    /// version. precept_diagnose_project is the one that can check.
    /// </summary>
    private static readonly string Parser =
        $"(Parsed by the Precept {PreceptVersions.Server} this server carries. If the project runs a " +
        "different version its parser is the one that decides — precept_diagnose_project reports the " +
        "difference.)";
}

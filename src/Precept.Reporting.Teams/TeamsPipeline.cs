namespace Precept.Reporting.Teams;

/// <summary>
/// What the build agent already knows about the run it is executing: which pipeline, which build,
/// which branch, and where to look at it.
/// </summary>
/// <remarks>
/// Read from the agent's own variables rather than configured, because a test project has no way of
/// knowing its build number and a developer's machine has no build to name. Absent — the record is
/// <see langword="null"/> — is the normal answer off a pipeline.
/// </remarks>
internal sealed record TeamsPipelineBuild
{
    /// <summary>What the pipeline is called: the build definition, or the workflow.</summary>
    public string? Name { get; init; }

    /// <summary>What this build is called on screen, which is not its id.</summary>
    public string? Number { get; init; }

    /// <summary>Branch the build was queued for, short form.</summary>
    public string? Branch { get; init; }

    /// <summary>Commit the build was queued for, shortened to the length people quote.</summary>
    public string? Commit { get; init; }

    /// <summary>Who queued it.</summary>
    public string? RequestedFor { get; init; }

    /// <summary>The build's own page, when the agent said enough to address it.</summary>
    public string? Url { get; init; }

    /// <summary>A label for the link — the build number when there is one, the id otherwise.</summary>
    public string Label => Number ?? Name ?? "the build";
}

/// <summary>The pipeline variables the shipped card reads.</summary>
internal static class TeamsPipeline
{
    /// <summary>
    /// What the agent says about this build, or <see langword="null"/> when nothing is running one.
    /// </summary>
    /// <param name="variable">
    /// Where a variable is read from. A parameter so a test can describe an agent without setting
    /// process-wide environment variables — the same seam
    /// <c>ReportPortalReporter.LaunchDescription</c> uses.
    /// </param>
    /// <remarks>
    /// Azure DevOps first, then GitHub Actions. <c>BUILD_BUILDID</c> and <c>GITHUB_RUN_ID</c> are
    /// what decide which: nothing outside those pipelines sets either, so their presence is the
    /// whole test. Precept's own <see cref="PreceptSettings.IsContinuousIntegration"/> is not enough
    /// here — it says a run is on an agent, not which agent, and the card needs the variable names.
    /// </remarks>
    public static TeamsPipelineBuild? Detect(Func<string, string?> variable)
    {
        ArgumentNullException.ThrowIfNull(variable);

        return AzureDevOps(variable) ?? GitHubActions(variable);
    }

    private static TeamsPipelineBuild? AzureDevOps(Func<string, string?> variable)
    {
        if (Read(variable, "BUILD_BUILDID") is not { } buildId)
        {
            return null;
        }

        var collection = Read(variable, "SYSTEM_TEAMFOUNDATIONCOLLECTIONURI")
                         ?? Read(variable, "SYSTEM_TEAMFOUNDATIONSERVERURI");
        var project = Read(variable, "SYSTEM_TEAMPROJECT");

        // A self-hosted agent can be given the build id without the addressing variables. The rest of
        // the facts are still worth showing; only the link is lost.
        var url = collection is null || project is null
            ? null
            : $"{collection.TrimEnd('/')}/{Uri.EscapeDataString(project)}/_build/results" +
              $"?buildId={Uri.EscapeDataString(buildId)}&view=results";

        return new TeamsPipelineBuild
        {
            Name = Read(variable, "BUILD_DEFINITIONNAME"),
            Number = Read(variable, "BUILD_BUILDNUMBER") ?? buildId,
            Branch = Read(variable, "BUILD_SOURCEBRANCHNAME") ?? ShortBranch(Read(variable, "BUILD_SOURCEBRANCH")),
            Commit = ShortCommit(Read(variable, "BUILD_SOURCEVERSION")),
            RequestedFor = Read(variable, "BUILD_REQUESTEDFOR"),
            Url = url,
        };
    }

    private static TeamsPipelineBuild? GitHubActions(Func<string, string?> variable)
    {
        if (Read(variable, "GITHUB_RUN_ID") is not { } runId)
        {
            return null;
        }

        var server = Read(variable, "GITHUB_SERVER_URL") ?? "https://github.com";
        var repository = Read(variable, "GITHUB_REPOSITORY");

        return new TeamsPipelineBuild
        {
            Name = Read(variable, "GITHUB_WORKFLOW"),
            Number = Read(variable, "GITHUB_RUN_NUMBER") is { } number ? $"#{number}" : runId,
            Branch = Read(variable, "GITHUB_REF_NAME"),
            Commit = ShortCommit(Read(variable, "GITHUB_SHA")),
            RequestedFor = Read(variable, "GITHUB_ACTOR"),
            Url = repository is null ? null : $"{server.TrimEnd('/')}/{repository}/actions/runs/{runId}",
        };
    }

    /// <summary>A pipeline variable, with a blank one — which an agent does set — read as absent.</summary>
    private static string? Read(Func<string, string?> variable, string name) =>
        variable(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    private static string? ShortBranch(string? reference) =>
        reference is null ? null : reference.Split('/') is { Length: > 2 } parts ? parts[^1] : reference;

    private static string? ShortCommit(string? commit) =>
        commit is null ? null : commit.Length <= 8 ? commit : commit[..8];
}

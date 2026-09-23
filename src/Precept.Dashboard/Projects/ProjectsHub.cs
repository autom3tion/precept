namespace Precept.Dashboard.Projects;

/// <summary>
/// The catalog's side of the page connection: what a newly opened page is replayed, what a page's
/// project commands do, and what a run's hello and finish teach the catalog. Kept separate from
/// <see cref="UiHub"/> so the catalog's shape never has to leak into the socket plumbing.
/// </summary>
internal sealed class ProjectsHub(ProjectCatalog catalog, Action<byte[]> broadcast)
{
    /// <summary>
    /// A newly opened page's catch-up: the folders, then every known project, then why the catalog
    /// could not be read or saved, if either happened. Order matters to the page, not to the wire.
    /// </summary>
    public IEnumerable<byte[]> Replay()
    {
        yield return UiMessages.Folders(catalog.Folders, null);

        foreach (var project in catalog.Projects)
        {
            yield return UiMessages.Project(project);
        }

        if (catalog.LoadProblem is { } loadProblem)
        {
            yield return UiMessages.CatalogProblem(loadProblem);
        }

        if (catalog.SaveProblem is { } saveProblem)
        {
            yield return UiMessages.CatalogProblem(saveProblem);
        }
    }

    /// <summary>
    /// Runs one page command. Callers run this off the socket's read loop: a folder scan or an MSBuild
    /// inspection can take seconds, and the loop must keep reading so a page that fell silent is still
    /// noticed as closed.
    /// </summary>
    public async Task HandleAsync(UiCommand command, CancellationToken ct)
    {
        switch (command.Kind)
        {
            case "addFolder" when !string.IsNullOrEmpty(command.Path):
                // The rest of what the scan found arrives through the catalog's own changed callback;
                // this is only the note (a refusal, or the candidate cap) the command itself earns.
                var note = await catalog.AddFolderAsync(command.Path, ct);
                broadcast(UiMessages.Folders(catalog.Folders, note));
                break;

            case "removeFolder" when !string.IsNullOrEmpty(command.Path):
                catalog.RemoveFolder(command.Path);
                broadcast(UiMessages.Folders(catalog.Folders, null));
                break;

            case "refresh":
                await catalog.RefreshAsync(ct);
                break;

            case "removeProject" when !string.IsNullOrEmpty(command.Id):
                catalog.RemoveProject(command.Id);
                break;
        }
    }

    /// <summary>A run that connects is a project the catalog now knows, whether or not any folder covers it.</summary>
    public void OnHello(HelloMessage hello) => catalog.Learn(hello.ProjectPath);

    /// <summary>What the project card's "last run" shows next.</summary>
    public void OnRunFinished(HelloMessage hello, RunFinishedMessage summary) =>
        catalog.RecordRun(hello.ProjectPath, new LastRun(summary.Passed, summary.Failed, summary.Skipped + summary.Inconclusive, summary.EndTime));
}

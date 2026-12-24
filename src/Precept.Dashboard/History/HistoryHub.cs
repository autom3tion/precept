namespace Precept.Dashboard.History;

/// <summary>
/// Answers what a page asks about the past: the list of runs, one run in full, a project's latest
/// results, and how long runs are kept. With no store every question still gets an answer, an empty
/// one, so a page never waits on a dashboard that has nothing to say.
/// </summary>
/// <param name="store">The store, or null when it could not be opened.</param>
/// <param name="problem">What went wrong opening the store, if anything, for the page to show.</param>
/// <param name="projectPath">A listed project's file, by its id; null for an id the catalog does not know.</param>
/// <param name="broadcast">Sends to every open page. Takes the pages' gate itself.</param>
internal sealed class HistoryHub(RunStore? store, string? problem, Func<string, string?> projectPath, Action<byte[]> broadcast)
{
    public const int PageSize = 50;

    /// <summary>How many of a project's runs its card is sent: enough for a trend, few enough to draw as one strip.</summary>
    public const int RecentCount = 10;

    private bool _failed;

    public byte[] Settings() =>
        UiMessages.Settings(Days(), store is not null, problem);

    public bool Handles(string? kind) => kind is "history" or "openRun" or "projectResults" or "recentRuns" or "setRetention";

    /// <summary>History changed: pages showing it ask again. <paramref name="runId"/> is the run just kept, if that is what changed.</summary>
    public void Changed(string? runId = null) => broadcast(UiMessages.HistoryChanged(runId));

    /// <summary>Drops what is past its retention; tells the pages only when something went.</summary>
    public int Prune(DateTimeOffset now)
    {
        try
        {
            var dropped = store?.Prune(now) ?? 0;
            if (dropped > 0)
            {
                Changed();
            }

            return dropped;
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException)
        {
            Report(ex);
            return 0;
        }
    }

    /// <summary>Answers one page command through <paramref name="reply"/>, which reaches the asking page only.</summary>
    public void Handle(UiCommand command, Action<byte[]> reply)
    {
        try
        {
            switch (command.Kind)
            {
                case "history":
                    // One more than a page, which is how "there is more" is known without counting.
                    var found = store?.List(string.IsNullOrEmpty(command.Path) ? null : command.Path, command.Before, PageSize + 1) ?? [];
                    reply(UiMessages.History(
                        string.IsNullOrEmpty(command.Path) ? null : command.Path,
                        command.Before,
                        [.. found.Take(PageSize).Select(Summary)],
                        found.Count > PageSize));
                    break;

                case "openRun" when !string.IsNullOrEmpty(command.Run):
                    Open(command.Run, reply);
                    break;

                case "projectResults" when !string.IsNullOrEmpty(command.Id):
                    var latest = projectPath(command.Id) is { } path && store is not null ? store.LatestResults(path) : [];
                    reply(UiMessages.ProjectResults(command.Id, [.. latest.Select(result => new LatestResultView(
                        result.TestId, result.RunId, result.RunStartTime, result.Outcome, result.EndTime, result.DurationMs, result.Attempts, result.MaxAttempts))]));
                    break;

                case "recentRuns" when !string.IsNullOrEmpty(command.Path):
                    // Always answered, with none when there is no store: the card waits on nothing.
                    reply(UiMessages.RecentRuns(command.Path, [.. (store?.List(command.Path, null, RecentCount) ?? []).Select(Summary)]));
                    break;

                case "setRetention" when command.Days is { } days && store is not null && RunStore.AllowedRetentionDays.Contains(days):
                    store.RetentionDays = days;
                    broadcast(Settings());

                    // Said whether or not anything went, so a page that changed the setting sees its list settle.
                    store.Prune(DateTimeOffset.UtcNow);
                    Changed();
                    break;
            }
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException)
        {
            Report(ex);
        }
    }

    private void Open(string runId, Action<byte[]> reply)
    {
        if (store?.Find(runId) is not { } run)
        {
            reply(UiMessages.RunGone(runId));
            return;
        }

        reply(UiMessages.StoredSession(new SessionView(
            run.RunId,
            run.Assembly,
            run.Environment,
            run.PreceptVersion,
            DashboardProtocol.Version,
            run.TestCount,
            run.MaxParallelism,
            run.StartTime,
            run.Finished ? SessionStatus.Finished : SessionStatus.Disconnected,
            run.Finished ? null : run.Detail,
            Truncated: false,
            run.ProjectPath.Length > 0 ? run.ProjectPath : null)));

        foreach (var json in store.Results(runId))
        {
            reply(UiMessages.Message(runId, json));
        }

        // Only a run that reached its end has a summary. One that did not is shown as it was left.
        if (run.Finished)
        {
            reply(UiMessages.Message(runId, DashboardProtocol.Serialize(new RunFinishedMessage
            {
                EndTime = run.EndTime,
                Passed = run.Passed,
                Failed = run.Failed,
                Skipped = run.Skipped,
                Inconclusive = run.Inconclusive,
                Failure = run.Detail,
            })));
        }
    }

    private int Days()
    {
        try
        {
            return store?.RetentionDays ?? RunStore.DefaultRetentionDays;
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException)
        {
            return RunStore.DefaultRetentionDays;
        }
    }

    private static RunSummaryView Summary(StoredRun run) => new(
        run.RunId,
        run.Assembly,
        run.Environment,
        run.ProjectPath.Length > 0 ? run.ProjectPath : null,
        run.StartTime,
        run.EndTime,
        run.Finished,
        run.Detail,
        run.TestCount,
        run.Passed,
        run.Failed,
        run.Skipped + run.Inconclusive);

    private void Report(Exception ex)
    {
        // Once: a store that has gone wrong goes wrong on every question after.
        if (!_failed)
        {
            _failed = true;
            Console.Error.WriteLine($"[Precept] Run history could not be read: {ex.Message}");
        }
    }
}

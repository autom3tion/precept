using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard;

/// <summary>
/// What the dashboard sends its own page, as bytes ready for the socket. The records are in
/// Precept.Dashboard.Shared, which the Blazor page reads them back with.
/// </summary>
internal static class UiMessages
{
    public static byte[] Session(SessionView view) =>
        Write(new SessionMessage(view));

    public static byte[] Removed(string id) =>
        Write(new RemovedMessage(id));

    public static byte[] Project(ProjectView view) =>
        Write(new ProjectMessage(view));

    public static byte[] ProjectRemoved(string id) =>
        Write(new ProjectRemovedMessage(id));

    /// <summary>Suggestions for the folder the page is typing, as it types.</summary>
    public static byte[] FolderSuggestions(string path, FolderSuggestions s) =>
        Write(new FolderSuggestionsMessage(path, s.Names, s.Problem));

    /// <summary>A folder's folders for the page that is browsing to it.</summary>
    public static byte[] FolderListing(string path, FolderListing listing) =>
        Write(new FolderListingMessage(path, listing));

    /// <summary>A batch of projects a folder preview found; more may follow before <see cref="FolderPreviewDone"/>.</summary>
    public static byte[] FolderPreviewFound(string previewId, IReadOnlyList<PreviewedProject> found) =>
        Write(new FolderPreviewMessage(previewId, found, Done: false));

    /// <summary>
    /// The end of a folder preview: how many projects it found in total, why it may be incomplete, and
    /// the full folder it searched, which is how the page knows the folder is already on the list.
    /// </summary>
    public static byte[] FolderPreviewDone(string previewId, FolderPreview p) =>
        Write(new FolderPreviewMessage(previewId, [], Done: true, p.Found, p.Truncated, p.Problem, p.Folder));

    /// <summary>
    /// The answer to one page's <c>testSource</c>, sent to that page only and matched by <c>requestId</c>,
    /// because two panels can ask at once and a slow read must not land in the wrong one.
    /// </summary>
    public static byte[] TestSourceResult(string requestId, SourceResult r) =>
        Write(new TestSourceResultMessage(requestId, r.Source is not null, r.Problem, r.Source));

    /// <summary>
    /// The folders on the list. <c>home</c> is the folder <c>~</c> stands for, for display only: the page
    /// shows <c>~/work/acme</c> rather than a full path it has no other way to shorten.
    /// </summary>
    public static byte[] Folders(IReadOnlyList<FolderView> folders, string? note) =>
        Write(new FoldersMessage(folders, note, ProjectCatalog.ExpandHome("~")));

    public static byte[] CatalogProblem(string message) =>
        Write(new CatalogProblemMessage(message));

    /// <summary>
    /// A project's tests. While a listing runs the page is told only that it is busy, and keeps showing
    /// what it had; the listing it then gets replaces that.
    /// </summary>
    public static byte[] Tests(string id, TestListing? listing, bool busy) => Write(new TestsMessage(id, busy ? null : listing, busy));

    /// <summary>Build and list output for a project's Output panel; <paramref name="reset"/> starts a new build's.</summary>
    public static byte[] Output(string id, IReadOnlyList<string> lines, bool reset) =>
        Write(new OutputMessage(id, lines, reset));

    /// <summary>A run the dashboard started for a project, as it builds, runs and ends.</summary>
    public static byte[] Launch(string id, LaunchView launch) =>
        Write(new LaunchMessage(id, launch));

    public static byte[] Variables(string id, IReadOnlyList<VariableSetView> sets, string? requestId = null) =>
        Write(new VariablesMessage(id, sets) { RequestId = requestId });

    public static byte[] ProjectSettings(string requestId, string id, SettingsView? settings, string? problem) =>
        Write(new ProjectSettingsMessage(requestId, id, settings, problem));

    public static byte[] VariablesRefused(string id, string? environment, string reason) =>
        Write(new VariablesRefusedMessage(id, environment, reason));

    /// <summary>Why a run the page asked for was not started.</summary>
    public static byte[] LaunchRefused(string id, string reason) =>
        Write(new LaunchRefusedMessage(id, reason));

    /// <summary>
    /// The end of a newly opened page's catch-up. The page picks the tab it opens on from everything it
    /// was replayed, and without this it could only guess when that was.
    /// </summary>
    public static byte[] Replayed() =>
        Write(new ReplayedMessage());

    public static byte[] History(string? projectPath, DateTimeOffset? before, IReadOnlyList<RunSummaryView> runs, bool more) =>
        Write(new HistoryMessage(projectPath, before, runs, more));

    public static byte[] HistoryChanged(string? runId = null) =>
        Write(new HistoryChangedMessage(runId));

    /// <summary>A past run, for the one page that asked to open it.</summary>
    public static byte[] StoredSession(SessionView view) =>
        Write(new StoredSessionMessage(view));

    public static byte[] RunGone(string id) =>
        Write(new RunGoneMessage(id));

    public static byte[] ProjectResults(string id, IReadOnlyList<LatestResultView> results) =>
        Write(new ProjectResultsMessage(id, results));

    public static byte[] RecentRuns(string projectPath, IReadOnlyList<RunSummaryView> runs) =>
        Write(new RecentRunsMessage(projectPath, runs));

    public static byte[] Settings(int retentionDays, bool historyKept, string? problem) =>
        Write(new SettingsMessage(retentionDays, historyKept, problem));

    /// <summary>
    /// A run's message, embedded as it arrived rather than re-serialized: the page reads exactly what
    /// the run wrote, including fields this build of the dashboard does not know.
    /// </summary>
    public static byte[] Message(string sessionId, byte[] message)
    {
        var prefix = Encoding.UTF8.GetBytes($$"""{"kind":"message","session":{{JsonSerializer.Serialize(sessionId)}},"message":""");
        return [.. prefix, .. message, (byte)'}'];
    }

    /// <summary>
    /// A frame for the page: a little-endian length, a small JSON saying whose frame it is, then the
    /// run's frame exactly as it arrived. The page needs no stream bookkeeping of its own.
    /// </summary>
    public static byte[] Frame(string run, string testId, string session, byte[] runFrame)
    {
        var meta = JsonSerializer.SerializeToUtf8Bytes(new FrameMeta(run, testId, session), DashboardProtocol.Json);
        var message = new byte[4 + meta.Length + runFrame.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(message, (uint)meta.Length);
        meta.CopyTo(message, 4);
        runFrame.CopyTo(message, 4 + meta.Length);
        return message;
    }

    // As the base type, so the "kind" discriminator is written.
    private static byte[] Write(UiMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, DashboardProtocol.Json);
}

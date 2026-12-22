using System.Text.Json.Serialization;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard;

/// <summary>
/// One text message from the dashboard to its page, told apart by <c>kind</c>. The server builds every
/// one of these and the page reads them back, so both compile against this one list.
/// </summary>
/// <remarks>
/// <para>
/// Not abstract: a kind the reader does not know is read as this base record and ignored, which is
/// what lets the dashboard add a kind without breaking an open page of an older build.
/// </para>
/// <para>
/// One kind is missing: <c>message</c>, a run's own message passed through as the run wrote it. Its
/// payload is Core's <c>DashboardMessage</c>, which this project cannot reference (the page must not
/// bring Core into the browser), so the server splices it as bytes and the page declares its own record
/// for it.
/// </para>
/// </remarks>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind", IgnoreUnrecognizedTypeDiscriminators = true)]
[JsonDerivedType(typeof(SessionMessage), "session")]
[JsonDerivedType(typeof(RemovedMessage), "removed")]
[JsonDerivedType(typeof(ReplayedMessage), "replayed")]
[JsonDerivedType(typeof(ProjectMessage), "project")]
[JsonDerivedType(typeof(ProjectRemovedMessage), "projectRemoved")]
[JsonDerivedType(typeof(FoldersMessage), "folders")]
[JsonDerivedType(typeof(CatalogProblemMessage), "catalogProblem")]
[JsonDerivedType(typeof(TestsMessage), "tests")]
[JsonDerivedType(typeof(OutputMessage), "output")]
[JsonDerivedType(typeof(LaunchMessage), "launch")]
[JsonDerivedType(typeof(LaunchRefusedMessage), "launchRefused")]
[JsonDerivedType(typeof(FolderSuggestionsMessage), "folderSuggestions")]
[JsonDerivedType(typeof(FolderListingMessage), "folderListing")]
[JsonDerivedType(typeof(FolderPreviewMessage), "folderPreview")]
[JsonDerivedType(typeof(TestSourceResultMessage), "testSourceResult")]
[JsonDerivedType(typeof(HistoryMessage), "history")]
[JsonDerivedType(typeof(HistoryChangedMessage), "historyChanged")]
[JsonDerivedType(typeof(StoredSessionMessage), "storedSession")]
[JsonDerivedType(typeof(RunGoneMessage), "runGone")]
[JsonDerivedType(typeof(ProjectResultsMessage), "projectResults")]
[JsonDerivedType(typeof(RecentRunsMessage), "recentRuns")]
[JsonDerivedType(typeof(SettingsMessage), "settings")]
[JsonDerivedType(typeof(VariablesMessage), "variables")]
[JsonDerivedType(typeof(VariablesRefusedMessage), "variablesRefused")]
[JsonDerivedType(typeof(ProjectSettingsMessage), "projectSettings")]
public record UiMessage;

/// <summary>A run appeared, or its status changed.</summary>
public sealed record SessionMessage(SessionView Session) : UiMessage;

/// <summary>The dashboard forgot a run: it keeps the newest twenty.</summary>
public sealed record RemovedMessage(string Id) : UiMessage;

/// <summary>
/// The end of a newly opened page's catch-up. The page picks the tab it opens on from everything it
/// was replayed, and without this it could only guess when that was.
/// </summary>
public sealed record ReplayedMessage : UiMessage;

public sealed record ProjectMessage(ProjectView Project) : UiMessage;

public sealed record ProjectRemovedMessage(string Id) : UiMessage;

/// <summary>
/// The folders on the list. <see cref="Home"/> is the folder <c>~</c> stands for, for display only: the
/// page shows <c>~/work/acme</c> rather than a full path it has no other way to shorten.
/// </summary>
public sealed record FoldersMessage(IReadOnlyList<FolderView> Folders, string? Note, string Home) : UiMessage;

public sealed record CatalogProblemMessage(string Message) : UiMessage;

/// <summary>
/// A project's tests. While a listing runs the page is told only that it is busy (<see cref="Listing"/>
/// is null), and keeps showing what it had; the listing it then gets replaces that.
/// </summary>
public sealed record TestsMessage(string Id, TestListing? Listing, bool Busy) : UiMessage;

/// <summary>Build and list output for a project's Output panel; <see cref="Reset"/> starts a new build's.</summary>
public sealed record OutputMessage(string Id, IReadOnlyList<string> Lines, bool Reset) : UiMessage;

/// <summary>A run the dashboard started for a project, as it builds, runs and ends.</summary>
public sealed record LaunchMessage(string Id, LaunchView Launch) : UiMessage;

/// <summary>Why a run the page asked for was not started.</summary>
public sealed record LaunchRefusedMessage(string Id, string Reason) : UiMessage;

/// <summary>Suggestions for the folder the asking page is typing, as it types. Sent to that page only.</summary>
public sealed record FolderSuggestionsMessage(string Path, IReadOnlyList<string> Names, string? Problem) : UiMessage;

/// <summary>
/// One folder as the asking page browses it. <see cref="Path"/> is the path as it was asked, so a
/// page that has since moved on can tell this answer from the one it is waiting for.
/// </summary>
public sealed record FolderListingMessage(string Path, FolderListing Listing) : UiMessage;

/// <summary>
/// Part of a folder preview, sent to the asking page only. Batches of <see cref="Found"/> arrive with
/// <see cref="Done"/> false; the last one has none and says how many there were in total
/// (<see cref="Count"/>), why the search may be incomplete, and the full folder it searched, which is
/// how the page knows the folder is already on the list.
/// </summary>
public sealed record FolderPreviewMessage(
    string PreviewId,
    IReadOnlyList<PreviewedProject> Found,
    bool Done,
    int? Count = null,
    bool? Truncated = null,
    string? Problem = null,
    string? Folder = null) : UiMessage;

/// <summary>
/// The answer to one page's <c>testSource</c>, sent to that page only and matched by
/// <see cref="RequestId"/>, because two panels can ask at once and a slow read must not land in the wrong one.
/// </summary>
public sealed record TestSourceResultMessage(string RequestId, bool Ok, string? Problem, TestSource? Source) : UiMessage;

/// <summary>
/// A page of past runs, newest first, sent to the page that asked. <see cref="ProjectPath"/> and
/// <see cref="Before"/> repeat the question, so an answer to a filter the reader has since changed is
/// told from the one they are waiting for, and a later page is added rather than shown in place of the first.
/// </summary>
public sealed record HistoryMessage(string? ProjectPath, DateTimeOffset? Before, IReadOnlyList<RunSummaryView> Runs, bool More) : UiMessage;

/// <summary>
/// A run was added to history, or runs were dropped from it. The page asks for what it shows again.
/// <see cref="RunId"/> is the run that was just kept, when it was one: a page holding that run knows
/// from this, whatever its list is filtered to, that the run is history's now.
/// </summary>
public sealed record HistoryChangedMessage(string? RunId = null) : UiMessage;

/// <summary>
/// A past run the page asked to open. Its messages follow as <c>message</c>, exactly as a live run's
/// do. A kind of its own because the page must not take it for a run that has just appeared.
/// </summary>
public sealed record StoredSessionMessage(SessionView Session) : UiMessage;

/// <summary>The run the page asked for is not kept any more.</summary>
public sealed record RunGoneMessage(string Id) : UiMessage;

/// <summary>Each test's newest stored result in one project.</summary>
public sealed record ProjectResultsMessage(string Id, IReadOnlyList<LatestResultView> Results) : UiMessage;

/// <summary>
/// A project's newest kept runs, newest first, for its card on the Projects page. Sent to the asking
/// page only, and keyed by the project file: the store knows runs by where they were built from.
/// </summary>
public sealed record RecentRunsMessage(string ProjectPath, IReadOnlyList<RunSummaryView> Runs) : UiMessage;

/// <summary>
/// The dashboard's own settings, which every page shares. <see cref="HistoryKept"/> is false when the
/// store could not be opened; <see cref="Problem"/> then says why.
/// </summary>
public sealed record SettingsMessage(int RetentionDays, bool HistoryKept, string? Problem) : UiMessage;

/// <summary>
/// Every variable set a project's runs are handed, sent to every page when one changes. A secret
/// arrives with no value: the page shows that it is set and can replace it, never read it.
/// </summary>
public sealed record VariablesMessage(string Id, IReadOnlyList<VariableSetView> Sets) : UiMessage
{
    /// <summary>
    /// The save this answers, as the page that asked named it; null when nobody's save was the cause.
    /// A page is sent the sets again when it reconnects, and must not take that for its own save landing.
    /// </summary>
    public string? RequestId { get; init; }
}

/// <summary>Why a set the page asked to save was not saved, sent to that page only; nothing changed.</summary>
public sealed record VariablesRefusedMessage(string Id, string? Environment, string Reason) : UiMessage;

/// <summary>
/// The answer to one page's <c>projectSettings</c>, sent to that page only and matched by
/// <see cref="RequestId"/>: either the settings, or why there are none.
/// </summary>
public sealed record ProjectSettingsMessage(string RequestId, string Id, SettingsView? Settings, string? Problem) : UiMessage;

/// <summary>Which stream a binary frame for the page belongs to: the JSON in front of the run's frame.</summary>
public sealed record FrameMeta(string Run, string TestId, string Name);

using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard;

/// <summary>What the dashboard sends its own page.</summary>
internal static class UiMessages
{
    public static byte[] Session(SessionView view) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "session", session = view }, DashboardProtocol.Json);

    public static byte[] Removed(string id) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "removed", id }, DashboardProtocol.Json);

    public static byte[] Project(ProjectView view) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "project", project = view }, DashboardProtocol.Json);

    public static byte[] ProjectRemoved(string id) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "projectRemoved", id }, DashboardProtocol.Json);

    /// <summary>Suggestions for the folder the page is typing, as it types.</summary>
    public static byte[] FolderSuggestions(string path, FolderSuggestions s) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "folderSuggestions", path, names = s.Names, problem = s.Problem }, DashboardProtocol.Json);

    /// <summary>A batch of projects a folder preview found; more may follow before <see cref="FolderPreviewDone"/>.</summary>
    public static byte[] FolderPreviewFound(string previewId, IReadOnlyList<PreviewedProject> found) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "folderPreview", previewId, found, done = false }, DashboardProtocol.Json);

    /// <summary>
    /// The end of a folder preview: how many projects it found in total, why it may be incomplete, and
    /// the full folder it searched, which is how the page knows the folder is already on the list.
    /// </summary>
    public static byte[] FolderPreviewDone(string previewId, FolderPreview p) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "folderPreview", previewId, found = Array.Empty<PreviewedProject>(), done = true, count = p.Found, truncated = p.Truncated, problem = p.Problem, folder = p.Folder }, DashboardProtocol.Json);

    /// <summary>
    /// The answer to one page's <c>testSource</c>, sent to that page only and matched by <c>requestId</c>,
    /// because two panels can ask at once and a slow read must not land in the wrong one.
    /// </summary>
    public static byte[] TestSourceResult(string requestId, SourceResult r) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "testSourceResult", requestId, ok = r.Source is not null, problem = r.Problem, source = r.Source }, DashboardProtocol.Json);

    /// <summary>
    /// The folders on the list. <c>home</c> is the folder <c>~</c> stands for, for display only: the page
    /// shows <c>~/work/acme</c> rather than a full path it has no other way to shorten.
    /// </summary>
    public static byte[] Folders(IReadOnlyList<FolderView> folders, string? note) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "folders", folders, note, home = ProjectCatalog.ExpandHome("~") }, DashboardProtocol.Json);

    public static byte[] CatalogProblem(string message) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "catalogProblem", message }, DashboardProtocol.Json);

    /// <summary>
    /// A project's tests. While a listing runs the page is told only that it is busy, and keeps showing
    /// what it had; the listing it then gets replaces that.
    /// </summary>
    public static byte[] Tests(string id, TestListing? listing, bool busy) => busy
        ? JsonSerializer.SerializeToUtf8Bytes(new { kind = "tests", id, busy }, DashboardProtocol.Json)
        : JsonSerializer.SerializeToUtf8Bytes(new { kind = "tests", id, listing, busy }, DashboardProtocol.Json);

    /// <summary>Build and list output for a project's Output panel; <paramref name="reset"/> starts a new build's.</summary>
    public static byte[] Output(string id, IReadOnlyList<string> lines, bool reset) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "output", id, lines, reset }, DashboardProtocol.Json);

    /// <summary>A run the dashboard started for a project, as it builds, runs and ends.</summary>
    public static byte[] Launch(string id, LaunchView launch) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "launch", id, launch }, DashboardProtocol.Json);

    /// <summary>Why a run the page asked for was not started.</summary>
    public static byte[] LaunchRefused(string id, string reason) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "launchRefused", id, reason }, DashboardProtocol.Json);

    /// <summary>
    /// The end of a newly opened page's catch-up. The page picks the tab it opens on from everything it
    /// was replayed, and without this it could only guess when that was.
    /// </summary>
    public static byte[] Replayed() =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "replayed" }, DashboardProtocol.Json);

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
        var meta = JsonSerializer.SerializeToUtf8Bytes(new { run, testId, name = session }, DashboardProtocol.Json);
        var message = new byte[4 + meta.Length + runFrame.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(message, (uint)meta.Length);
        meta.CopyTo(message, 4);
        runFrame.CopyTo(message, 4 + meta.Length);
        return message;
    }
}

using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Precept.Dashboard.History;

namespace Precept.Dashboard;

/// <summary>Serves a file a run reported as a test's artifact, and nothing else.</summary>
internal static class ArtifactEndpoint
{
    // The disk's own rule. On a case-insensitive disk a path that differs only by case names the same
    // file, and refusing it would only break a page that spelled it back differently.
    public static readonly StringComparer PathComparer =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    public static IResult Serve(HttpContext context, SessionStore store, RunStore? history, string? run, string? path)
    {
        var headers = context.Response.Headers;
        headers.CacheControl = "no-store";
        headers.XContentTypeOptions = "nosniff";

        // An artifact is a test's output and can hold anything, an HTML page included. Sandboxed, it runs
        // no script under the dashboard's origin however a browser comes to open it.
        headers.ContentSecurityPolicy = "sandbox";

        if (!IsServable(store, history, run, path))
        {
            return Results.NotFound();
        }

        var contentType = ContentTypes.TryGetContentType(path, out var known) ? known : "application/octet-stream";
        return Results.File(path, contentType, enableRangeProcessing: true);
    }

    /// <summary>A trace the viewer may load: the same allow-list, answered with a viewer URL instead of the file.</summary>
    public static IResult IssueTrace(SessionStore store, RunStore? history, TraceViewer viewer, int viewerPort, string? run, string? path) =>
        IsServable(store, history, run, path)
            ? Results.Json(new { url = $"http://127.0.0.1:{viewerPort}/index.html?trace=/t/{viewer.Issue(path)}" })
            : Results.NotFound();

    public static bool IsServable(SessionStore store, RunStore? history, string? run, [NotNullWhen(true)] string? path)
    {
        if (string.IsNullOrEmpty(run) || string.IsNullOrEmpty(path))
        {
            return false;
        }

        bool reported;
        lock (store.Gate)
        {
            reported = store.Sessions.FirstOrDefault(s => s.Id == run)?.ArtifactPaths.Contains(path) == true;
        }

        // A run the page no longer holds is still a run: its record said which files it wrote, and
        // the store kept that list.
        if (!reported && history is not null)
        {
            try
            {
                reported = history.Reported(run, path);
            }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                reported = false;
            }
        }

        // One answer for an unknown run, an unreported path and a deleted file, so the route never
        // tells anyone which files exist. The path is matched as sent and never normalized, so a
        // detour through ".." cannot turn into a match.
        // A file that has become a link since its run reported it is not served: the path was judged
        // where it led then, not where a link put in its place leads now.
        return reported && File.Exists(path) && new FileInfo(path).LinkTarget is null;
    }
}

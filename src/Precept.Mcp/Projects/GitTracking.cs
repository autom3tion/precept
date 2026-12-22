using System.ComponentModel;
using System.Diagnostics;
using Precept.Tooling.Projects;

namespace Precept.Mcp.Projects;

/// <summary>How git treats a file.</summary>
internal enum GitState
{
    /// <summary>Not in a repository, or git could not say. Nothing is reported from this.</summary>
    Unknown,

    /// <summary>Ignored, which is where a file of secrets belongs.</summary>
    Ignored,

    /// <summary>Neither tracked nor ignored: one <c>git add .</c> from being committed.</summary>
    NotIgnored,

    /// <summary>Committed or staged.</summary>
    Tracked,
}

/// <summary>Asks git about one file.</summary>
internal static class GitTracking
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    /// <summary>The file's state, or <see cref="GitState.Unknown"/> where git is absent, slow or has no repository.</summary>
    public static async Task<GitState> StateAsync(string path, CancellationToken ct) =>
        await ExitCodeAsync(path, ct, "ls-files", "--error-unmatch") switch
        {
            0 => GitState.Tracked,
            1 => await ExitCodeAsync(path, ct, "check-ignore", "-q") switch
            {
                0 => GitState.Ignored,
                1 => GitState.NotIgnored,
                _ => GitState.Unknown,
            },
            _ => GitState.Unknown,
        };

    private static async Task<int?> ExitCodeAsync(string path, CancellationToken ct, params string[] command)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = Path.GetDirectoryName(path)! };

        foreach (var argument in (string[])[.. command, "--", Path.GetFileName(path)])
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            return (await MsBuildEvaluator.RunAsync(start, Limit, ct))?.ExitCode;
        }
        catch (Win32Exception)
        {
            // Git is not installed.
            return null;
        }
    }
}

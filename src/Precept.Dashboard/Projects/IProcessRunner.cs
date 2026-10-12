namespace Precept.Dashboard.Projects;

/// <summary>A process to start: never a shell command line, so nothing in it is ever re-parsed.</summary>
internal sealed record ProcessSpec(
    string FileName,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment);

internal interface IRunningProcess
{
    /// <summary>The operating system's id for the process, which a run started by it writes in its record.</summary>
    int Id { get; }

    /// <summary>The exit code. Completes once the process has exited and its output has been delivered.</summary>
    Task<int> Exited { get; }

    /// <summary>Ends the process and everything it started. Safe to call twice, or after it exited.</summary>
    void Kill();
}

/// <summary>Starts the builds and test apps the dashboard runs; a seam so the lister is testable without them.</summary>
internal interface IProcessRunner
{
    /// <summary>Starts <paramref name="spec"/>; <paramref name="onLine"/> gets stdout and stderr, one line at a time.</summary>
    IRunningProcess Start(ProcessSpec spec, Action<string> onLine);
}

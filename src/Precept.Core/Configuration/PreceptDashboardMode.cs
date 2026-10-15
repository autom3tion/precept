namespace Precept;

/// <summary>
/// Whether a run can be followed by <c>precept-dashboard</c>: it opens a pipe the dashboard
/// connects to, and leaves a record of itself in <c>PreceptRuns</c> beside the test app. Set as
/// <c>Dashboard</c>.
/// </summary>
public enum PreceptDashboardMode
{
    /// <summary>
    /// On a developer's machine, and off on a build agent. The default: the dashboard is a local
    /// tool, so an agent has nobody to follow its run and no use for the record.
    /// </summary>
    Auto,

    /// <summary>
    /// Off everywhere. The run opens no pipe and writes no record, for a machine whose policy
    /// allows neither, or a suite that does not want its logs written down a second time.
    /// </summary>
    Never,

    /// <summary>
    /// On everywhere, a build agent included — for an agent whose <c>PreceptRuns</c> folder is
    /// collected and opened in a dashboard later.
    /// </summary>
    Always,
}

namespace Precept;

/// <summary>
/// Whether a local run streams itself to a running <c>precept-dashboard</c>, bound from the
/// <c>Dashboard</c> section of <c>precept.json</c>.
/// </summary>
/// <remarks>
/// A run on a build agent never looks for a dashboard, whatever this says. The tool is for a
/// developer's machine, and <see cref="PreceptSettings.IsContinuousIntegration"/> decides which
/// machine this is.
/// </remarks>
public sealed class PreceptDashboardSettings
{
    /// <summary>
    /// Looks for a running dashboard and streams the run to it. With no dashboard running, looking
    /// costs one file check every two seconds.
    /// </summary>
    public bool Enabled { get; set; } = true;
}

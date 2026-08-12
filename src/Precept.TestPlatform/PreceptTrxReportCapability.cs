using Microsoft.Testing.Extensions.TrxReport.Abstractions;

namespace Precept.TestPlatform;

/// <summary>
/// Tells the platform that Precept can enrich its result nodes with the properties a TRX report is
/// built from. Without it the TRX writer warns that the report will be incomplete, and falls back to
/// whatever it can infer from the generic node properties.
/// </summary>
/// <remarks>
/// The platform calls <see cref="Enable"/> only when a TRX report was actually asked for, so a run
/// without <c>--report-trx</c> pays nothing for the extra properties.
/// </remarks>
internal sealed class PreceptTrxReportCapability : ITrxReportCapability
{
    /// <inheritdoc />
    public bool IsSupported => true;

    /// <summary>Whether the run is writing a TRX report, and the nodes should carry its properties.</summary>
    public bool IsEnabled { get; private set; }

    /// <inheritdoc />
    public void Enable() => IsEnabled = true;
}

using MudBlazor;
using Precept.Dashboard.Client.Catalog;

namespace Precept.Dashboard.Client.Theme;

/// <summary>How one status is drawn: a theme colour, an icon, the word for it, and its class in the stylesheet.</summary>
internal sealed record StatusLook(Color Color, string Icon, string Label, string Tone);

/// <summary>
/// The one place a status becomes a colour and a shape. Each has an icon of its own as well as a
/// colour, because about one reader in twelve cannot tell the red from the green.
/// </summary>
internal static class StatusStyle
{
    private static readonly StatusLook Idle = new(Color.Default, Icons.Material.Outlined.Circle, "not run", "idle");
    private static readonly StatusLook Passed = new(Color.Success, Icons.Material.Filled.CheckCircle, "passed", "passed");
    private static readonly StatusLook Failed = new(Color.Error, Icons.Material.Filled.Cancel, "failed", "failed");
    private static readonly StatusLook Skipped = new(Color.Warning, Icons.Material.Filled.RemoveCircle, "skipped", "skipped");
    private static readonly StatusLook Running = new(Color.Primary, Icons.Material.Filled.PlayCircle, "running", "running");
    private static readonly StatusLook Stopped = new(Color.Default, Icons.Material.Filled.StopCircle, "stopped", "stopped");

    public static StatusLook Of(TestStatus status) => status switch
    {
        TestStatus.Passed => Passed,
        TestStatus.Failed => Failed,
        TestStatus.Skipped => Skipped,
        TestStatus.Running => Running,
        TestStatus.Stopped => Stopped,
        _ => Idle,
    };
}

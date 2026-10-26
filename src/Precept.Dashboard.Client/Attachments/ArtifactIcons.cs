using MudBlazor;

namespace Precept.Dashboard.Client.Attachments;

/// <summary>The pictures the artifact views use, by the names <see cref="ArtifactInfo.Icon"/> gives.</summary>
internal static class ArtifactIcons
{
    public static string Of(string name) => name switch
    {
        "trace" => Icons.Material.Outlined.Timeline,
        "video" => Icons.Material.Outlined.Movie,
        "image" => Icons.Material.Outlined.Image,
        "network" => Icons.Material.Outlined.Language,
        "text" => Icons.Material.Outlined.Description,
        "copy" => Icons.Material.Outlined.ContentCopy,
        "check" => Icons.Material.Filled.Check,
        "external" => Icons.Material.Outlined.OpenInNew,
        _ => Icons.Material.Outlined.InsertDriveFile,
    };
}

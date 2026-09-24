using System.Text.RegularExpressions;

namespace Precept.Dashboard.Client.Catalog;

/// <summary>
/// The "Open in" link that hands a test's file to the reader's editor. The dashboard never opens
/// anything itself: the browser asks before passing the link on.
/// </summary>
public static partial class EditorLinks
{
    /// <summary>The link for <paramref name="editor"/> (one of <c>Preferences.Editors</c>), or null for "None".</summary>
    public static string? For(string editor, string absolutePath, int line)
    {
        var path = EncodePath(absolutePath);
        return editor switch
        {
            "vscode" => $"vscode://file{path}:{line}",
            "vscode-insiders" => $"vscode-insiders://file{path}:{line}",
            "cursor" => $"cursor://file{path}:{line}",
            "rider" => $"jetbrains://rider/navigate/reference?path={Uri.EscapeDataString(absolutePath)}&line={line}",
            _ => null,
        };
    }

    // Windows paths become /C:/dir/file, the form VS Code's file handler reads; each segment is encoded
    // so a space or # in a folder name cannot end the path early.
    private static string EncodePath(string absolutePath)
    {
        var slashed = absolutePath.Replace('\\', '/');
        var rooted = DriveRoot().IsMatch(slashed) ? "/" + slashed : slashed;
        var segments = rooted.Split('/');
        return string.Join('/', segments.Select((s, i) => i == 1 && Drive().IsMatch(s) ? s : Uri.EscapeDataString(s)));
    }

    [GeneratedRegex(@"^[A-Za-z]:/")]
    private static partial Regex DriveRoot();

    [GeneratedRegex(@"^[A-Za-z]:$")]
    private static partial Regex Drive();
}

using System.Globalization;

namespace Precept.Dashboard.Client.Browser;

/// <summary>
/// What the reader chose on this browser, remembered across visits. Kept per browser on purpose: the
/// machine that clicks "Open in" is the one whose editor opens, and a panel width suits one screen.
/// </summary>
/// <remarks>
/// The storage names are the JavaScript page's, so a choice made on either page carries over to the
/// other. Every read survives a missing or unreadable value by falling back to the default.
/// </remarks>
internal sealed class Preferences(IPageStorage storage)
{
    public const string DefaultEditor = "vscode";

    /// <summary>The editors an "Open in" link can hand a file to, as (id, label).</summary>
    public static readonly IReadOnlyList<(string Id, string Label)> Editors =
    [
        ("vscode", "VS Code"),
        ("vscode-insiders", "VS Code Insiders"),
        ("cursor", "Cursor"),
        ("rider", "JetBrains Rider"),
        ("none", "None"),
    ];

    private const string EditorName = "precept-dashboard-editor";
    private const string DetailWidthName = "precept-dashboard-panel";
    private const string ListWidthName = "precept-dashboard-side";
    private const string SortName = "precept-dashboard-sort";
    private const string GridSizeName = "precept-dashboard-grid-size";

    /// <summary>The editor "Open in" links go to; one of <see cref="Editors"/>.</summary>
    public string Editor
    {
        get => storage.Read(EditorName) is { } id && Editors.Any(e => e.Id == id) ? id : DefaultEditor;
        set => storage.Write(EditorName, value);
    }

    /// <summary>The project page's detail panel width in pixels, or null for the page's default.</summary>
    public int? DetailWidth
    {
        get => ReadPixels(DetailWidthName);
        set => WritePixels(DetailWidthName, value);
    }

    /// <summary>The project page's suite list width in pixels, or null for the page's default.</summary>
    public int? ListWidth
    {
        get => ReadPixels(ListWidthName);
        set => WritePixels(ListWidthName, value);
    }

    /// <summary>True to list a project's tests A to Z, false to keep the order of the source.</summary>
    public bool SortAlphabetically
    {
        get => storage.Read(SortName) == "az";
        set => storage.Write(SortName, value ? "az" : "source");
    }

    /// <summary>The Grid's tile size as the JavaScript page names it, or null for its default.</summary>
    public string? GridSize
    {
        get => storage.Read(GridSizeName);
        set
        {
            if (value is null)
            {
                storage.Remove(GridSizeName);
            }
            else
            {
                storage.Write(GridSizeName, value);
            }
        }
    }

    private int? ReadPixels(string name) =>
        int.TryParse(storage.Read(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pixels) && pixels > 0 ? pixels : null;

    private void WritePixels(string name, int? pixels)
    {
        if (pixels is { } value)
        {
            storage.Write(name, value.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            storage.Remove(name);
        }
    }
}

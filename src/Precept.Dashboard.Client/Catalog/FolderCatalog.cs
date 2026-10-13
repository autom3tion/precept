using Precept.Dashboard.Client.Connection;
using Precept.Dashboard.Client.Feedback;
using Precept.Dashboard.Client.State;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard.Client.Catalog;

/// <summary>
/// The folders the dashboard searches for projects: which folder dialog is open, and the commands they
/// send. A folder just added is announced once its first search has ended, with what it found rather
/// than what the preview promised; the dialog that added it has closed by then.
/// </summary>
internal sealed class FolderCatalog(ProjectsState projects, ICommandChannel connection, Toasts toasts, RenderSchedule schedule)
{
    // Resolved path -> the text the reader typed, for folders added and not yet announced.
    private readonly Dictionary<string, string> _addedWaiting = [];

    /// <summary>Raised after every <c>folders</c> message, for the Manage folders dialog.</summary>
    public event Action? FoldersChanged;

    public bool AddOpen { get; private set; }

    /// <summary>The Add folder dialog's model while it is open: its suggestions and preview are answered to it.</summary>
    public AddFolderModel? AddDialog { get; set; }

    /// <summary>The Add folder dialog's browser while it is open: the listings it asks for are answered to it.</summary>
    public FolderBrowserModel? Browser { get; set; }

    public bool ManageOpen { get; private set; }

    public IReadOnlyList<FolderView> Folders => projects.Folders;

    public string? Note => projects.Note;

    public FolderView? ViewOf(string path) => projects.Folders.FirstOrDefault(f => f.Path == path);

    /// <summary>"~/work/acme" for a folder under home; anything else as it is. Where it shows, the full path is its title.</summary>
    public string Short(string path)
    {
        var home = projects.Home;
        if (string.IsNullOrEmpty(home) || !path.StartsWith(home, StringComparison.Ordinal))
        {
            return path;
        }

        var rest = path[home.Length..];
        return rest.Length == 0 ? "~" : rest[0] is '/' or '\\' ? "~" + rest : path;
    }

    public void OpenAdd()
    {
        AddOpen = true;
        schedule.Request();
    }

    public void CloseAdd()
    {
        AddOpen = false;
        schedule.Request();
    }

    public void OpenManage()
    {
        ManageOpen = true;
        schedule.Request();
    }

    public void CloseManage()
    {
        ManageOpen = false;
        schedule.Request();
    }

    public bool Send(string kind, string? path) => connection.Send(new UiCommand(kind, null, null, null, null, path, null));

    public bool Preview(string previewId, string? path) =>
        connection.Send(new UiCommand("previewFolder", null, null, null, null, path, null) { PreviewId = previewId });

    /// <summary>A folder was asked to be added: announced once its first search ends.</summary>
    public void Added(string folder, string label) => _addedWaiting[folder] = label;

    /// <summary>Called on every <c>folders</c> message.</summary>
    public void OnFolders()
    {
        AnnounceAdded();
        AddDialog?.OnFolders();
        FoldersChanged?.Invoke();
    }

    /// <summary>Says "N projects added" for each folder whose first search has ended.</summary>
    public void AnnounceAdded()
    {
        foreach (var (path, label) in _addedWaiting.ToList())
        {
            if (ViewOf(path) is not { } view)
            {
                _addedWaiting.Remove(path);
                continue;
            }

            // A folder just put on the list shows up once before its search starts, idle and never searched.
            if (view.Searching is not null || view.SearchedAt is null)
            {
                continue;
            }

            _addedWaiting.Remove(path);
            toasts.Show($"{label}: {Plural(view.ProjectCount, "project")} added", ToastKind.Success);
        }
    }

    public static string Plural(int count, string word) => $"{count} {word}{(count == 1 ? "" : "s")}";
}

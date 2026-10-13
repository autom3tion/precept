using Precept.Dashboard.Projects;

namespace Precept.Dashboard.Client.Catalog;

/// <summary>
/// Where the reader is in the Add folder dialog's browser. It only knows folders: which one is
/// shown and which one was asked for. Searching a folder for test projects, knowing whether it is
/// already listed, and adding it are the add dialog's, so arriving somewhere hands that folder on.
/// </summary>
internal sealed class FolderBrowserModel
{
    private readonly FolderCatalog _folders;
    private readonly AddFolderModel _add;
    private readonly Action _redraw;
    private bool _unsent;

    public FolderBrowserModel(FolderCatalog folders, AddFolderModel add, Action redraw)
    {
        _folders = folders;
        _add = add;
        _redraw = redraw;
        add.Resolved += Follow;
    }

    /// <summary>The folder on screen: the last one the dashboard listed for the path waited for.</summary>
    public FolderListing? Listing { get; private set; }

    /// <summary>
    /// The way back up from where the reader is. A folder that could not be listed has no path of its
    /// own to break into parts, so the parts of the last folder that could be stay: a dead end must
    /// not take the way out with it.
    /// </summary>
    public IReadOnlyList<FolderEntry> Crumbs { get; private set; } = [];

    /// <summary>The path last asked for. An answer for any other is for a folder the reader has left.</summary>
    public string? Asked { get; private set; }

    public bool Loading { get; private set; }

    /// <summary>Starts at the home folder: no path asks for it.</summary>
    public void Open() => Go("");

    public void Go(string path)
    {
        Asked = path;
        Loading = true;
        _unsent = !_folders.Send("browseFolder", path);
        _redraw();
    }

    public void OnListing(FolderListingMessage m)
    {
        if (m.Path != Asked)
        {
            return;
        }

        Loading = false;
        Listing = m.Listing;
        if (m.Listing.Problem is null)
        {
            Crumbs = m.Listing.Crumbs;
        }

        // Handed on unless the add dialog is already there: it is, when a pasted path brought the
        // browser here, and searching the folder again would only restart what it has just finished.
        if (m.Listing is { Problem: null, Folder: { } folder } && _add.Preview?.Folder != folder)
        {
            _add.Show(folder);
        }

        _redraw();
    }

    /// <summary>The connection opened: a question asked before it is asked now.</summary>
    public void OnOpen()
    {
        if (_unsent && Asked is { } path)
        {
            Go(path);
        }
    }

    public void Closed() => _add.Resolved -= Follow;

    // A path pasted or typed in the field resolved to a folder: show that folder's folders too.
    private void Follow(string folder)
    {
        if (Listing?.Folder != folder && Asked != folder)
        {
            Go(folder);
        }
    }
}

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

    // What the field held when the folder on its way was asked for.
    private string _fieldWhenAsked = "";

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
        _fieldWhenAsked = _add.Text;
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
        // And not over something typed since the click: the answer is late, the typing is newer.
        if (m.Listing is { Problem: null, Folder: { } folder } && _add.Preview?.Folder != folder && _add.Text == _fieldWhenAsked)
        {
            if (IsWide(m.Listing))
            {
                _add.Hold(folder);
            }
            else
            {
                _add.Show(folder);
            }
        }

        _redraw();
    }

    /// <summary>Searches the folder on screen for test projects: for home or a root, which are not searched on arrival.</summary>
    public void SearchHere()
    {
        if (Listing is { Problem: null, Folder: { } folder })
        {
            _add.Show(folder);
        }
    }

    /// <summary>The connection dropped: an answer still owed died with it.</summary>
    public void OnReconnect() => _unsent |= Loading;

    // Home is every checkout the reader has and a root is the whole disk: shown, and searched only when asked.
    private static bool IsWide(FolderListing listing) =>
        listing.Parent is null || listing.Folder == listing.Places.FirstOrDefault()?.Path;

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

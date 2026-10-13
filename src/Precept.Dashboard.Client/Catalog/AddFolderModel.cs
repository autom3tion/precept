using Precept.Dashboard.Client.Feedback;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard.Client.Catalog;

/// <summary>The folder preview under the path field: what a search of the typed folder found so far.</summary>
public sealed class FolderPreviewState(string id, string path)
{
    private readonly List<PreviewedProject> _found = [];

    public string Id { get; } = id;

    public string Path { get; } = path;

    public IReadOnlyList<PreviewedProject> Found => _found;

    public bool Done { get; set; }

    public int Count { get; set; }

    public bool Truncated { get; set; }

    public string? Problem { get; set; }

    /// <summary>The path the search resolved to, the form a folder on the list carries.</summary>
    public string? Folder { get; set; }

    /// <summary>Asked before the page's first connection opened; asked again once it does.</summary>
    public bool Unsent { get; set; }

    public void Add(IEnumerable<PreviewedProject> found) => _found.AddRange(found);

    public void ClearFound() => _found.Clear();
}

/// <summary>
/// The Add folder dialog, without its markup: the path field's suggestions, the preview of what a
/// folder holds, and adding it. Every path is typed by the reader and every name read from their
/// disk; the dialog only ever shows them as text.
/// </summary>
internal sealed class AddFolderModel(FolderCatalog folders, Toasts toasts, Action redraw)
{
    private static readonly TimeSpan SuggestAfter = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan PreviewAfter = TimeSpan.FromMilliseconds(400);

    // Bumped for every preview sent and every keystroke: a result for any id but the newest is for a
    // path the field no longer holds, and would show one folder's projects under another's name.
    private int _previewSequence;

    private CancellationTokenSource? _suggestTimer;
    private CancellationTokenSource? _previewTimer;
    private IReadOnlyList<string> _names = [];
    private string _head = "";
    private bool _suggestUnsent;
    private bool _reconnected;

    // The field holds a folder the reader browsed to, not a path they typed.
    private bool _browsed;

    // While an add is on its way: the folder, what to call it, and the note showing when Add was pressed.
    private (string Folder, string Label, string? Note)? _pending;

    public string Text { get; private set; } = "";

    /// <summary>The highlighted suggestion; -1 is the text as typed.</summary>
    public int Active { get; private set; } = -1;

    /// <summary>A preview finished and found its folder: the browser goes there when the path was pasted or typed.</summary>
    public event Action<string>? Resolved;

    /// <summary>
    /// Puts a folder the reader browsed to in the field and searches it at once. Not
    /// <see cref="Changed"/>: nobody is typing, so there is nothing to wait for and no completions to offer.
    /// </summary>
    public void Show(string folder)
    {
        _browsed = true;
        Text = folder;
        Dismissed = true;
        Active = -1;
        AddError = null;
        SuggestProblem = null;
        Suggesting = false;
        _suggestTimer?.Cancel();
        _previewTimer?.Cancel();
        Preview = null;
        StartPreview();
    }

    /// <summary>
    /// Puts a folder in the field without searching it: home, or a root. Those are every checkout
    /// the reader has, or the whole disk, and the dialog opens on one of them; searched on arrival
    /// that was a deep walk on every open and one keypress from adding all of it. The reader goes
    /// inside, or asks for the search.
    /// </summary>
    public void Hold(string folder)
    {
        _browsed = true;
        Text = folder;
        Dismissed = true;
        Active = -1;
        AddError = null;
        SuggestProblem = null;
        Suggesting = false;
        _suggestTimer?.Cancel();
        _previewTimer?.Cancel();

        // An answer still on its way for the folder before this one is no longer for what the field holds.
        _previewSequence++;
        Preview = null;
        redraw();
    }

    /// <summary>A folder is in the field that the reader browsed to and that has not been searched.</summary>
    public bool Held => _browsed && Preview is null && Text.Length > 0;

    public bool Dismissed { get; private set; }

    public bool Suggesting { get; private set; }

    public string? SuggestProblem { get; private set; }

    public string? AddError { get; private set; }

    public FolderPreviewState? Preview { get; private set; }

    public bool IsAdding => _pending is not null;

    /// <summary>The suggestions for what is typed now: kept while the reader types on in the same folder, narrowed until the next answer.</summary>
    public IReadOnlyList<string> Matches
    {
        get
        {
            if (HeadOf(Text) != _head)
            {
                return [];
            }

            var tail = Text[_head.Length..];
            return [.. _names.Where(n => n.StartsWith(tail, StringComparison.OrdinalIgnoreCase))];
        }
    }

    public IReadOnlyList<string> Shown => Dismissed ? [] : Matches;

    /// <summary>The folder is on the list already: Add becomes "Search again".</summary>
    public bool Listed => Preview is { Done: true, Folder: { } folder } && folders.ViewOf(folder) is not null;

    /// <summary>
    /// The problem under the field. A path still being typed is not yet a mistake: while a suggestion
    /// for it is showing, or one is on its way, the preview's complaint about it ("No folder here.")
    /// waits. A picked folder has closed the list, so what the preview found wrong with it shows.
    /// </summary>
    public string? ProblemText =>
        AddError
        ?? (Preview is { Done: true } p && !(Suggesting || Shown.Count > 0) ? p.Problem : null)
        ?? SuggestProblem;

    public string AddLabel =>
        IsAdding ? "Adding…"
        : Listed ? "Search again"
        : Preview is { Done: true, Count: > 0, Problem: null, Folder: { } folder } p ? $"Add \"{NameOf(folder)}\" · {FolderCatalog.Plural(p.Count, "project")}"
        : "Add folder";

    // The folder's own name, which is what the reader has just clicked; a root has only its path.
    private static string NameOf(string folder) =>
        folder.TrimEnd('/', '\\').Split('/', '\\') is [.., { Length: > 0 } last] ? last : folder;

    public bool CanAdd => !IsAdding && (Listed || Preview is { Done: true, Count: > 0, Problem: null });

    public void Changed(string text)
    {
        _browsed = false;
        Text = Pasted(text);
        Dismissed = false;
        Active = -1;
        AddError = null;
        SuggestProblem = null;

        // Counted as in flight from the keystroke, so the preview's "No folder here." waits for the answer.
        Suggesting = true;
        _suggestTimer = Restart(_suggestTimer, SuggestAfter, Suggest);
        _previewSequence++;
        Preview = null;
        _previewTimer = Restart(_previewTimer, PreviewAfter, StartPreview);
        redraw();
    }

    /// <summary>
    /// The path in what a file manager copies: Explorer's "Copy as path" wraps it in quotes, and a
    /// quoted path is not fully qualified, so it would get no suggestions and no folder. Only the
    /// start is trimmed: a trailing space is where a folder name with a space is being typed.
    /// </summary>
    internal static string Pasted(string text)
    {
        var trimmed = text.TrimStart();
        return trimmed.Trim() is [var open, .., var close] quoted && open == close && open is '"' or '\''
            ? quoted[1..^1]
            : trimmed;
    }

    /// <summary>↓ or ↑ on the field. ↓ on no list asks again, the way a combobox reopens.</summary>
    public void Arrow(bool down)
    {
        var names = Shown;
        if (names.Count == 0)
        {
            if (down)
            {
                Dismissed = false;
                _suggestTimer?.Cancel();
                Suggest();
            }

            return;
        }

        // -1, the text as typed, is a stop of its own, so ↑ from the first name goes back to it.
        var stops = names.Count + 1;
        Active = ((Active + 1 + (down ? 1 : -1) + stops) % stops) - 1;
        redraw();
    }

    /// <summary>
    /// Tab takes the highlighted name, or the first, and goes on down into it, the way a shell
    /// completes a path: the list is what Tab completes from.
    /// </summary>
    public void TakeSuggestion()
    {
        if (Shown is { Count: > 0 } names)
        {
            Descend(names[Math.Max(Active, 0)]);
        }
    }

    /// <summary>Enter takes the highlighted name if there is one, else adds.</summary>
    public void Enter()
    {
        if (Active >= 0 && Active < Shown.Count)
        {
            Accept(Shown[Active]);
        }
        else if (!_browsed)
        {
            // Enter confirms what was typed. A folder only browsed to is added with the button, which
            // names it: the dialog opens with the cursor in this field, and Enter must not add a
            // folder the reader has merely passed through.
            Add(close: () => folders.CloseAdd());
        }
    }

    public void Dismiss()
    {
        Dismissed = true;
        redraw();
    }

    /// <summary>
    /// A click or Enter picks the folder and closes the list, so the projects the preview finds in it
    /// are not under the list. The next keystroke opens it again: a separator on its subfolders.
    /// </summary>
    public void Accept(string name)
    {
        Changed(HeadOf(Text) + name);
        _suggestTimer?.Cancel();
        Suggesting = false;
        Dismissed = true;
        redraw();
    }

    private void Descend(string name)
    {
        var head = HeadOf(Text);
        var separator = head.EndsWith('\\') ? "\\" : "/";
        Changed(head + name + separator);
        _suggestTimer?.Cancel();
        Suggest();
    }

    public void OnSuggestions(FolderSuggestionsMessage m)
    {
        if (m.Path != Text)
        {
            return;
        }

        _head = HeadOf(m.Path);
        _names = m.Names;
        Suggesting = false;
        Active = -1;
        SuggestProblem = m.Problem;
        redraw();
    }

    public void OnPreview(FolderPreviewMessage m)
    {
        if (Preview is not { } p || m.PreviewId != p.Id || m.PreviewId != Current())
        {
            return;
        }

        p.Add(m.Found);
        if (m.Done)
        {
            p.Done = true;
            p.Count = m.Count ?? p.Found.Count;
            p.Truncated = m.Truncated == true;
            p.Problem = m.Problem;
            p.Folder = m.Folder;
            if (p.Problem is not null)
            {
                p.ClearFound();
            }

            if (p.Problem is null && p.Folder is { } resolved)
            {
                Resolved?.Invoke(resolved);
            }
        }

        redraw();
    }

    /// <summary>A <c>folders</c> message: the folder being added may be on the list now, or refused.</summary>
    public void OnFolders()
    {
        if (_pending is { } pending)
        {
            if (folders.ViewOf(pending.Folder) is not null)
            {
                // Once: every later folders message would otherwise register it again.
                _pending = null;
                folders.Added(pending.Folder, pending.Label);
                folders.AnnounceAdded();
                folders.CloseAdd();
                return;
            }

            // A note that was already showing when Add was pressed belongs to an earlier command.
            var newNote = folders.Note is { } note && note != pending.Note ? note : null;
            if (_reconnected || newNote is not null)
            {
                AddError = newNote ?? "The connection dropped before the folder was added. Try again.";
                _pending = null;
            }
        }

        if (_reconnected)
        {
            _reconnected = false;
            _previewTimer?.Cancel();
            if (Preview is not null)
            {
                StartPreview();
            }
        }

        redraw();
    }

    /// <summary>The connection dropped: the dashboard cancelled this dialog's preview, and an add in flight may be lost.</summary>
    public void OnReconnect() => _reconnected = true;

    /// <summary>The connection opened: requests made before it are sent now.</summary>
    public void OnOpen()
    {
        if (_suggestUnsent && Suggesting)
        {
            Suggest();
        }

        if (Preview is { Unsent: true, Done: false } p && p.Id == Current())
        {
            p.Unsent = !folders.Preview(p.Id, p.Path);
        }
    }

    public void Add(Action close)
    {
        if (_pending is not null || Preview is not { Done: true, Folder: { } folder } p)
        {
            return;
        }

        var label = folders.Short(folder);
        if (Listed)
        {
            folders.Send("rescanFolder", folder);
            toasts.Show($"Searching {label} again…");
            close();
            return;
        }

        if (p.Count <= 0)
        {
            return;
        }

        AddError = null;

        // The path the preview resolved, so the folder that appears on the list is recognisably this one.
        _pending = (folder, label, folders.Note);
        folders.Send("addFolder", folder);
        redraw();
    }

    /// <summary>The dialog closed: its search is cancelled on the dashboard too.</summary>
    public void Closed()
    {
        _suggestTimer?.Cancel();
        _previewTimer?.Cancel();
        folders.Preview((++_previewSequence).ToString(System.Globalization.CultureInfo.InvariantCulture), null);
    }

    private void Suggest()
    {
        // Without a separator there is no folder to list yet; "~" alone would suggest the home folder's
        // siblings, and taking one would replace the "~" with a relative name.
        if (Text.IndexOfAny(['/', '\\']) < 0)
        {
            _names = [];
            Suggesting = false;
            redraw();
            return;
        }

        Suggesting = true;
        _suggestUnsent = !folders.Send("suggestFolders", Text);
    }

    private void StartPreview()
    {
        var path = Text.Trim();
        if (path.Length == 0)
        {
            return;
        }

        var id = (++_previewSequence).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Preview = new FolderPreviewState(id, path);
        Preview.Unsent = !folders.Preview(id, path);
        redraw();
    }

    private string Current() => _previewSequence.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // Up to and including the last separator: what a suggestion keeps, and what its names are relative to.
    private static string HeadOf(string path) => path[..(Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1)];

    private static CancellationTokenSource Restart(CancellationTokenSource? timer, TimeSpan after, Action then)
    {
        timer?.Cancel();
        var next = new CancellationTokenSource();
        _ = RunAfterAsync(after, then, next.Token);
        return next;
    }

    private static async Task RunAfterAsync(TimeSpan after, Action then, CancellationToken cancelled)
    {
        try
        {
            await Task.Delay(after, cancelled);
            then();
        }
        catch (TaskCanceledException)
        {
        }
    }
}

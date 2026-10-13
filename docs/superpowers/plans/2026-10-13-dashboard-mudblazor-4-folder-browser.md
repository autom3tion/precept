# Dashboard on MudBlazor, plan 4: the folder browser — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let a reader add a folder of test projects by browsing the machine's folders in the dialog instead of typing a path; and show the chosen environment in its dropdown as plain text marked by its colour, not as a chip.

**Architecture:** The dashboard gains one answer, `FolderBrowser.Browse(path)`: a folder's child folders, the way up, the breadcrumbs and a few places to start from, all as full paths the server worked out, so the page never joins or splits a path. On the page a small `FolderBrowserModel` holds where the reader is and asks for listings. It does not search for projects itself: going to a folder hands that folder to the existing `AddFolderModel`, which already previews a path's test projects, knows whether the folder is listed, and adds it. The path field stays, as the way to paste a path.

**Tech Stack:** .NET 10, ASP.NET Core WebSockets, Blazor WebAssembly, MudBlazor 9.11.0, Precept's own test framework (`[TestSuite]`/`[Test]`, the `Check` helper).

**Spec:** `docs/superpowers/specs/2026-10-13-dashboard-mudblazor-design.md` (section 8, step 4 of section 13, and amendment 14.1 for the environment).

## Where this plan sits

Plans 1–3 and the redesign of amendment 14.1 have landed. This is plan 4 of 6. Plan 5 is the Runs tab.

Departures from the spec's section 8, each on purpose:

- **One click goes into a folder.** The spec said a click selects and a double-click enters. There is nothing to select: the folder that gets added is the one the reader is in, and its test projects are previewed as soon as they arrive there. A selection would be a second, invisible notion of "current folder".
- **The dialog keeps the page's own `Dialog` shell.** Both folder dialogs move to `MudDialog` in plan 6, together with the artifact viewer, when `Feedback/Dialog.razor` is deleted. Moving one of the three now would leave two dialog shells in one area.
- **"Recent" places are the folders already on the dashboard's list**, which the page already holds. The server sends Home, Desktop, Documents and the file system roots only.
- **No Backspace-goes-up and no type-to-find.** The list is buttons in tab order with an Up row first, and the path field has suggestions. Both keys would need script, which this plan does not touch.

## Global Constraints

- The page sends a path and nothing else. The dashboard decides everything from it, reads directory entries only, and never names a file.
- Hidden folders, names that start with a dot, and reparse points (links) are left out of a listing, as `FolderBrowser`'s existing `Options` already do.
- At most `FolderBrowser.MaxListed` = 500 child folders are listed; `Truncated` says when there were more.
- The problems are worded exactly: `"Use a full path, like ~/work."`, `"No folder here."`, `"Can't read this folder."`
- A listing is answered to the asking page only.
- `DashboardProtocol.Version` does not change. An older page never sends `browseFolder`.
- `page.js` is not changed by this plan.
- No `MarkupString`, no inline `style=`, no Mud `Style=` in our own `.razor` files. Folder names are rendered as text.
- `AddFolderModel`'s existing behaviour and tests are unchanged; this plan adds two members to it.
- Tests use the `Check` helper. Run a subset with `dotnet run --project tests/Precept.Tests --no-build -- --precept-filter "class:*Name*"`.
- Commit only after reading the build's and the suite's result.
- Comments explain why, not what.

## Review Focus

1. **A folder the dashboard must not walk.** A path with `..`, a link out of the tree, a hidden folder, a file passed as a folder, a folder that vanishes between listing and click, an unreadable folder: each must answer with a listing or a worded problem, never an exception, never a file name, never a link's target. Pinned by Task 1's tests.
2. **A late answer.** Clicking quickly through folders must never show one folder's children under another's breadcrumbs, or preview one folder's projects while the list shows another. Pinned by Task 3's tests on `Asked`.
3. **A huge or slow folder.** A folder with thousands of children is capped and says so; a network folder that takes seconds must leave the dialog usable (Cancel, places, the path field). Pinned by Task 1's cap test and Task 4's by-hand table.
4. **Getting out of a dead end.** From a problem (no such folder, unreadable) the places and the breadcrumbs must still be there. Pinned by Task 1 (places are always sent) and Task 3's test.
5. **Adding the wrong folder.** The Add button must name the folder it will add, and that must be the folder whose projects the preview shows — after browsing, after pasting, and after a reconnect. Pinned by Task 3's tests and Task 4's by-hand table.

---

### Task 1: The dashboard lists a folder's folders

**Files:**
- Modify: `src/Precept.Dashboard.Shared/Projects/FolderSuggestions.cs`
- Modify: `src/Precept.Dashboard/Projects/FolderBrowser.cs`
- Test: `tests/Precept.Tests/FolderBrowserTests.cs`

**Interfaces:**
- Consumes: `ProjectCatalog.ExpandHome(string path, string? home = null)`; `FolderBrowser`'s private `Options`.
- Produces (namespace `Precept.Dashboard.Projects`):
  - `public sealed record FolderEntry(string Name, string Path)`
  - `public sealed record FolderListing(string? Folder, string? Parent, IReadOnlyList<FolderEntry> Crumbs, IReadOnlyList<FolderEntry> Folders, bool Truncated, IReadOnlyList<FolderEntry> Places, string? Problem)`
  - `public const int FolderBrowser.MaxListed = 500`
  - `public static FolderListing FolderBrowser.Browse(string path, string? home = null)`

- [ ] **Step 1: Write the failing tests**

Add to `tests/Precept.Tests/FolderBrowserTests.cs`, in the class. They use its `Root()` helper:

```csharp
    [Test("Browsing lists a folder's folders by name, and never a file, a hidden folder or a link")]
    public void BrowseListsFolders()
    {
        var root = Root();
        foreach (var name in new[] { "beta", "Acme", ".git" })
        {
            root.CreateSubdirectory(name);
        }

        File.WriteAllText(Path.Combine(root.FullName, "notes.txt"), "");
        var elsewhere = Root();
        Directory.CreateSymbolicLink(Path.Combine(root.FullName, "link"), elsewhere.FullName);

        var listing = FolderBrowser.Browse(root.FullName);

        Check.Equal("Acme,beta", string.Join(",", listing.Folders.Select(f => f.Name)), "folders only, in name order whatever the case");
        Check.Equal(Path.Combine(root.FullName, "Acme"), listing.Folders[0].Path, "each with its full path, so the page never joins one");
        Check.Equal(root.FullName, listing.Folder!, "the folder it resolved to");
        Check.True(listing.Problem is null && !listing.Truncated, "and nothing to say");
    }

    [Test("Browsing says the way up and the way back, and a root has no way up")]
    public void BrowseKnowsTheWayUp()
    {
        var root = Root();
        var deep = root.CreateSubdirectory("a").CreateSubdirectory("b");

        var listing = FolderBrowser.Browse(deep.FullName);

        Check.Equal(Path.Combine(root.FullName, "a"), listing.Parent!, "one up");
        Check.Equal("b", listing.Crumbs[^1].Name, "the last crumb is the folder itself");
        Check.Equal(deep.FullName, listing.Crumbs[^1].Path, "with its path");
        Check.Equal(Path.Combine(root.FullName, "a"), listing.Crumbs[^2].Path, "and each crumb before it is a folder above");
        Check.Equal(Path.GetPathRoot(deep.FullName)!, listing.Crumbs[0].Path, "starting at the root");

        var top = FolderBrowser.Browse(Path.GetPathRoot(deep.FullName)!);
        Check.True(top.Parent is null, "the root has nothing above it");
        Check.Equal(1, top.Crumbs.Count, "and is its own only crumb");
    }

    [Test("Browsing resolves a path before it lists it")]
    public void BrowseResolvesThePath()
    {
        var home = Root();
        home.CreateSubdirectory("work").CreateSubdirectory("acme");

        Check.Equal(home.FullName, FolderBrowser.Browse("", home.FullName).Folder!, "no path is home");
        Check.Equal(Path.Combine(home.FullName, "work"), FolderBrowser.Browse("~/work", home.FullName).Folder!, "~ is home");
        Check.Equal(home.FullName, FolderBrowser.Browse(Path.Combine(home.FullName, "work", ".."), home.FullName).Folder!, "dots are walked, and the answer names where they led");
        Check.Equal(Path.Combine(home.FullName, "work"), FolderBrowser.Browse(Path.Combine(home.FullName, "work") + Path.DirectorySeparatorChar, home.FullName).Folder!, "a trailing separator is the same folder");
    }

    [Test("Browsing a path it cannot list says why, and still offers the places")]
    public void BrowseProblems()
    {
        var home = Root();
        var file = Path.Combine(home.FullName, "notes.txt");
        File.WriteAllText(file, "");

        var relative = FolderBrowser.Browse("work/acme", home.FullName);
        Check.Equal("Use a full path, like ~/work.", relative.Problem!, "a relative path");
        var missing = FolderBrowser.Browse(Path.Combine(home.FullName, "nope"), home.FullName);
        Check.Equal("No folder here.", missing.Problem!, "a folder that is not there");
        Check.Equal("No folder here.", FolderBrowser.Browse(file, home.FullName).Problem!, "a file is not a folder");

        foreach (var listing in new[] { relative, missing })
        {
            Check.True(listing.Folder is null && listing.Folders.Count == 0, "nothing is listed");
            Check.Equal("Home", listing.Places[0].Name, "and the places are still offered, as the way out");
            Check.Equal(home.FullName, listing.Places[0].Path, "home first");
        }
    }

    [Test("Browsing offers home, the folders under it that exist, and the roots")]
    public void BrowsePlaces()
    {
        var home = Root();
        home.CreateSubdirectory("Documents");

        var places = FolderBrowser.Browse("", home.FullName).Places;

        Check.Equal("Home,Documents", string.Join(",", places.Take(2).Select(p => p.Name)), "Desktop is not there on this machine's pretend home, so it is not offered");
        Check.True(places.Any(p => p.Path == Path.GetPathRoot(home.FullName)), "the root this folder is on is among them");
    }

    [Test("Browsing a folder with too many folders lists the first and says there were more")]
    public void BrowseIsCapped()
    {
        var root = Root();
        for (var i = 0; i < FolderBrowser.MaxListed + 3; i++)
        {
            root.CreateSubdirectory($"f{i:0000}");
        }

        var listing = FolderBrowser.Browse(root.FullName);

        Check.Equal(FolderBrowser.MaxListed, listing.Folders.Count, "capped");
        Check.True(listing.Truncated, "and it says so");
        Check.Equal("f0000", listing.Folders[0].Name, "the first by name, not whichever the disk gave first");
    }
```

- [ ] **Step 2: Run to see them fail**

```bash
dotnet build tests/Precept.Tests/Precept.Tests.csproj -v q -nologo
```

Expected: FAIL to compile. `FolderBrowser` has no `Browse` and no `MaxListed`.

- [ ] **Step 3: Add the records**

In `src/Precept.Dashboard.Shared/Projects/FolderSuggestions.cs`, after `PreviewedProject`:

```csharp
/// <summary>A folder by the name to show and the full path to ask for next.</summary>
public sealed record FolderEntry(string Name, string Path);

/// <summary>
/// One folder as the Add folder dialog browses it. Every path in it is full and was worked out by
/// the dashboard, so the page never joins or splits one: it shows a name and sends back the path
/// beside it. <see cref="Folder"/> is null when the path could not be listed, and
/// <see cref="Problem"/> says why; <see cref="Places"/> are sent even then, as the way out.
/// </summary>
public sealed record FolderListing(
    string? Folder,
    string? Parent,
    IReadOnlyList<FolderEntry> Crumbs,
    IReadOnlyList<FolderEntry> Folders,
    bool Truncated,
    IReadOnlyList<FolderEntry> Places,
    string? Problem);
```

- [ ] **Step 4: Write `Browse`**

In `src/Precept.Dashboard/Projects/FolderBrowser.cs`, after `MaxSuggestions`:

```csharp
    /// <summary>How many of a folder's folders a listing holds: more than anyone reads, few enough to send at once.</summary>
    public const int MaxListed = 500;
```

and after `Suggest`:

```csharp
    /// <summary>
    /// A folder as the dialog browses it: its folders, the way up, and the places to start from.
    /// Like <see cref="Suggest"/> it reads directory entries only, never names a file, and leaves
    /// out hidden folders and links, so a folder is shown before the dashboard trusts it with
    /// anything. An empty path is the home folder.
    /// </summary>
    public static FolderListing Browse(string path, string? home = null)
    {
        home = ProjectCatalog.ExpandHome("~", home);
        var places = Places(home);
        FolderListing Refused(string why) => new(null, null, [], [], false, places, why);

        var asked = string.IsNullOrWhiteSpace(path) ? home : ProjectCatalog.ExpandHome(path, home);
        if (string.IsNullOrWhiteSpace(asked) || !Path.IsPathFullyQualified(asked))
        {
            return Refused("Use a full path, like ~/work.");
        }

        // GetFullPath walks any "..", so the answer names where the path led, not what was typed.
        var full = Path.GetFullPath(asked);
        var root = Path.GetPathRoot(full) ?? "";
        if (full.Length > root.Length)
        {
            full = Path.TrimEndingDirectorySeparator(full);
        }

        if (!Directory.Exists(full))
        {
            return Refused("No folder here.");
        }

        try
        {
            // Sorted before the cap: the first five hundred by name, not whichever the disk gave first.
            var names = Directory.EnumerateDirectories(full, "*", Options)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(name => !name.StartsWith('.'))
                .Order(StringComparer.OrdinalIgnoreCase)
                .Take(MaxListed + 1)
                .ToList();
            return new FolderListing(
                full,
                full.Length > root.Length ? Path.GetDirectoryName(full) : null,
                Crumbs(full, root),
                [.. names.Take(MaxListed).Select(name => new FolderEntry(name, Path.Combine(full, name)))],
                names.Count > MaxListed,
                places,
                null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Refused("Can't read this folder.");
        }
    }

    // From the root down to the folder itself, each with the path a click on it asks for.
    private static List<FolderEntry> Crumbs(string full, string root)
    {
        var crumbs = new List<FolderEntry> { new(root, root) };
        var at = root;
        foreach (var part in full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            at = Path.Combine(at, part);
            crumbs.Add(new FolderEntry(part, at));
        }

        return crumbs;
    }

    // Home, the two folders under it most people keep work in when they exist, and the roots: on
    // Windows the drives, elsewhere the one root. Not every mount point: a Mac has a dozen nobody browses.
    private static List<FolderEntry> Places(string home)
    {
        var places = new List<FolderEntry> { new("Home", home) };
        foreach (var name in new[] { "Desktop", "Documents" })
        {
            var folder = Path.Combine(home, name);
            if (Directory.Exists(folder))
            {
                places.Add(new FolderEntry(name, folder));
            }
        }

        foreach (var root in OperatingSystem.IsWindows() ? Directory.GetLogicalDrives() : ["/"])
        {
            places.Add(new FolderEntry(root, root));
        }

        return places;
    }
```

- [ ] **Step 5: Run the tests to see them pass**

```bash
dotnet build Precept.slnx
dotnet run --project tests/Precept.Tests --no-build -- --precept-filter "class:*FolderBrowserTests*"
```

Expected: no warnings; PASS, the six new tests among them.

If `BrowseListsFolders` fails on creating the symbolic link (Windows without the privilege), wrap that one line in `try { … } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }`: the assertion that no "link" is listed then still holds.

- [ ] **Step 6: Commit**

```bash
git add src/Precept.Dashboard.Shared src/Precept.Dashboard/Projects/FolderBrowser.cs tests/Precept.Tests/FolderBrowserTests.cs
git commit -m "feat: the dashboard lists a folder's folders, the way up, and places to start from"
```

---

### Task 2: The page can ask for a listing

**Files:**
- Modify: `src/Precept.Dashboard.Shared/UiMessage.cs`
- Modify: `src/Precept.Dashboard/UiMessages.cs`
- Modify: `src/Precept.Dashboard/Projects/ProjectsHub.cs:166-168`
- Test: `tests/Precept.Tests/DashboardUxServerTests.cs`

**Interfaces:**
- Consumes: `FolderBrowser.Browse`, `FolderListing` (Task 1).
- Produces:
  - The page command `browseFolder` with `path` (an empty string is home).
  - `public sealed record FolderListingMessage(string Path, FolderListing Listing) : UiMessage`, kind `"folderListing"`. `Path` is the path that was asked, exactly as sent.
  - `UiMessages.FolderListing(string path, FolderListing listing)`.

- [ ] **Step 1: Write the failing test**

In `tests/Precept.Tests/DashboardUxServerTests.cs`, after `SuggestionsAreOnlyForTheAsker`:

```csharp
    [Test("A folder's listing goes only to the page that asked, and says which question it answers")]
    public async Task ListingIsOnlyForTheAsker()
    {
        var root = Root("precept-ux-browse");
        root.CreateSubdirectory("acme");
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var asker = await DashboardTestPage.OpenAsync(server);
        using var other = await DashboardTestPage.OpenAsync(server);
        await ReadUntil(asker, m => Kind(m) == "replayed");
        await ReadUntil(other, m => Kind(m) == "replayed");

        await WebSocketText.SendAsync(asker, JsonSerializer.SerializeToUtf8Bytes(new { kind = "browseFolder", path = root.FullName }), CancellationToken.None);
        var reply = (await ReadUntil(asker, m => Kind(m) == "folderListing")).Last();

        Check.Equal(root.FullName, reply.GetProperty("path").GetString(), "the path as it was asked, so a late answer can be told from the one waited for");
        Check.Equal("acme", reply.GetProperty("listing").GetProperty("folders")[0].GetProperty("name").GetString(), "with the folder's folders");
        var otherSaw = await ReadUntilQuiet(other, TimeSpan.FromMilliseconds(500));
        Check.False(otherSaw.Any(m => Kind(m) == "folderListing"), "the other page gets nothing");

        await WebSocketText.SendAsync(asker, JsonSerializer.SerializeToUtf8Bytes(new { kind = "browseFolder", path = "" }), CancellationToken.None);
        var home = (await ReadUntil(asker, m => Kind(m) == "folderListing")).Last();
        Check.True(home.GetProperty("listing").GetProperty("folder").GetString() is { Length: > 0 }, "an empty path is answered with the home folder, not ignored");
    }
```

- [ ] **Step 2: Run to see it fail**

```bash
dotnet build Precept.slnx && dotnet run --project tests/Precept.Tests --no-build -- --precept-filter "class:*DashboardUxServerTests*"
```

Expected: `ListingIsOnlyForTheAsker` FAILS after about ten seconds: the dashboard ignores `browseFolder`, and `ReadUntil` gives up waiting for `folderListing`.

- [ ] **Step 3: Add the message and route the command**

In `src/Precept.Dashboard.Shared/UiMessage.cs`, after the `FolderSuggestionsMessage` registration line:

```csharp
[JsonDerivedType(typeof(FolderListingMessage), "folderListing")]
```

and after the `FolderSuggestionsMessage` record:

```csharp
/// <summary>
/// One folder as the asking page browses it. <see cref="Path"/> is the path as it was asked, so a
/// page that has since moved on can tell this answer from the one it is waiting for.
/// </summary>
public sealed record FolderListingMessage(string Path, FolderListing Listing) : UiMessage;
```

In `src/Precept.Dashboard/UiMessages.cs`, after `FolderSuggestions`:

```csharp
    /// <summary>A folder's folders for the page that is browsing to it.</summary>
    public static byte[] FolderListing(string path, FolderListing listing) =>
        Write(new FolderListingMessage(path, listing));
```

In `src/Precept.Dashboard/Projects/ProjectsHub.cs`, after the `suggestFolders` case:

```csharp
            // An empty path is a question too: it asks for the home folder.
            case "browseFolder" when command.Path is not null:
                page.Send(UiMessages.FolderListing(command.Path, FolderBrowser.Browse(command.Path)));
                break;
```

Then check that the dashboard routes the new kind to `ProjectsHub`: `grep -n "suggestFolders" src/Precept.Dashboard/*.cs src/Precept.Dashboard/Projects/*.cs`. Wherever `"suggestFolders"` is named in a list of kinds a hub handles (as `HistoryHub.Handles` names its own), add `"browseFolder"` beside it.

- [ ] **Step 4: Run the tests to see them pass**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj --no-build
```

Expected: no warnings; every test passes. `DashboardClientPageTests.EveryKindKnown` passing confirms the page reads the new kind.

- [ ] **Step 5: Commit**

```bash
git add src/Precept.Dashboard.Shared src/Precept.Dashboard tests/Precept.Tests/DashboardUxServerTests.cs
git commit -m "feat: a page can ask the dashboard for a folder's listing"
```

---

### Task 3: Where the reader is, on the page

**Files:**
- Create: `src/Precept.Dashboard.Client/Catalog/FolderBrowserModel.cs`
- Modify: `src/Precept.Dashboard.Client/Catalog/AddFolderModel.cs`
- Modify: `src/Precept.Dashboard.Client/Catalog/FolderCatalog.cs`
- Modify: `src/Precept.Dashboard.Client/PageController.cs:66-71`
- Test: `tests/Precept.Tests/DashboardClientCatalogTests.cs`

**Interfaces:**
- Consumes: `FolderListingMessage`, `FolderListing`, `FolderEntry` (Tasks 1–2); `FolderCatalog.Send(kind, path)`; `AddFolderModel` (`Text`, `Preview`, `OnPreview`, private `StartPreview`, `_previewSequence`, `_suggestTimer`, `_previewTimer`).
- Produces:
  - `AddFolderModel.Show(string folder)`: puts a folder in the field and previews it at once, with no suggestions.
  - `AddFolderModel.Resolved` (`event Action<string>?`): a preview finished and resolved to this folder.
  - `internal sealed class FolderBrowserModel(FolderCatalog folders, AddFolderModel add, Action redraw)` with `FolderListing? Listing`, `string? Asked`, `bool Loading`, `void Open()`, `void Go(string path)`, `void OnListing(FolderListingMessage m)`, `void OnOpen()`, `void Closed()`.
  - `FolderCatalog.Browser` (`FolderBrowserModel?`), set by the dialog while it is open, as `AddDialog` is.

- [ ] **Step 1: Write the failing tests**

In `tests/Precept.Tests/DashboardClientCatalogTests.cs`, add the alias:

```csharp
using FolderBrowserModel = client::Precept.Dashboard.Client.Catalog.FolderBrowserModel;
```

and these tests above `World()`. `Folders(channel)` and `RecordingChannel` are the file's own:

```csharp
    // Not "Listed": that name is the file's helper for a listed test, and three strings would fit both.
    private static FolderListing Shown(string folder, params string[] children) => new(
        folder,
        "/up",
        [new FolderEntry("/", "/"), new FolderEntry("here", folder)],
        [.. children.Select(name => new FolderEntry(name, folder + "/" + name))],
        false,
        [new FolderEntry("Home", "/home/me")],
        null);

    private static (FolderBrowserModel Browser, AddFolderModel Add, RecordingChannel Channel) Browser()
    {
        var channel = new RecordingChannel();
        var add = new AddFolderModel(Folders(channel), new Toasts(), () => { });
        return (new FolderBrowserModel(Folders(channel), add, () => { }), add, channel);
    }

    [Test("The folder browser opens at home and shows what the dashboard lists there")]
    public void BrowserOpensAtHome()
    {
        var (browser, add, channel) = Browser();

        browser.Open();
        Check.Equal("", channel.Sent.Single(c => c.Kind == "browseFolder").Path!, "no path asks for home");
        Check.True(browser.Loading && browser.Listing is null, "waiting, with nothing to show yet");

        browser.OnListing(new FolderListingMessage("", Shown("/home/me", "work")));
        Check.Equal("/home/me", browser.Listing!.Folder!, "the listing");
        Check.True(!browser.Loading, "no longer waiting");
        Check.Equal("/home/me", add.Text, "and the folder is handed to the add dialog");
        Check.Equal("/home/me", channel.Sent.Single(c => c.Kind == "previewFolder").Path!, "which searches it for test projects at once");
        Check.Equal(0, channel.Sent.Count(c => c.Kind == "suggestFolders"), "without offering completions for a path nobody is typing");
    }

    [Test("An answer for a folder the reader has left is not shown")]
    public void BrowserIgnoresALateListing()
    {
        var (browser, add, _) = Browser();
        browser.Open();
        browser.OnListing(new FolderListingMessage("", Shown("/home/me", "work", "play")));

        browser.Go("/home/me/work");
        browser.Go("/home/me/play");
        browser.OnListing(new FolderListingMessage("/home/me/work", Shown("/home/me/work")));

        Check.Equal("/home/me", browser.Listing!.Folder!, "the answer for the folder passed through is dropped");
        Check.Equal("/home/me", add.Text, "and the add dialog is not given it either");

        browser.OnListing(new FolderListingMessage("/home/me/play", Shown("/home/me/play")));
        Check.Equal("/home/me/play", browser.Listing!.Folder!, "the one waited for is shown");
        Check.Equal("/home/me/play", add.Text, "and handed on");
    }

    [Test("A folder that cannot be listed shows why and keeps the places")]
    public void BrowserShowsAProblem()
    {
        var (browser, add, channel) = Browser();
        browser.Open();
        browser.OnListing(new FolderListingMessage("", Shown("/home/me")));
        var previews = channel.Sent.Count(c => c.Kind == "previewFolder");

        browser.Go("/secret");
        browser.OnListing(new FolderListingMessage("/secret", new FolderListing(null, null, [], [], false, [new FolderEntry("Home", "/home/me")], "Can't read this folder.")));

        Check.Equal("Can't read this folder.", browser.Listing!.Problem!, "the reason");
        Check.Equal("Home", browser.Listing.Places[0].Name, "and the way out");
        Check.Equal(previews, channel.Sent.Count(c => c.Kind == "previewFolder"), "nothing is searched: there is no folder to search");
        Check.Equal("/home/me", add.Text, "and the add dialog still holds the last folder that was");
    }

    [Test("A path pasted into the field takes the browser there, once")]
    public void BrowserFollowsAPastedPath()
    {
        var (browser, add, channel) = Browser();
        browser.Open();
        browser.OnListing(new FolderListingMessage("", Shown("/home/me")));

        add.Show("/srv/tests");
        add.OnPreview(new FolderPreviewMessage(add.Preview!.Id, [], Done: true, 2, false, null, "/srv/tests"));

        Check.Equal("/srv/tests", channel.Sent.Last(c => c.Kind == "browseFolder").Path!, "the folder the preview resolved is browsed to");
        var before = channel.Sent.Count;
        browser.OnListing(new FolderListingMessage("/srv/tests", Shown("/srv/tests")));
        Check.Equal(before, channel.Sent.Count, "and arriving there does not search it a second time, or ask again");
        Check.Equal("/srv/tests", browser.Listing!.Folder!, "the browser is there");
    }
```

- [ ] **Step 2: Run to see it fail**

```bash
dotnet build tests/Precept.Tests/Precept.Tests.csproj -v q -nologo
```

Expected: FAIL to compile. `FolderBrowserModel` does not exist and `AddFolderModel` has no `Show`.

- [ ] **Step 3: Let the add dialog be shown a folder**

In `src/Precept.Dashboard.Client/Catalog/AddFolderModel.cs`, add beside the other public members:

```csharp
    /// <summary>A preview finished and found its folder: the browser goes there when the path was pasted or typed.</summary>
    public event Action<string>? Resolved;

    /// <summary>
    /// Puts a folder the reader browsed to in the field and searches it at once. Not
    /// <see cref="Changed"/>: nobody is typing, so there is nothing to wait for and no completions to offer.
    /// </summary>
    public void Show(string folder)
    {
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
```

and in `OnPreview`, inside `if (m.Done) { … }`, after `p.Folder = m.Folder;` and the `ClearFound` block:

```csharp
            if (p.Problem is null && p.Folder is { } resolved)
            {
                Resolved?.Invoke(resolved);
            }
```

- [ ] **Step 4: Write the browser's model**

Create `src/Precept.Dashboard.Client/Catalog/FolderBrowserModel.cs`:

```csharp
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
```

In `src/Precept.Dashboard.Client/Catalog/FolderCatalog.cs`, after the `AddDialog` property:

```csharp
    /// <summary>The Add folder dialog's browser while it is open: the listings it asks for are answered to it.</summary>
    public FolderBrowserModel? Browser { get; set; }
```

In `src/Precept.Dashboard.Client/PageController.cs`, after the `FolderPreviewMessage` case:

```csharp
            case FolderListingMessage m:
                folders.Browser?.OnListing(m);
                break;
```

Then find where the page tells the add dialog that the connection opened (`grep -n "AddDialog?.OnOpen\|AddDialog?.OnReconnect" src/Precept.Dashboard.Client/*.cs`) and, beside the `OnOpen` call, add `folders.Browser?.OnOpen();`.

- [ ] **Step 5: Run the tests to see them pass**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj --no-build
```

Expected: no warnings; every test passes, the four new ones among them and every existing `AddFolderModel` test unchanged.

- [ ] **Step 6: Commit**

```bash
git add src/Precept.Dashboard.Client tests/Precept.Tests/DashboardClientCatalogTests.cs
git commit -m "feat: the page knows where the reader is browsing, and hands each folder to the add dialog"
```

---

### Task 4: The dialog browses

**Files:**
- Modify: `src/Precept.Dashboard.Client/Catalog/AddFolderDialog.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css:489-500`
- Modify: `docs/site/dashboard.md` (the section on adding a folder)

**Interfaces:**
- Consumes: `FolderBrowserModel` (Task 3); `AddFolderModel` (`Text`, `Shown`, `Active`, `Preview`, `ProblemText`, `Listed`, `CanAdd`, `AddLabel`, `IsAdding`, `Changed`, `Accept`, `Add`, `Closed`, `Arrow`, `TakeSuggestion`, `Dismiss`, `Enter`); `FolderCatalog` (`Folders`, `Short`, `CloseAdd`, `AddDialog`, `Browser`); `Browser.Combobox`.
- Produces: nothing new.

- [ ] **Step 1: Rebuild the dialog's body**

In `src/Precept.Dashboard.Client/Catalog/AddFolderDialog.razor`, replace the `@{ … }` block at the top and the whole `<Dialog …> … </Dialog>` element with:

```razor
@{
    var shown = _model.Shown;
    var preview = _model.Preview;
    var listing = _browser.Listing;
}

<Dialog Title="Add a folder with test projects" Size="add-folder" Subtitle="The dashboard asks MSBuild about each project it finds. Add only folders you trust." OnClose="Folders.CloseAdd">
    <ChildContent>
        <div class="add-folder">
            @* Where to start from: the dashboard's places, then the folders already on its list. *@
            <nav class="fb-places" aria-label="Places">
                @foreach (var place in listing?.Places ?? [])
                {
                    <button type="button" class="fb-place keep-online" @onclick="() => _browser.Go(place.Path)" @key="place.Path">
                        <MudIcon Icon="@PlaceIcon(place.Name)" Size="Size.Small" aria-hidden="true" /><span>@place.Name</span>
                    </button>
                }
                @if (Folders.Folders.Count > 0)
                {
                    <span class="fb-places-head">On the list</span>
                    @foreach (var folder in Folders.Folders)
                    {
                        <button type="button" class="fb-place keep-online" title="@folder.Path" @onclick="() => _browser.Go(folder.Path)" @key="folder.Path">
                            <MudIcon Icon="@Icons.Material.Outlined.Folder" Size="Size.Small" aria-hidden="true" /><span>@Folders.Short(folder.Path)</span>
                        </button>
                    }
                }
            </nav>
            <div class="fb-main">
                @* Where the reader is, each part a way back up. *@
                <nav class="fb-crumbs" aria-label="Folder path">
                    @foreach (var crumb in listing?.Crumbs ?? [])
                    {
                        <button type="button" class="fb-crumb keep-online" @onclick="() => _browser.Go(crumb.Path)" @key="crumb.Path">@crumb.Name</button>
                    }
                </nav>
                @* The same folder as text: for pasting a path, with completions as it is typed. *@
                <div class="combo">
                    <input @ref="_input" type="text" class="folder-input" role="combobox" aria-autocomplete="list"
                           aria-expanded="@(shown.Count > 0 ? "true" : "false")" aria-controls="folder-suggestions" aria-label="Folder path"
                           aria-activedescendant="@(shown.Count > 0 && _model.Active >= 0 ? $"folder-suggestion-{_model.Active}" : null)"
                           placeholder="or paste a path, like ~/work/acme" autocomplete="off" autocapitalize="off" spellcheck="false" readonly="@_model.IsAdding"
                           value="@_model.Text" @oninput="e => _model.Changed(e.Value as string ?? string.Empty)">
                    <ul class="suggestions" role="listbox" id="folder-suggestions" aria-label="Folders" hidden="@(shown.Count == 0)">
                        @for (var i = 0; i < shown.Count; i++)
                        {
                            var name = shown[i];
                            var active = i == _model.Active;
                            @* Taken on mousedown, with the default cancelled, so the field keeps focus and the reader types on. *@
                            <li role="option" id="folder-suggestion-@i" class="@(active ? "active" : null)" aria-selected="@(active ? "true" : "false")"
                                @onmousedown="() => _model.Accept(name)" @onmousedown:preventDefault="true">@name</li>
                        }
                    </ul>
                </div>
                @* The folder's own folders: a click goes in. *@
                <div class="fb-folders" aria-busy="@(_browser.Loading ? "true" : "false")">
                    @if (listing is null)
                    {
                        <p class="faint">Reading the folder…</p>
                    }
                    else if (listing.Problem is { } problem)
                    {
                        <p class="field-problem" role="alert">@problem</p>
                    }
                    else
                    {
                        @if (listing.Parent is { } parent)
                        {
                            <button type="button" class="fb-folder keep-online" @onclick="() => _browser.Go(parent)">
                                <MudIcon Icon="@Icons.Material.Filled.ArrowUpward" Size="Size.Small" aria-hidden="true" /><span>Up</span>
                            </button>
                        }
                        @foreach (var folder in listing.Folders)
                        {
                            <button type="button" class="fb-folder keep-online" @onclick="() => _browser.Go(folder.Path)" @key="folder.Path">
                                <MudIcon Icon="@Icons.Material.Outlined.Folder" Size="Size.Small" aria-hidden="true" /><span>@folder.Name</span>
                            </button>
                        }
                        @if (listing.Folders.Count == 0)
                        {
                            <p class="faint">No folders inside this one.</p>
                        }
                        @if (listing.Truncated)
                        {
                            <p class="warn-text">Showing the first @listing.Folders.Count folders. Paste the path of one that is not shown.</p>
                        }
                    }
                </div>
                @* One line, always there, so a status that comes and goes never moves what is below it. *@
                <div class="folder-status">
                    <p class="field-problem" role="alert" hidden="@(_model.ProblemText is null)">@_model.ProblemText</p>
                    <p role="status" hidden="@(_model.ProblemText is not null)">
                        @if (preview is { Done: false })
                        {
                            <span class="muted searching"><span class="spinner" aria-hidden="true"></span>Searching… @preview.Found.Count found</span>
                        }
                        else if (preview is { Done: true, Problem: null } && _model.Text.Trim().Length > 0)
                        {
                            <span class="@(preview.Count > 0 ? "found-count" : "muted")">@(preview.Count > 0 ? $"{CatalogText.Plural(preview.Count, "test project")} found in this folder" : "No test projects in this folder")</span>
                            @if (preview.Truncated)
                            {
                                <span class="warn-text"> · Stopped after 500. Add a smaller folder.</span>
                            }
                            @if (_model.Listed)
                            {
                                <span class="muted"> · Already on the list.</span>
                            }
                        }
                    </p>
                </div>
                <ul class="preview-list">
                    @foreach (var project in preview?.Found ?? [])
                    {
                        <li>
                            <span class="ok" aria-hidden="true">✓</span>
                            <span class="preview-name">@project.Name</span>
                            @if (project.Folder is { Length: > 0 } folder && folder != ".")
                            {
                                <span class="muted preview-folder">@folder</span>
                            }
                        </li>
                    }
                </ul>
            </div>
        </div>
    </ChildContent>
    <Footer>
        <button type="button" class="btn ghost keep-online" @onclick="Folders.CloseAdd">Cancel</button>
        <ActionButton Class="btn primary" Busy="_model.IsAdding" Disabled="!_model.CanAdd" OnClick="() => _model.Add(Folders.CloseAdd)">@_model.AddLabel</ActionButton>
    </Footer>
</Dialog>
```

Browsing sends nothing that changes anything, so its buttons carry `keep-online`; while the dashboard is unreachable a click asks nothing and the model asks again when the connection opens.

In `@code`, add a field `private FolderBrowserModel _browser = null!;`, and change `OnInitialized` and `Dispose`:

```csharp
    protected override void OnInitialized()
    {
        _model = new AddFolderModel(Folders, Toasts, () => _ = InvokeAsync(StateHasChanged));
        _browser = new FolderBrowserModel(Folders, _model, () => _ = InvokeAsync(StateHasChanged));
        Folders.AddDialog = _model;
        Folders.Browser = _browser;
        _browser.Open();
    }
```

```csharp
    public void Dispose()
    {
        _browser.Closed();
        _model.Closed();
        if (Folders.AddDialog == _model)
        {
            Folders.AddDialog = null;
        }

        if (Folders.Browser == _browser)
        {
            Folders.Browser = null;
        }

        _self?.Dispose();
    }
```

and add:

```csharp
    private static string PlaceIcon(string name) => name switch
    {
        "Home" => Icons.Material.Outlined.Home,
        "Desktop" => Icons.Material.Outlined.DesktopWindows,
        "Documents" => Icons.Material.Outlined.Description,
        _ => Icons.Material.Outlined.Storage,
    };
```

- [ ] **Step 2: Lay the dialog out**

In `app.css`, replace the two rules `.dialog-add-folder .dialog-body { … }` and `.add-folder { … }` (lines 489–490) with:

```css
/* Add folder: places on the left, the folder being looked at on the right. Wide enough for both, and
   a fixed height so the list scrolls inside it and the dialog does not jump as folders differ. */
.dialog-add-folder { width: min(760px, 100%); }
.dialog-add-folder .dialog-body { display: flex; flex-direction: column; height: min(520px, 70dvh); }
.add-folder { flex: 1; min-height: 0; display: grid; grid-template-columns: 180px minmax(0, 1fr); gap: 12px; }
.fb-places { display: flex; flex-direction: column; gap: 2px; min-height: 0; overflow: auto; padding-right: 8px; border-right: 1px solid var(--line); }
.fb-places-head { margin: 10px 8px 2px; font-size: 11px; font-weight: 600; color: var(--muted); }
.fb-place, .fb-folder { display: flex; align-items: center; gap: 8px; width: 100%; padding: 5px 8px; text-align: left; border-radius: var(--r-control); font-size: 13px; }
.fb-place > span, .fb-folder > span { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.fb-place:hover, .fb-folder:hover { background: var(--bg-2); }
.fb-main { display: flex; flex-direction: column; gap: 8px; min-width: 0; min-height: 0; }
.fb-crumbs { display: flex; flex-wrap: wrap; align-items: center; gap: 2px; min-height: 26px; }
.fb-crumb { padding: 2px 6px; border-radius: var(--r-control); font-size: 13px; color: var(--muted); }
.fb-crumb:hover { background: var(--bg-2); color: var(--text); }
.fb-crumb + .fb-crumb::before { content: "›"; margin-right: 6px; color: var(--muted); }
.fb-crumb:last-child { color: var(--text); font-weight: 600; }
.fb-folders { flex: 1; min-height: 0; overflow: auto; padding: 4px; background: var(--bg); border: 1px solid var(--line); border-radius: var(--r-control); }
.fb-folders p { margin: 8px; }
.fb-main .preview-list { flex: none; max-height: 96px; overflow: auto; }
```

Delete the rules this replaces and no longer uses: `.folder-results { … }`, `.folder-results .preview-list { … }`, `.folder-help { … }` and `.folder-help p { … }`.

In the first `@media (max-width: 900px)` block add:

```css
  /* On a phone the places are a row above the folder, and the dialog is the screen. */
  .add-folder { grid-template-columns: minmax(0, 1fr); grid-template-rows: auto minmax(0, 1fr); }
  .fb-places { flex-direction: row; flex-wrap: wrap; padding: 0 0 8px; border-right: 0; border-bottom: 1px solid var(--line); overflow: visible; }
  .fb-place { width: auto; }
  .fb-places-head { display: none; }
```

Check how the dialog's size class is applied before relying on `.dialog-add-folder`: `grep -n "Size" src/Precept.Dashboard.Client/Feedback/Dialog.razor`. The existing rule at line 489 already uses that class name, so the shell adds it; keep whatever name it uses.

- [ ] **Step 3: Describe it for a reader**

In `docs/site/dashboard.md`, find the section that describes adding a folder (`grep -n -i "add folder\|Add a folder" docs/site/dashboard.md`) and replace its description of typing a path with:

```markdown
**+ Add folder** opens a dialog that browses the folders of the machine the dashboard runs on.

| Part | What it does |
| --- | --- |
| Places | Home, Desktop and Documents when they exist, the file system's roots (the drives on Windows), and the folders already on the list. A click goes there. |
| Path | Where you are, one part per folder. A click on a part goes back up to it. |
| Path field | The same folder as text. Paste a path here instead of browsing; completions appear as you type. To copy a path, Shift+right-click the folder in Explorer and choose Copy as path, or select it in Finder and press ⌥⌘C. |
| Folders | The folders inside the one you are in. A click goes in; **Up** goes back. Hidden folders and links are not shown. A folder with more than 500 folders shows the first 500. |
| Found | The test projects in the folder you are in, searched as you arrive. |

**Add folder** adds the folder you are in, and says how many test projects it found. It is off when
there are none. For a folder already on the list it reads **Search again**.

The dashboard only reads folder names while you browse. It asks MSBuild about a project only once
its folder is added, so add only folders you trust.
```

Then build the site, which fails on a broken link or heading:

```bash
dotnet run --project eng/DocsBuilder
```

Expected: `[docs] 44 pages → …/artifacts/site` and no error.

- [ ] **Step 4: Build and run the suite**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj --no-build
```

Expected: no warnings; every test passes.

- [ ] **Step 5: Check it by hand**

Run the dashboard, open Projects, press **Add folder**.

| Check | Expected |
|---|---|
| On open | The dialog shows Home's folders, the crumbs down to Home, the places on the left with "On the list" under them, and the count of test projects found in Home (likely none). |
| Click a folder | Its folders replace the list; the crumbs grow; the path field shows the folder; "Searching…" then the count and the found projects. |
| Click a crumb, and **Up** | Both go back up; the path field and the preview follow. |
| Click a place, and a folder under "On the list" | Goes there. A listed folder says "Already on the list." and the button reads "Search again". |
| Browse to this repository's `samples` folder | "1 test project found in this folder", and the button reads "Add folder · 1 project". Cancel. |
| Click through three folders quickly | The list, the crumbs, the field and the preview all end on the last one. |
| Paste a path into the field | Completions appear as before; once it resolves, the folder list and crumbs move there too. |
| Paste a path that is not a folder | "No folder here." under the field; the list stays where it was; places and crumbs still work. |
| A folder you may not read (for example another user's home) | "Can't read this folder." in the list; places and crumbs still work. |
| Keyboard | Tab reaches places, crumbs, the field, each folder, Cancel and Add. Enter on a folder goes in. Escape closes the dialog. |
| 375px wide | The dialog fills the screen; the places are a wrapped row above; the folder list scrolls. |
| Stop the dashboard while it is open | Add is off; clicking a folder does nothing harmful; after restarting and reloading with the new link the dialog works. |
| Light and dark | Both read well. |

- [ ] **Step 6: Commit**

```bash
git add -A src/Precept.Dashboard.Client docs/site/dashboard.md
git commit -m "feat: a folder is added by browsing to it, with its test projects shown on the way"
```

---

### Task 5: The environment as plain text in its own colour

**Files:**
- Modify: `src/Precept.Dashboard.Client/Shared/EnvironmentPicker.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css`
- Modify: `docs/superpowers/specs/2026-10-13-dashboard-mudblazor-design.md` (amendment 14.1)

**Interfaces:**
- Consumes: `EnvironmentColor.CssClass(name, among)`; `ProjectPage.EnvironmentOf`, `ChooseEnvironment`; `CatalogText.DefaultNote`.
- Produces: nothing new. `EnvironmentChip` is no longer used by the picker; the run bar, the project card and the history rows keep it.

A chip inside a dropdown reads as a control inside a control. The field shows the environment's name as plain text, and the field itself carries the colour: a bar on its left edge and a tinted outline. In the open list each entry is a small dot and a plain name.

- [ ] **Step 1: Redraw the picker**

Replace everything above `@code` in `src/Precept.Dashboard.Client/Shared/EnvironmentPicker.razor` with:

```razor
@inject ProjectPage Page

@*
    Where the environment is chosen: once, beside the project's name, for every run started from its
    page. The name is plain text: a chip inside a dropdown reads as a control inside a control. The
    field itself carries the environment's colour, so a change of target changes how the field looks.
    A project with one environment has nothing to choose and is only told which; one with none is
    told nothing.
*@
@{
    var environments = Project.Facts?.Environments ?? [];
    var current = Page.EnvironmentOf(Project);
}

@if (environments.Count > 1)
{
    <span class="env-picker @EnvironmentColor.CssClass(current, environments)">
        <MudSelect T="string" Label="Environment" Variant="Variant.Outlined" Margin="Margin.Dense" Dense="true" FullWidth="false" RelativeWidth="DropdownWidth.Adaptive"
                   Value="@current" ValueChanged="@(name => Page.ChooseEnvironment(Project.Id, name ?? current))">
            @foreach (var name in environments)
            {
                <MudSelectItem T="string" Value="@name">
                    <span class="env-option">
                        <span class="env-dot @EnvironmentColor.CssClass(name, environments)" aria-hidden="true"></span>
                        <span class="env-option-name">@name</span>
                        @if (name == Project.Facts!.DefaultEnvironment)
                        {
                            <span class="faint env-note">@CatalogText.DefaultNote(Project.Facts.DefaultEnvironmentOrigin)</span>
                        }
                    </span>
                </MudSelectItem>
            }
        </MudSelect>
    </span>
}
else if (current.Length > 0)
{
    <span class="env-static @EnvironmentColor.CssClass(current, environments)"><span class="faint">Environment</span><span class="env-static-name">@current</span></span>
}
```

- [ ] **Step 2: Colour the field, not a chip**

In `app.css`, replace the picker's rules (`.env-picker { … }`, `.env-picker .mud-select { … }`, the `.env-note` rule and its comment, `.env-static { … }`, and the three `.env-option` lines with their comment) with:

```css
/* The environment's dropdown. The name is plain text; the field carries the colour, as a bar on its
   left edge and a tint on its outline, so a change of target changes how the field itself looks.
   --env comes from the env-N class on the wrapper. */
.env-picker { display: inline-flex; align-items: center; }
.env-picker .mud-select { min-width: 150px; max-width: 240px; }
.env-picker .mud-input-outlined-border { border-color: color-mix(in srgb, var(--env) 55%, var(--line-2)); border-left: 4px solid var(--env); }
.env-picker .mud-input-slot { font-weight: 600; }
/* In the field: the name alone. The dot and where the default comes from are for the open list. */
.env-picker .mud-input-slot .env-dot, .env-picker .mud-input-slot .env-note { display: none; }
/* In the list: one line each, as wide as its longest entry. */
.env-option { display: inline-flex; align-items: center; gap: 8px; white-space: nowrap; }
.env-option .env-dot { flex: none; }
/* One environment: nothing to choose, so only told, with the same bar. */
.env-static { display: inline-flex; align-items: baseline; gap: 8px; padding-left: 8px; border-left: 4px solid var(--env); font-size: 12px; }
.env-static-name { font-size: 13px; font-weight: 600; }
```

`.mud-input-outlined-border` and `.mud-input-slot` are MudBlazor's own class names. Step 4 checks in the browser that both rules take effect; if the library names them differently in 9.11.0, read the rendered field's classes in the inspector and use those.

- [ ] **Step 3: Record it in the spec**

In `docs/superpowers/specs/2026-10-13-dashboard-mudblazor-design.md`, in amendment 14.1 under "The environment is not part of a button.", replace the first bullet with:

```markdown
- A project's page has one `Environment` dropdown in its header, beside Refresh and Run. The field
  shows the environment's name as plain text, not as a chip: a chip inside a dropdown reads as a
  control inside a control. The field carries the environment's colour instead, as a bar on its left
  edge and a tint on its outline. In the open list each entry is a dot in its colour and a plain
  name; the default is marked with where it comes from, in the list only.
```

- [ ] **Step 4: Build, run the suite, check by hand**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj --no-build
```

Expected: no warnings; every test passes.

Run the dashboard and open `Precept.Sample.Tests`, which has two environments.

| Check | Expected |
|---|---|
| The field | "Environment" as its label and the name as plain bold text: no pill, no dot. A coloured bar on the field's left edge and a tinted outline, in the environment's colour. |
| Open the list | Each entry is a dot, a plain name and, for the default, where it comes from. One line each. |
| Pick the other environment | The field's bar and outline change colour, and the name changes. The Run button's tooltip names the new target. |
| A project with one environment | "Environment" and the name beside a coloured bar, with nothing to open. |
| Hover and focus | The library's own hover and focus outlines still show, and the bar stays. |
| Light and dark | The name reads well in both; the bar is visible in both. |
| 375px wide | The field wraps with the buttons and does not overflow. |

- [ ] **Step 5: Commit**

```bash
git add -A src/Precept.Dashboard.Client docs/superpowers/specs
git commit -m "feat: the environment is plain text in a field that carries its colour"
```

---

## Done when

- `dotnet build Precept.slnx` has no warnings and `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj` passes.
- The by-hand tables of Tasks 4 and 5 hold in light and dark.
- A folder can be added without typing anything, and still by pasting a path.
- The environment's dropdown shows no chip.

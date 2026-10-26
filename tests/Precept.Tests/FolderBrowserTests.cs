using Precept.Dashboard.Projects;

namespace Precept.Tests;

[TestSuite("Folder browser")]
[TestCategory("unit")]
public class FolderBrowserTests
{
    private readonly List<DirectoryInfo> _dirs = [];

    private DirectoryInfo Root()
    {
        var dir = Directory.CreateTempSubdirectory("precept-folders");
        _dirs.Add(dir);
        return dir;
    }

    [AfterTest]
    public void Cleanup()
    {
        foreach (var dir in _dirs)
        {
            try { dir.Delete(recursive: true); } catch (IOException) { }
        }
    }

    private static string Csproj(string folder, string name, bool precept = true)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name + ".csproj");
        File.WriteAllText(path, precept ? "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>" : "<Project />");
        return path;
    }

    [Test("Suggestions list the subfolders that start with what was typed, ignoring case")]
    public void SuggestsByPrefix()
    {
        var root = Root();
        foreach (var name in new[] { "acme", "Acme-legacy", "beta", ".hidden" })
        {
            root.CreateSubdirectory(name);
        }
        File.WriteAllText(Path.Combine(root.FullName, "acme-notes.txt"), "");

        var result = FolderBrowser.Suggest(Path.Combine(root.FullName, "ac"));

        Check.Equal(new[] { "acme", "Acme-legacy" }, result.Names.ToArray(), "folders only, prefix, case-insensitive");
        Check.Equal<string?>(null, result.Problem, "no problem");
    }

    [Test("A path that ends in a separator lists every visible subfolder")]
    public void TrailingSeparatorListsAll()
    {
        var root = Root();
        root.CreateSubdirectory("one");
        root.CreateSubdirectory(".git");

        var result = FolderBrowser.Suggest(root.FullName + Path.DirectorySeparatorChar);

        Check.Equal(new[] { "one" }, result.Names.ToArray(), "hidden folders are skipped");
    }

    [Test("Suggestions stop at fifty")]
    public void SuggestionsAreCapped()
    {
        var root = Root();
        for (var i = 0; i < 60; i++)
        {
            root.CreateSubdirectory($"f{i:D2}");
        }

        Check.Equal(FolderBrowser.MaxSuggestions, FolderBrowser.Suggest(root.FullName + "/").Names.Count, "capped");
    }

    [Test("A tilde means the home folder, and a relative path suggests nothing")]
    public void TildeAndRelative()
    {
        var home = Root();
        home.CreateSubdirectory("work");

        Check.Equal(new[] { "work" }, FolderBrowser.Suggest("~/w", home.FullName).Names.ToArray(), "~/ expands");
        Check.Equal(0, FolderBrowser.Suggest("work/a", home.FullName).Names.Count, "relative gives nothing");
    }

    [Test("A missing parent suggests nothing and reports no problem")]
    public void MissingParent()
    {
        var result = FolderBrowser.Suggest(Path.Combine(Root().FullName, "nope", "x"));

        Check.Equal(0, result.Names.Count, "nothing");
        Check.Equal<string?>(null, result.Problem, "a folder that isn't there is not a problem while typing");
    }

    [Test("Suggest reports a problem when the folder cannot be listed")]
    public void SuggestUnreadable()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var locked = Root().CreateSubdirectory("locked");
        File.SetUnixFileMode(locked.FullName, UnixFileMode.None);
        try
        {
            var result = FolderBrowser.Suggest(Path.Combine(locked.FullName, "x"));

            Check.Equal("Can't read this folder.", result.Problem, "no permission to list it");
        }
        finally
        {
            File.SetUnixFileMode(locked.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Test("The preview reports a problem when the folder cannot be read")]
    public async Task PreviewUnreadable()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var locked = Root().CreateSubdirectory("locked");
        File.SetUnixFileMode(locked.FullName, UnixFileMode.None);
        try
        {
            var result = await FolderBrowser.PreviewAsync(locked.FullName, _ => { }, CancellationToken.None);

            Check.Equal("Can't read this folder.", result.Problem, "the probe cannot enumerate it");
        }
        finally
        {
            File.SetUnixFileMode(locked.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Test("The preview streams each candidate project and reports the total")]
    public async Task PreviewStreams()
    {
        var root = Root();
        Csproj(Path.Combine(root.FullName, "src", "Api.Tests"), "Api.Tests");
        Csproj(Path.Combine(root.FullName, "Web.Tests"), "Web.Tests");
        Csproj(Path.Combine(root.FullName, "Lib"), "Lib", precept: false);

        var seen = new List<PreviewedProject>();
        var result = await FolderBrowser.PreviewAsync(root.FullName, seen.Add, CancellationToken.None);

        Check.Equal(2, result.Found, "two candidates");
        Check.False(result.Truncated, "not truncated");
        Check.True(seen.Any(p => p.Name == "Api.Tests" && p.Folder == Path.Combine("src", "Api.Tests")), "relative folder");
    }

    [Test("The preview names the full folder it searched, with the tilde expanded and no trailing separator")]
    public async Task PreviewNamesFolder()
    {
        var home = Root();
        var work = home.CreateSubdirectory("work");

        var result = await FolderBrowser.PreviewAsync("~/work/", _ => { }, CancellationToken.None, home.FullName);

        Check.Equal<string?>(work.FullName, result.Folder, "the form a listed folder has");
    }

    [Test("The preview says when the path is not a folder, or not a full path")]
    public async Task PreviewProblems()
    {
        var missing = await FolderBrowser.PreviewAsync(Path.Combine(Root().FullName, "nope"), _ => { }, CancellationToken.None);
        var relative = await FolderBrowser.PreviewAsync("work", _ => { }, CancellationToken.None);

        Check.Equal("No folder here.", missing.Problem, "missing");
        Check.Equal("Use a full path, like ~/work.", relative.Problem, "relative");
    }

    [Test("A cancelled preview stops")]
    public async Task PreviewCancels()
    {
        var root = Root();
        Csproj(Path.Combine(root.FullName, "A"), "A");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Check.ThrowsAsync<OperationCanceledException>(() => FolderBrowser.PreviewAsync(root.FullName, _ => { }, cts.Token), "cancelled");
    }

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

    [Test("A path no file system could hold is answered like any other that is not there")]
    public void BrowseSurvivesAnImpossiblePath()
    {
        var home = Root();

        var listing = FolderBrowser.Browse(Path.Combine(home.FullName, "a\0b"), home.FullName);

        Check.Equal("No folder here.", listing.Problem!, "not an exception: the page would wait for an answer that never came");
        Check.Equal("Home", listing.Places[0].Name, "and the places are still offered");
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
}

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
}

using System.ComponentModel;
using System.Text.Json;

namespace Precept.Dashboard.Projects;

/// <summary>What the page shows of a project's tests, and how far to trust it.</summary>
internal sealed record TestListing(
    IReadOnlyList<ListedTestView> Tests,
    string? PreceptVersion,
    bool NamesOnly,
    bool FromLastGoodBuild,
    string? Note,
    DateTimeOffset ListedAt);

internal sealed record ListedTestView(
    string Id,
    string Name,
    string Suite,
    string ClassName,
    IReadOnlyList<string> Tags,
    string? File,
    int? Line,
    int MaxAttempts);

/// <summary>Builds a project and asks the built app which tests it has, the way a run would discover them.</summary>
internal sealed class TestLister(IProcessRunner runner, Func<string> tempFile)
{
    public static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ListTimeout = TimeSpan.FromMinutes(2);

    private const string BuildFailed = "The build failed. See Output.";
    private const string BuildFailedKeptPrevious = "The build failed; showing the tests from the last successful build.";
    private const string ListFailed = "The tests could not be listed. See Output.";
    private const string NamesOnlyNote = "Update Precept to see suites and tags.";

    // The heading MTP 1 printed above the names. MTP 2 prints none, and localises the summary
    // below them, so the names are found by their indent rather than by any text around them.
    private const string AvailableHeading = "The following tests are available";

    // The folders a build or a run writes to, and the ones an IDE rewrites while it is open. A change
    // there says nothing about the tests, and counting it would rebuild the project on every open.
    private static readonly string[] IgnoredFolders = ["bin", "obj", "TestResults", "node_modules"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly IReadOnlyDictionary<string, string> NoVariables = new Dictionary<string, string>();

    private readonly Lock _liveGate = new();
    private readonly HashSet<IRunningProcess> _live = [];
    private bool _closed;

    /// <summary>Turns a time limit into the one actually applied; tests shorten them.</summary>
    public Func<TimeSpan, TimeSpan> Limits { get; init; } = limit => limit;

    /// <summary>Builds, then lists. <paramref name="onLine"/> gets every line of build and list output, for the Output panel.</summary>
    public async Task<TestListing> ListAsync(
        string projectPath,
        ProjectFacts facts,
        TestListing? previous,
        Action<string> onLine,
        CancellationToken ct)
    {
        // Taken before the build, so an edit saved while it runs still makes the result stale.
        var started = DateTimeOffset.UtcNow;
        var folder = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;

        var build = await RunAsync(new ProcessSpec("dotnet", ["build", projectPath, "-nologo", "-v", "q"], folder, NoVariables), onLine, BuildTimeout, ct);
        if (build is not 0)
        {
            return Unlisted(build is null ? Cancelled(BuildTimeout) : previous is null ? BuildFailed : BuildFailedKeptPrevious);
        }

        var frameworks = facts.TargetFrameworks;
        var app = facts.TargetPath;

        // A multi-target project evaluates to no TargetPath at all: only an inner build, one per
        // framework, has an output. The first framework is the one a plain `dotnet run` picks.
        if (string.IsNullOrEmpty(app) && frameworks.Count > 0)
        {
            app = await TargetPathForAsync(projectPath, folder, frameworks[0], onLine, ct) ?? "";
        }

        if (string.IsNullOrEmpty(app))
        {
            return Unlisted("MSBuild did not name the built app, so its tests cannot be listed.");
        }

        var frameworkNote = frameworks.Count > 1
            ? $"Listed for {frameworks[0]}; this project also builds for {string.Join(", ", frameworks.Skip(1))}."
            : null;

        var file = tempFile();
        try
        {
            // A temp file made in advance is empty, and an empty file is not a listing.
            TryDelete(file);
            var listed = await RunAsync(new ProcessSpec("dotnet", [app, "--list-tests", "--precept-list-json", file], folder, NoVariables), onLine, ListTimeout, ct);
            if (listed is null)
            {
                return Unlisted(Cancelled(ListTimeout));
            }

            if (listed == 0 && Read(file, folder) is { } found)
            {
                return new TestListing(found.Tests, found.Version ?? facts.PreceptVersion, false, false, frameworkNote, started);
            }
        }
        finally
        {
            TryDelete(file);
        }

        // A Precept from before --precept-list-json refuses the option; plain --list-tests still names every test.
        var output = new List<string>();
        var plain = await RunAsync(
            new ProcessSpec("dotnet", [app, "--list-tests"], folder, NoVariables),
            line =>
            {
                onLine(line);
                lock (output)
                {
                    output.Add(line);
                }
            },
            ListTimeout,
            ct);

        if (plain is null)
        {
            return Unlisted(Cancelled(ListTimeout));
        }

        if (plain != 0)
        {
            return Unlisted(ListFailed);
        }

        // Past the runner's drain grace a line can still arrive, so the parse reads a copy.
        List<string> lines;
        lock (output)
        {
            lines = [.. output];
        }

        var tests = TestNames(lines).Select(name => new ListedTestView(name, name, facts.Name, "", [], null, null, 1)).ToList();
        var note = frameworkNote is null ? NamesOnlyNote : $"{frameworkNote} {NamesOnlyNote}";
        return new TestListing(tests, facts.PreceptVersion, true, false, note, started);

        TestListing Unlisted(string why) => previous is null
            ? new TestListing([], facts.PreceptVersion, false, false, why, started)
            : previous with { FromLastGoodBuild = true, Note = why };
    }

    /// <summary>
    /// Kills every build and listing still running, and any started from now on. The dashboard calls
    /// this on its way out: a cancelled token only kills a process once its listing wakes up to it,
    /// and by then <c>Main</c> may have returned and left the build running with no owner.
    /// </summary>
    public void KillAll()
    {
        List<IRunningProcess> live;
        lock (_liveGate)
        {
            _closed = true;
            live = [.. _live];
        }

        foreach (var process in live)
        {
            process.Kill();
        }
    }

    /// <summary>
    /// The names in plain <c>--list-tests</c> output: every line after MTP 1's heading, or with no
    /// heading the first block of indented lines. The runner's own notes come before that block, are
    /// not indented, and end at a blank line; MTP 2's summary is the first unindented line after it,
    /// and its indented duration line is past the end - also when there are no tests at all.
    /// </summary>
    internal static List<string> TestNames(IEnumerable<string> output)
    {
        var names = new List<string>();
        var heading = false;
        var pastNotes = false;
        foreach (var line in output)
        {
            if (line.Contains(AvailableHeading, StringComparison.OrdinalIgnoreCase))
            {
                names.Clear();
                heading = true;
            }
            else if (string.IsNullOrWhiteSpace(line))
            {
                pastNotes = true;
            }
            else if (heading || char.IsWhiteSpace(line[0]))
            {
                names.Add(line.Trim());
            }
            else if (names.Count > 0 || pastNotes)
            {
                break;
            }
        }

        return names;
    }

    /// <summary>
    /// Whether any source file is newer than the listing. Build output, test results, hidden folders
    /// and generated code-behind do not count.
    /// </summary>
    public static bool IsStale(string projectPath, TestListing listing)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(projectPath));
        return folder is not null && Directory.Exists(folder) && HasNewer(new DirectoryInfo(folder), listing.ListedAt.UtcDateTime);
    }

    private static bool HasNewer(DirectoryInfo directory, DateTime since)
    {
        try
        {
            // Reqnroll writes a feature's code-behind beside it during the build, after the listing's
            // start time; the feature file it is made from is what counts.
            if (directory.EnumerateFiles().Any(file => file.LastWriteTimeUtc > since &&
                                                       !file.Name.EndsWith(".feature.cs", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            return directory.EnumerateDirectories()
                .Where(sub => !sub.Name.StartsWith('.') &&
                              !IgnoredFolders.Contains(sub.Name, StringComparer.OrdinalIgnoreCase) &&
                              !sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
                .Any(sub => HasNewer(sub, since));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be read cannot be what changed the tests either.
            return false;
        }
    }

    private static string Cancelled(TimeSpan limit) => $"Cancelled after {(int)limit.TotalMinutes} minutes.";

    /// <summary>The exit code, or null when the time limit ran out and the process was killed.</summary>
    private async Task<int?> RunAsync(ProcessSpec spec, Action<string> onLine, TimeSpan limit, CancellationToken ct)
    {
        IRunningProcess process;
        try
        {
            process = runner.Start(spec, onLine);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            onLine($"{spec.FileName} could not be started: {ex.Message}");
            return -1;
        }

        bool closed;
        lock (_liveGate)
        {
            closed = _closed;
            if (!closed)
            {
                _live.Add(process);
            }
        }

        // Started in the same instant KillAll ran: nothing else would ever end it.
        if (closed)
        {
            process.Kill();
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Limits(limit));
        try
        {
            return await process.Exited.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill();

            // Bounded: a tree that will not die must not hold the listing, or the dashboard's shutdown, forever.
            try
            {
                await process.Exited.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            }
            catch (TimeoutException)
            {
            }

            ct.ThrowIfCancellationRequested();
            return null;
        }
        finally
        {
            lock (_liveGate)
            {
                _live.Remove(process);
            }
        }
    }

    private async Task<string?> TargetPathForAsync(string projectPath, string folder, string framework, Action<string> onLine, CancellationToken ct)
    {
        var lines = new List<string>();
        var code = await RunAsync(
            new ProcessSpec("dotnet", ["msbuild", projectPath, "-nologo", "-getProperty:TargetPath", $"-p:TargetFramework={framework}"], folder, NoVariables),
            line =>
            {
                onLine(line);
                lines.Add(line);
            },
            ListTimeout,
            ct);

        return code == 0 ? lines.LastOrDefault(line => !string.IsNullOrWhiteSpace(line))?.Trim() : null;
    }

    private static (IReadOnlyList<ListedTestView> Tests, string? Version)? Read(string file, string folder)
    {
        ListingFile? listing;
        try
        {
            if (!File.Exists(file))
            {
                return null;
            }

            listing = JsonSerializer.Deserialize<ListingFile>(File.ReadAllText(file), Json);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (listing?.Tests is null)
        {
            return null;
        }

        var prefix = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
        var tests = listing.Tests
            .Where(test => !string.IsNullOrEmpty(test.Id))
            .Select(test => new ListedTestView(
                test.Id!,
                test.Name ?? test.Id!,
                test.Suite ?? "",
                test.ClassName ?? "",
                test.Tags ?? [],
                test.File is { Length: > 0 } source && Path.IsPathFullyQualified(source) && source.StartsWith(prefix, StringComparison.Ordinal)
                    ? Path.GetRelativePath(folder, source)
                    : test.File,
                test.Line,
                Math.Max(1, test.MaxAttempts)))
            .ToList();

        return (tests, string.IsNullOrEmpty(listing.PreceptVersion) ? null : listing.PreceptVersion);
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left in the temp folder, which the system cleans; nothing reads it again.
        }
    }

    // The dashboard's own copy of the file Precept.TestPlatform writes: the tool does not reference
    // the runner, and a project on an older or newer Precept may leave out or add fields.
    private sealed record ListingFile(string? PreceptVersion, IReadOnlyList<ListingEntry>? Tests);

    private sealed record ListingEntry(
        string? Id,
        string? Name,
        string? Suite,
        string? ClassName,
        IReadOnlyList<string>? Tags,
        string? File,
        int? Line,
        int MaxAttempts);
}

using System.Globalization;
using System.Text.RegularExpressions;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard.Client.Catalog;

/// <summary>How the Projects view words things: names, paths, times and shares.</summary>
public static partial class CatalogText
{
    /// <summary>The project's own name, else its file's without the extension.</summary>
    public static string NameOf(ProjectView project) =>
        project.Facts?.Name is { Length: > 0 } name ? name : ProjectFile().Replace(Segments(project.Path).LastOrDefault() ?? project.Path, "");

    /// <summary>
    /// The folder and its parent, not the file: two projects of the same name differ in where they
    /// live, and their file name is the same as their name.
    /// </summary>
    public static string ShortPath(string path)
    {
        var folders = Segments(path)[..^1];
        return folders.Length <= 2 ? path : "…/" + string.Join('/', folders[^2..]);
    }

    public static string FileName(string path) => Segments(path).LastOrDefault() ?? path;

    public static string Ago(DateTimeOffset at, DateTimeOffset now)
    {
        var seconds = Math.Max(0, (now - at).TotalSeconds);
        return seconds switch
        {
            < 60 => "just now",
            < 3600 => $"{(int)(seconds / 60)} min ago",
            < 86400 => $"{(int)(seconds / 3600)} h ago",
            _ => $"{(int)(seconds / 86400)} d ago",
        };
    }

    /// <summary>A duration that is over: "4.2 s", "38 s", "2 min 05 s", "1 h 04 min".</summary>
    public static string Duration(TimeSpan took)
    {
        var s = Math.Max(0, took.TotalSeconds);
        if (s < 10)
        {
            return s.ToString("0.0", CultureInfo.InvariantCulture) + " s";
        }

        if (s < 60)
        {
            return $"{Math.Round(s)} s";
        }

        var minutes = (int)(s / 60);
        return minutes < 60 ? $"{minutes} min {(int)(s % 60):00} s" : $"{minutes / 60} h {minutes % 60:00} min";
    }

    /// <summary>A clock that is still going, in whole seconds so it ticks rather than flickers: "0:07", "12:40".</summary>
    public static string Clock(TimeSpan elapsed)
    {
        var s = (long)Math.Max(0, elapsed.TotalSeconds);
        var m = s / 60;
        return m < 60 ? $"{m}:{s % 60:00}" : $"{m / 60}:{m % 60:00}:{s % 60:00}";
    }

    /// <summary>A share that is not nothing never reads 0%, and one that is not everything never reads 100%.</summary>
    public static int Percent(int part, int whole)
    {
        if (whole <= 0)
        {
            return 0;
        }

        var pct = (int)Math.Round(part * 100.0 / whole, MidpointRounding.AwayFromZero);
        return part > 0 && part < whole ? Math.Clamp(pct, 1, 99) : pct;
    }

    public static string Plural(int count, string word) => $"{count} {word}{(count == 1 ? "" : "s")}";

    /// <summary>The first line only: a whole error can be an MSBuild log.</summary>
    public static string FirstLine(string? text) => (text ?? "").Split('\n')[0].TrimEnd('\r');

    /// <summary>
    /// The note beside a project's default environment in the picker: where the default comes from,
    /// when that is somewhere a reader could go and change it.
    /// </summary>
    public static string DefaultNote(string origin) =>
        origin is "" or "default" ? "default" : $"default, from {origin}";

    /// <summary>
    /// A card's line about its latest run: when, how long, and how much of the project it ran. The
    /// environment is not in it: the chip beside it says that, in its colour.
    /// </summary>
    public static string LatestFacts(LastRun run, int? testCount, DateTimeOffset now)
    {
        var ran = run.Passed + run.Failed + run.Skipped;
        var facts = new List<string> { Ago(run.At, now) };
        if (run.StartedAt is { } started)
        {
            facts.Add(Duration(run.At - started));
        }

        if (testCount is { } count && ran < count)
        {
            facts.Add($"{ran} of {count} run");
        }

        return string.Join(" · ", facts);
    }

    /// <summary>How many of the project's tests its latest run did not reach; none when the project has not been counted.</summary>
    public static int NotRun(LastRun run, int? testCount) =>
        Math.Max(0, (testCount ?? 0) - (run.Passed + run.Failed + run.Skipped));

    private static string[] Segments(string path) => path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);

    [GeneratedRegex(@"\.[^.]+proj$", RegexOptions.IgnoreCase)]
    private static partial Regex ProjectFile();
}

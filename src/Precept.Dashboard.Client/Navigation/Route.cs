namespace Precept.Dashboard.Client.Navigation;

public enum PageTab
{
    Live,
    Projects,
}

public enum LiveLayout
{
    List,
    Grid,
}

/// <summary>
/// Where the page is, as its address says after the <c>#</c>. The hash is the page's only navigation
/// state, so a reload or a shared link lands on the same view. The forms are the ones the page has always had,
/// so a saved link keeps working: <c>#/live</c>, <c>#/live/grid</c>, <c>#/live/run/{id}</c>, <c>#/projects</c> and <c>#/projects/{id}</c>.
/// </summary>
public sealed record Route(PageTab Tab, LiveLayout Layout = LiveLayout.List, string? ProjectId = null, string? RunId = null)
{
    public static Route LiveList { get; } = new(PageTab.Live);

    public static Route Projects { get; } = new(PageTab.Projects);

    public static Route Project(string id) => new(PageTab.Projects, ProjectId: id);

    /// <summary>One run, open on its own page.</summary>
    public static Route Run(string id) => new(PageTab.Live, RunId: id);

    /// <summary>
    /// Reads a fragment, with or without its <c>#</c>. Anything it does not recognise is Runs:
    /// that is where a run started from a terminal is looked for.
    /// </summary>
    public static Route Parse(string? fragment)
    {
        var hash = (fragment ?? "").TrimStart('#');
        switch (hash)
        {
            case "/live/grid":
            case LegacyGrid:
                return new Route(PageTab.Live, LiveLayout.Grid);
            case "/projects":
                return Projects;
        }

        if (hash.StartsWith("/projects/", StringComparison.Ordinal))
        {
            try
            {
                var id = Uri.UnescapeDataString(hash["/projects/".Length..]);
                return id.Length > 0 ? Project(id) : Projects;
            }
            catch (UriFormatException)
            {
                return Projects;
            }
        }

        if (hash.StartsWith(RunPrefix, StringComparison.Ordinal))
        {
            try
            {
                var id = Uri.UnescapeDataString(hash[RunPrefix.Length..]);
                return id.Length > 0 ? Run(id) : LiveList;
            }
            catch (UriFormatException)
            {
                return LiveList;
            }
        }

        return LiveList;
    }

    /// <summary>The Grid had a tab of its own before it became a layout of Runs.</summary>
    public const string LegacyGrid = "/grid";

    private const string RunPrefix = "/live/run/";

    /// <summary>The fragment for this route, <c>#</c> included.</summary>
    public string ToFragment() => (Tab, Layout, ProjectId, RunId) switch
    {
        (PageTab.Projects, _, { } id, _) => "#/projects/" + Uri.EscapeDataString(id),
        (PageTab.Projects, _, null, _) => "#/projects",
        (PageTab.Live, _, _, { } run) => "#" + RunPrefix + Uri.EscapeDataString(run),
        (PageTab.Live, LiveLayout.Grid, _, _) => "#/live/grid",
        _ => "#/live",
    };
}

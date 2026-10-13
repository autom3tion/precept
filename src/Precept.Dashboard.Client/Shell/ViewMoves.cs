using Precept.Dashboard.Client.Navigation;

namespace Precept.Dashboard.Client.Shell;

/// <summary>How a view arrives when the route changes.</summary>
internal enum ViewMove
{
    None,
    FromRight,
    FromLeft,
    In,
    Out,
}

/// <summary>
/// Which way the page moves between two routes. The tabs sit in a row, so a change of tab comes from
/// the side the new tab is on; a project is inside the list, so opening one moves inward and leaving
/// it moves outward — which is what Back looks like too, since Back is only another route change.
/// </summary>
internal static class ViewMoves
{
    public static ViewMove Between(Route from, Route to)
    {
        if (from.Tab != to.Tab)
        {
            return to.Tab > from.Tab ? ViewMove.FromRight : ViewMove.FromLeft;
        }

        // The grid and the list are two layouts of one view, and say so in Layout, not here.
        if (from.ProjectId == to.ProjectId)
        {
            return ViewMove.None;
        }

        return to.ProjectId is null ? ViewMove.Out : ViewMove.In;
    }

    public static string? CssClass(ViewMove move) => move switch
    {
        ViewMove.FromRight => "from-right",
        ViewMove.FromLeft => "from-left",
        ViewMove.In => "in",
        ViewMove.Out => "out",
        _ => null,
    };
}

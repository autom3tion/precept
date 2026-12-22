using Precept.Dashboard.Projects;

namespace Precept.Dashboard.Client.Catalog;

/// <summary>
/// One save of a variable set, from the click to its answer, for the two dialogs that make one. The
/// sets also arrive when another page saves and when this one reconnects, and neither says that this
/// save landed.
/// </summary>
internal sealed class VariableSave(ProjectPage page)
{
    /// <summary>What the reader is told when the connection dropped before the answer came.</summary>
    public const string Unconfirmed =
        "The connection to the dashboard dropped before it answered, so this may not have been saved. Save again.";

    private string? _requestId;

    public bool Pending => _requestId is not null;

    /// <summary>Sends the set. Null when it was sent, or why it was not.</summary>
    public string? Start(string projectId, string? environment, IReadOnlyList<VariableEdit> variables)
    {
        var requestId = Guid.NewGuid().ToString("N");
        var problem = page.SaveVariables(projectId, environment, variables, requestId);
        _requestId = problem is null ? requestId : null;
        return problem;
    }

    /// <summary>Whether sets that arrived are the answer to this save; if they are, it has ended.</summary>
    public bool Answered(string? requestId)
    {
        return requestId is not null && requestId == _requestId && End();
    }

    /// <summary>Ends it without its answer: refused, dropped, or no longer of interest. True when one was pending.</summary>
    public bool End()
    {
        var pending = Pending;
        _requestId = null;
        return pending;
    }
}

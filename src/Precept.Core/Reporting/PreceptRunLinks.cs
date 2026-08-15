namespace Precept;

/// <summary>Somewhere this run ended up, worth linking to from anywhere else reporting it.</summary>
/// <param name="Name">What the destination is called — <c>ReportPortal</c>, <c>Azure DevOps</c>.</param>
/// <param name="Url">Where it is.</param>
public sealed record PreceptRunLink(string Name, string Url);

/// <summary>
/// A noticeboard for the addresses a run acquires while it is running: the ReportPortal launch, the
/// Azure DevOps test run, a dashboard of your own. Reporters that create one post it here, and
/// reporters that link out — the Teams card — read it.
/// </summary>
/// <remarks>
/// <para>
/// It exists because those addresses are not knowable in advance. A launch id is assigned by
/// ReportPortal when the launch is opened, so no amount of configuration in a test project could
/// carry it, and the only other way for one reporter to link another's destination would be a
/// package reference between them.
/// </para>
/// <para>
/// <b>It is a noticeboard, not a protocol.</b> Every reporter runs on a pump of its own, so nothing
/// orders one reporter's <see cref="IPreceptReporter.OnRunStartingAsync"/> against another's — a
/// reader takes whatever has been posted by the time it looks, and renders one link fewer when a
/// destination was slower to open than the run was to finish. That is the right trade here: a
/// missing button is worth less than a run that waits on somebody's web service before its first
/// test.
/// </para>
/// <para>
/// Registered for every run, so a reporter of your own can take it as a constructor dependency and
/// either post to it or read it.
/// </para>
/// </remarks>
public sealed class PreceptRunLinks
{
    private readonly List<PreceptRunLink> _links = [];

    /// <summary>
    /// Posts a link, replacing any with the same name. Blank names and addresses are ignored, so a
    /// caller with nothing to post needs no condition of its own.
    /// </summary>
    /// <param name="name">What the destination is called.</param>
    /// <param name="url">Where it is.</param>
    public void Add(string name, string? url)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        var link = new PreceptRunLink(name.Trim(), url.Trim());

        // A plain lock: this is a handful of writes per run from a handful of pumps, and the reader
        // wants the order they were posted in rather than a dictionary's.
        lock (_links)
        {
            var existing = _links.FindIndex(l => string.Equals(l.Name, link.Name, StringComparison.OrdinalIgnoreCase));

            if (existing < 0)
            {
                _links.Add(link);
            }
            else
            {
                // The address is updated, the name is not: the name is what a button already says,
                // and a second posting differing only in its casing should not rewrite the label.
                _links[existing] = _links[existing] with { Url = link.Url };
            }
        }
    }

    /// <summary>What has been posted so far, in the order it was posted.</summary>
    public IReadOnlyList<PreceptRunLink> All()
    {
        lock (_links)
        {
            return [.. _links];
        }
    }
}

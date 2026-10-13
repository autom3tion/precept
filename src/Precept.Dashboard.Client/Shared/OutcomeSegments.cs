namespace Precept.Dashboard.Client.Shared;

/// <summary>One stretch of an outcome bar: its tone, where it starts and how wide it is, out of 100.</summary>
internal sealed record OutcomeSegment(string Tone, double X, double Width);

/// <summary>
/// Splits a run's counts into the stretches of one bar. Failures come first, and no kind that has
/// tests is drawn narrower than <see cref="MinimumWidth"/>: one failure in a thousand tests is a
/// tenth of a percent of the bar, which is nothing on screen, and it is the one the reader needs.
/// </summary>
internal static class OutcomeSegments
{
    /// <summary>The narrowest a kind with any tests is drawn, in the bar's 100 units.</summary>
    public const double MinimumWidth = 2;

    public static IReadOnlyList<OutcomeSegment> Of(int passed, int failed, int skipped, int notRun = 0)
    {
        var counts = new[] { ("fail", failed), ("pass", passed), ("skip", skipped), ("idle", notRun) }
            .Where(kind => kind.Item2 > 0)
            .ToList();
        var total = counts.Sum(kind => (double)kind.Item2);
        if (total <= 0)
        {
            return [];
        }

        // Widen what is too narrow, then take that width back from the rest in proportion, so the
        // bar stays exactly full.
        var widths = counts.Select(kind => kind.Item2 / total * 100).ToList();
        var small = widths.Select(width => width < MinimumWidth).ToList();
        var given = small.Count(isSmall => isSmall) * MinimumWidth;
        var rest = widths.Where((_, i) => !small[i]).Sum();
        var segments = new List<OutcomeSegment>(counts.Count);
        var x = 0.0;
        for (var i = 0; i < counts.Count; i++)
        {
            var width = small[i] ? MinimumWidth : widths[i] / rest * (100 - given);
            segments.Add(new OutcomeSegment(counts[i].Item1, x, width));
            x += width;
        }

        return segments;
    }
}

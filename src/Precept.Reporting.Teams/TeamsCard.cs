using System.Globalization;
using System.Text;

namespace Precept.Reporting.Teams;

/// <summary>
/// Builds the Adaptive Card the reporter posts, in whichever
/// <see cref="PreceptTeamsCardVariant"/> the suite asked for.
/// </summary>
/// <remarks>
/// Kept out of <see cref="TeamsReporter"/> so a layout is a value built from a summary, with no HTTP
/// client anywhere near it: what a card looks like is the part that changes, and it is testable by
/// serialising it.
/// </remarks>
internal static class TeamsCard
{
    /// <summary>The whole webhook payload — the <c>attachments</c> envelope with one card in it.</summary>
    public static object Message(PreceptRunSummary run, PreceptTeamsSettings settings, Func<string, string?> variable)
    {
        var build = TeamsPipeline.Detect(variable);

        return new
        {
            type = "message",
            attachments = new[]
            {
                new
                {
                    contentType = "application/vnd.microsoft.card.adaptive",
                    content = Content(run, settings, build),
                },
            },
        };
    }

    private static object Content(PreceptRunSummary run, PreceptTeamsSettings settings, TeamsPipelineBuild? build)
    {
        var compact = settings.Variant is PreceptTeamsCardVariant.Compact;

        return new
        {
            // No "$schema": it is optional, and an anonymous type cannot carry a property name
            // starting with a dollar sign.
            type = "AdaptiveCard",
            version = "1.4",

            // Teams renders a card at about half the conversation's width unless asked otherwise,
            // which crushes a row of count tiles into two lines. A one-line card wants the default.
            msteams = compact ? null : new { width = "Full" },
            body = Body(run, settings, build),
            actions = Actions(settings, build),
        };
    }

    private static List<object> Body(PreceptRunSummary run, PreceptTeamsSettings settings, TeamsPipelineBuild? build)
    {
        if (settings.Variant is PreceptTeamsCardVariant.Compact)
        {
            return Compact(run, settings);
        }

        var body = Summary(run, settings);

        if (settings.Variant is PreceptTeamsCardVariant.Pipeline)
        {
            body.AddRange(PipelineFacts(build));
        }

        if (settings.Variant is PreceptTeamsCardVariant.Detailed)
        {
            body.AddRange(Failures(run, settings));
        }

        return body;
    }

    /// <summary>One line and a button, for a channel that hears from several suites a day.</summary>
    private static List<object> Compact(PreceptRunSummary run, PreceptTeamsSettings settings) =>
    [
        new
        {
            type = "TextBlock",
            wrap = true,
            size = "Medium",
            text = $"{Glyph(run)} **{Escape(Title(run, settings))}** — {Verdict(run)} · {PassRate(run)} · {Format(run.Duration)}",
        },
    ];

    /// <summary>
    /// The default card: the verdict, the counts as tiles, the pass rate, and where the run came
    /// from. Deliberately no failure messages — a channel is where a run is noticed, not where it is
    /// diagnosed, and a stack trace pasted into it buries the next suite's card.
    /// </summary>
    private static List<object> Summary(PreceptRunSummary run, PreceptTeamsSettings settings)
    {
        var body = new List<object>
        {
            new
            {
                type = "Container",
                style = run.IsSuccess ? "good" : "attention",

                // Bleed takes the tint to the card's own edges; without it the header is a tinted
                // box floating inside a white one.
                bleed = true,
                items = new object[] { Header(run, settings) },
            },
        };

        if (settings.ImagePlacement is PreceptTeamsImagePlacement.Banner && Image(settings, "Stretch") is { } banner)
        {
            body.Add(banner);
        }

        body.Add(Tiles(run));

        if (Bar(run) is { } bar)
        {
            body.AddRange(bar);
        }

        if (Facts(run, settings) is { Count: > 0 } facts)
        {
            body.Add(new { type = "FactSet", separator = true, facts });
        }

        return body;
    }

    private static object Header(PreceptRunSummary run, PreceptTeamsSettings settings)
    {
        var columns = new List<object>
        {
            new
            {
                type = "Column",
                width = "auto",
                verticalContentAlignment = "Center",
                items = new object[] { new { type = "TextBlock", size = "ExtraLarge", text = Glyph(run) } },
            },
            new
            {
                type = "Column",
                width = "stretch",
                verticalContentAlignment = "Center",
                items = new object[]
                {
                    new
                    {
                        type = "TextBlock",
                        size = "Large",
                        weight = "Bolder",
                        wrap = true,
                        text = Escape(Title(run, settings)),
                    },
                    new
                    {
                        type = "TextBlock",
                        spacing = "None",
                        isSubtle = true,
                        wrap = true,
                        text = $"{Verdict(run)} · {Format(run.Duration)}",
                    },
                },
            },
        };

        if (settings.ImagePlacement is PreceptTeamsImagePlacement.Thumbnail && Image(settings, "Small") is { } thumbnail)
        {
            columns.Add(new
            {
                type = "Column",
                width = "auto",
                verticalContentAlignment = "Center",
                items = new object[] { thumbnail },
            });
        }

        return new { type = "ColumnSet", columns };
    }

    /// <summary>
    /// The counts, one column each. Passed, failed and skipped are always there — a zero is an
    /// answer — while flaky and inconclusive appear only when the run had any, because a column of
    /// noughts for a state nobody uses is what makes a card look like a form.
    /// </summary>
    private static object Tiles(PreceptRunSummary run)
    {
        var tiles = new List<object>
        {
            Tile("Passed", run.Passed, "Good"),
            Tile("Failed", run.Failed, "Attention"),
            Tile("Skipped", run.Skipped, "Accent"),
        };

        if (run.Flaky > 0)
        {
            tiles.Add(Tile("Flaky", run.Flaky, "Warning"));
        }

        if (run.Inconclusive > 0)
        {
            tiles.Add(Tile("Inconclusive", run.Inconclusive, "Warning"));
        }

        return new { type = "ColumnSet", spacing = "Medium", columns = tiles };
    }

    private static object Tile(string label, int count, string color) => new
    {
        type = "Column",
        width = "stretch",
        items = new object[]
        {
            new
            {
                type = "TextBlock",
                size = "ExtraLarge",
                weight = "Bolder",
                horizontalAlignment = "Center",

                // A count of nothing is stated, not shouted: a green run showing a red 0 next to
                // "Failed" reads at a glance as a run that failed.
                color = count == 0 ? "Default" : color,
                isSubtle = count == 0,
                text = count.ToString(CultureInfo.InvariantCulture),
            },
            new
            {
                type = "TextBlock",
                spacing = "None",
                size = "Small",
                isSubtle = true,
                horizontalAlignment = "Center",
                text = label,
            },
        },
    };

    /// <summary>
    /// The pass rate, as a number and as a bar of two proportional columns. The number is what the
    /// card promises; the bar is a renderer's colour behind it, so a host that styles columns
    /// plainly loses decoration and no information.
    /// </summary>
    private static List<object>? Bar(PreceptRunSummary run)
    {
        var executed = run.Total - run.Skipped;
        if (executed <= 0)
        {
            return null;
        }

        var passed = Math.Clamp(run.Passed, 0, executed);
        var rest = executed - passed;

        var segments = new List<object>();
        if (passed > 0)
        {
            segments.Add(Segment(passed, "good"));
        }

        if (rest > 0)
        {
            segments.Add(Segment(rest, run.Failed > 0 ? "attention" : "warning"));
        }

        return
        [
            new
            {
                type = "ColumnSet",
                spacing = "Medium",
                separator = true,
                columns = new object[]
                {
                    new
                    {
                        type = "Column",
                        width = "stretch",
                        items = new object[]
                        {
                            new { type = "TextBlock", size = "Small", isSubtle = true, text = "Pass rate" },
                        },
                    },
                    new
                    {
                        type = "Column",
                        width = "auto",
                        items = new object[]
                        {
                            new
                            {
                                type = "TextBlock",
                                size = "Small",
                                weight = "Bolder",
                                text = $"{PassRate(run)} · {passed} of {executed} ran",
                            },
                        },
                    },
                },
            },
            new { type = "ColumnSet", spacing = "Small", columns = segments },
        ];
    }

    private static object Segment(int weight, string style) => new
    {
        type = "Column",
        width = weight.ToString(CultureInfo.InvariantCulture),
        style,

        // A column is as tall as what it holds, so an empty one is invisible however wide it is.
        items = new object[] { new { type = "TextBlock", spacing = "None", size = "Small", text = " " } },
    };

    private static List<object> Facts(PreceptRunSummary run, PreceptTeamsSettings settings)
    {
        var facts = new List<object> { new { title = "Environment", value = run.Environment } };

        foreach (var (title, value) in settings.Facts)
        {
            facts.Add(new { title, value });
        }

        return facts;
    }

    /// <summary>The build the run belongs to, taken from the agent rather than from configuration.</summary>
    private static List<object> PipelineFacts(TeamsPipelineBuild? build)
    {
        // Off a pipeline there is no build to describe, and the variant degrades to the summary it
        // is built on rather than showing a table of blanks.
        if (build is null)
        {
            return [];
        }

        var facts = new List<object>();
        Add("Pipeline", build.Name);
        Add("Build", build.Number);
        Add("Branch", build.Branch);
        Add("Commit", build.Commit);
        Add("Triggered by", build.RequestedFor);

        return facts.Count == 0
            ? []
            : [new { type = "FactSet", separator = true, facts }];

        void Add(string title, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                facts.Add(new { title, value = Escape(value) });
            }
        }
    }

    /// <summary>What failed, for a channel that wants the detail in the message itself.</summary>
    private static List<object> Failures(PreceptRunSummary run, PreceptTeamsSettings settings)
    {
        if (run.Failures.Count == 0)
        {
            return [];
        }

        var body = new List<object>
        {
            new { type = "TextBlock", separator = true, weight = "Bolder", wrap = true, text = "Failures" },
        };

        foreach (var failure in run.Failures.Take(Math.Max(0, settings.MaxFailuresListed)))
        {
            body.Add(new
            {
                type = "TextBlock",
                wrap = true,
                text = $"**{Escape(failure.DisplayName)}**\n\n{Escape(Shorten(failure.FailureMessage, settings.MaxFailureMessageLength))}",
            });
        }

        // Failed rather than Failures.Count on both sides: the summary's list is capped by the
        // pipeline as well as by this reporter, and a card claiming "3 failures" under a run that
        // had four hundred would be worse than saying nothing.
        var listed = Math.Min(run.Failures.Count, Math.Max(0, settings.MaxFailuresListed));
        if (run.Failed > listed)
        {
            body.Add(new
            {
                type = "TextBlock",
                wrap = true,
                isSubtle = true,
                text = $"…and {run.Failed - listed} more.",
            });
        }

        return body;
    }

    /// <summary>
    /// The button. A configured <see cref="PreceptTeamsSettings.RunUrl"/> wins; failing that, the
    /// agent's own build — which is the link somebody reading the card actually wants, and the one
    /// nobody should have to configure into a test project.
    /// </summary>
    private static object[] Actions(PreceptTeamsSettings settings, TeamsPipelineBuild? build)
    {
        var url = string.IsNullOrWhiteSpace(settings.RunUrl) ? build?.Url : settings.RunUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return [];
        }

        var title = settings.RunUrlTitle
                    ?? (string.IsNullOrWhiteSpace(settings.RunUrl) && build is not null
                        ? $"Open build {build.Label}"
                        : "Open the run");

        return [new { type = "Action.OpenUrl", title, url }];
    }

    private static object? Image(PreceptTeamsSettings settings, string size) =>
        string.IsNullOrWhiteSpace(settings.ImageUrl)
            ? null
            : new
            {
                type = "Image",
                url = settings.ImageUrl,
                size,
                altText = settings.ImageAltText ?? "Run image",
            };

    private static string Title(PreceptRunSummary run, PreceptTeamsSettings settings) =>
        settings.Title ?? run.AssemblyName;

    private static string Glyph(PreceptRunSummary run) => run.IsSuccess ? "✅" : "❌";

    private static string Verdict(PreceptRunSummary run) =>
        run.IsSuccess
            ? $"{run.Passed} of {run.Total} passed"
            : $"{run.Failed} of {run.Total} failed";

    /// <summary>
    /// Of the tests that ran: skipped ones are left out of both sides, so a suite that skips half
    /// its scenarios against an environment does not read as 50% broken.
    /// </summary>
    private static string PassRate(PreceptRunSummary run)
    {
        var executed = run.Total - run.Skipped;

        return executed <= 0
            ? "no tests ran"
            : $"{Math.Round(100.0 * Math.Clamp(run.Passed, 0, executed) / executed).ToString("0", CultureInfo.InvariantCulture)}%";
    }

    public static string Format(TimeSpan duration) => duration.TotalMinutes < 1
        ? $"{duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s"
        : $"{(int)duration.TotalMinutes} m {duration.Seconds} s";

    public static string Shorten(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, Math.Max(0, maxLength)), "…");
    }

    /// <summary>
    /// A TextBlock renders a subset of markdown, so a test name containing <c>*</c> or <c>_</c> —
    /// which an example row easily does — would otherwise turn half the card italic.
    /// </summary>
    public static string Escape(string value)
    {
        if (value.AsSpan().IndexOfAny("*_`[") < 0)
        {
            return value;
        }

        var escaped = new StringBuilder(value.Length + 8);
        foreach (var character in value)
        {
            if (character is '*' or '_' or '`' or '[')
            {
                escaped.Append('\\');
            }

            escaped.Append(character);
        }

        return escaped.ToString();
    }
}

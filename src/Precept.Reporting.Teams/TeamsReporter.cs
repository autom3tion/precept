using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Precept.Reporting.Teams;

/// <summary>
/// Posts one Adaptive Card per run to a Teams incoming webhook: the counts, the environment, and
/// the tests that failed.
/// </summary>
/// <remarks>
/// <para>
/// One HTTP call, at the end, built from the summary Precept already keeps — so the cost to a run
/// is a single request after the last test rather than anything per test. Nothing is sent on
/// <see cref="IPreceptReporter.OnTestFinishedAsync"/> at all: a channel does not want one message
/// per scenario, and a reporter that posted them would be the slow one in the pipeline.
/// </para>
/// <para>
/// The payload is the <c>attachments</c> envelope that a Teams <b>Workflows</b> webhook expects.
/// The older Office 365 connector's <c>MessageCard</c> format is not used: those connectors are
/// retired, and a workflow URL rejects the old shape.
/// </para>
/// </remarks>
public sealed class TeamsReporter : IPreceptReporter, IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly PreceptTeamsSettings _settings;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;

    /// <summary>Creates the reporter with a client of its own.</summary>
    public TeamsReporter(PreceptTeamsSettings settings)
        : this(settings, CreateClient(settings), ownsClient: true)
    {
    }

    /// <summary>Creates the reporter over a client you own — a proxy-aware one, or a fake in a test.</summary>
    public TeamsReporter(PreceptTeamsSettings settings, HttpClient client)
        : this(settings, client, ownsClient: false)
    {
    }

    private TeamsReporter(PreceptTeamsSettings settings, HttpClient client, bool ownsClient)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _ownsClient = ownsClient;
    }

    /// <inheritdoc />
    public string Name => "Teams";

    /// <inheritdoc />
    public bool IsEnabled => _settings.Enabled;

    /// <inheritdoc />
    public bool CiOnly => _settings.CiOnly;

    /// <inheritdoc />
    public Task OnRunStartingAsync(PreceptRunStarting run, CancellationToken cancellationToken)
    {
        // Checked at the start rather than at the end, so a missing webhook is reported while the
        // run is beginning instead of after everyone has stopped watching it.
        if (string.IsNullOrWhiteSpace(_settings.WebhookUrl))
        {
            throw new InvalidOperationException(
                "Teams reporting is enabled but 'Reporting:Teams:WebhookUrl' is not set. Set it in precept.json, " +
                "or from CI as PRECEPT_REPORTING__TEAMS__WEBHOOKURL.");
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task OnRunFinishedAsync(PreceptRunSummary run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        if (!ShouldPost(run))
        {
            return;
        }

        using var response = await _client
            .PostAsJsonAsync(_settings.WebhookUrl, BuildMessage(run, _settings), Json, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException(
                $"Teams rejected the summary card with {(int)response.StatusCode} {response.ReasonPhrase}. {Shorten(body, 500)}");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
    }

    /// <summary>
    /// The whole payload, exposed so a suite can see what its configuration produces without
    /// posting anything — and so the shape is testable without a Teams channel.
    /// </summary>
    public static object BuildMessage(PreceptRunSummary run, PreceptTeamsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(settings);

        return new
        {
            type = "message",
            attachments = new[]
            {
                new
                {
                    contentType = "application/vnd.microsoft.card.adaptive",
                    content = new
                    {
                        // No "$schema": it is optional, and an anonymous type cannot carry a
                        // property name starting with a dollar sign.
                        type = "AdaptiveCard",
                        version = "1.4",
                        body = BuildBody(run, settings),
                        actions = BuildActions(settings),
                    },
                },
            },
        };
    }

    private static List<object> BuildBody(PreceptRunSummary run, PreceptTeamsSettings settings)
    {
        var body = new List<object>
        {
            new
            {
                type = "TextBlock",
                size = "Large",
                weight = "Bolder",
                wrap = true,
                color = run.IsSuccess ? "Good" : "Attention",
                text = $"{(run.IsSuccess ? "✅" : "❌")} {settings.Title ?? run.AssemblyName} — {Verdict(run)}",
            },
            new
            {
                type = "FactSet",
                facts = BuildFacts(run, settings),
            },
        };

        if (run.Failures.Count == 0)
        {
            return body;
        }

        body.Add(new { type = "TextBlock", weight = "Bolder", wrap = true, text = "Failures" });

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

    private static List<object> BuildFacts(PreceptRunSummary run, PreceptTeamsSettings settings)
    {
        var facts = new List<object>
        {
            new { title = "Environment", value = run.Environment },
            new { title = "Result", value = $"{run.Passed} passed, {run.Failed} failed, {run.Skipped} skipped, {run.Inconclusive} inconclusive" },
            new { title = "Duration", value = Format(run.Duration) },
        };

        if (run.Flaky > 0)
        {
            facts.Add(new { title = "Flaky", value = $"{run.Flaky} passed only on a retry" });
        }

        foreach (var (title, value) in settings.Facts)
        {
            facts.Add(new { title, value });
        }

        return facts;
    }

    private static object[] BuildActions(PreceptTeamsSettings settings) =>
        string.IsNullOrWhiteSpace(settings.RunUrl)
            ? []
            : [new { type = "Action.OpenUrl", title = settings.RunUrlTitle, url = settings.RunUrl }];

    private bool ShouldPost(PreceptRunSummary run) => _settings.NotifyOn switch
    {
        PreceptTeamsNotifyOn.Failure => !run.IsSuccess,
        PreceptTeamsNotifyOn.FailureOrFlaky => !run.IsSuccess || run.Flaky > 0,
        _ => true,
    };

    private static string Verdict(PreceptRunSummary run) =>
        run.IsSuccess
            ? $"{run.Passed} of {run.Total} passed"
            : $"{run.Failed} of {run.Total} failed";

    private static HttpClient CreateClient(PreceptTeamsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(1, settings.TimeoutSeconds)),
        };
    }

    private static string Format(TimeSpan duration) => duration.TotalMinutes < 1
        ? $"{duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s"
        : $"{(int)duration.TotalMinutes} m {duration.Seconds} s";

    private static string Shorten(string? value, int maxLength)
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
    private static string Escape(string value)
    {
        if (value.AsSpan().IndexOfAny("*_`[") < 0)
        {
            return value;
        }

        var escaped = new System.Text.StringBuilder(value.Length + 8);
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

using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Precept.Reporting.Teams;

/// <summary>
/// Posts one Adaptive Card per run to a Teams incoming webhook: the verdict, the counts, the pass
/// rate, and a link to the build that produced them.
/// </summary>
/// <remarks>
/// <para>
/// What the card looks like is <see cref="PreceptTeamsSettings.Variant"/>'s to say, and
/// <see cref="TeamsCard"/> builds it. This class is the delivery — when to post, where to, and what
/// to do when Teams says no.
/// </para>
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
    private readonly PreceptRunLinks? _links;
    private readonly bool _ownsClient;

    /// <summary>Creates the reporter with a client of its own.</summary>
    /// <param name="settings">The reporter's settings.</param>
    /// <param name="links">
    /// Where the run's other reporters post what they opened, so the card can link the ReportPortal
    /// launch and the Azure DevOps test run. Optional.
    /// </param>
    public TeamsReporter(PreceptTeamsSettings settings, PreceptRunLinks? links = null)
        : this(settings, CreateClient(settings), ownsClient: true, links)
    {
    }

    /// <summary>Creates the reporter over a client you own — a proxy-aware one, or a fake in a test.</summary>
    /// <param name="settings">The reporter's settings.</param>
    /// <param name="client">The client the post goes out on.</param>
    /// <param name="links">Where the run's other reporters post what they opened.</param>
    public TeamsReporter(PreceptTeamsSettings settings, HttpClient client, PreceptRunLinks? links = null)
        : this(settings, client, ownsClient: false, links)
    {
    }

    private TeamsReporter(PreceptTeamsSettings settings, HttpClient client, bool ownsClient, PreceptRunLinks? links)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _ownsClient = ownsClient;
        _links = links;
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

        var message = BuildMessage(run, _settings, variable: null, _links?.All());

        using var response = await _client
            .PostAsJsonAsync(_settings.WebhookUrl, message, Json, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException(
                $"Teams rejected the summary card with {(int)response.StatusCode} {response.ReasonPhrase}. {TeamsCard.Shorten(body, 500)}");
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
    /// <param name="run">The finished run.</param>
    /// <param name="settings">The reporter's settings, which decide the layout.</param>
    /// <param name="variable">
    /// Where the pipeline variables behind <see cref="PreceptTeamsCardVariant.Pipeline"/> and the
    /// build link are read from. Defaults to the environment.
    /// </param>
    /// <param name="links">
    /// The other destinations this run reported to, each of which becomes a button. Defaults to
    /// none.
    /// </param>
    public static object BuildMessage(
        PreceptRunSummary run,
        PreceptTeamsSettings settings,
        Func<string, string?>? variable = null,
        IReadOnlyList<PreceptRunLink>? links = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(settings);

        return TeamsCard.Message(run, settings, variable ?? System.Environment.GetEnvironmentVariable, links ?? []);
    }

    private bool ShouldPost(PreceptRunSummary run) => _settings.NotifyOn switch
    {
        PreceptTeamsNotifyOn.Failure => !run.IsSuccess,
        PreceptTeamsNotifyOn.FailureOrFlaky => !run.IsSuccess || run.Flaky > 0,
        _ => true,
    };

    private static HttpClient CreateClient(PreceptTeamsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(1, settings.TimeoutSeconds)),
        };
    }
}

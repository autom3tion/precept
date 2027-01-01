namespace Precept.Tests;

/// <summary>
/// Covers what the shipped reporters put on the wire. Nothing here talks to a real service: the
/// point is the shape of the calls and the order they go out in, which is the part that a live
/// endpoint would only tell you about by rejecting it in CI.
/// </summary>
[TestSuite("Reporter integrations")]
[TestCategory("unit")]
public class ReporterIntegrationTests
{
    private static readonly DateTimeOffset Start = new(2026, 3, 4, 9, 0, 0, TimeSpan.Zero);

    [Test("ReportPortal opens a launch, a suite for the class and a step for the test")]
    public async Task ReportPortalBuildsTheHierarchy()
    {
        var http = new FakeHttp();
        var reporter = new ReportPortalReporter(ReportPortalSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(Report("a", PreceptOutcome.Passed), CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 1), CancellationToken.None);

        Check.Equal(
            "POST /api/v1/acme/launch,POST /api/v1/acme/item,POST /api/v1/acme/item/id-2,PUT /api/v1/acme/item/id-3,PUT /api/v1/acme/item/id-2,PUT /api/v1/acme/launch/id-1/finish",
            http.Trace,
            "the launch, the suite, the step, and everything closed from the inside out");
    }

    [Test("Two tests in one class share the suite")]
    public async Task ReportPortalReusesTheSuite()
    {
        var http = new FakeHttp();
        var reporter = new ReportPortalReporter(ReportPortalSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(Report("a", PreceptOutcome.Passed), CancellationToken.None);
        await reporter.OnTestFinishedAsync(Report("b", PreceptOutcome.Passed), CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 2), CancellationToken.None);

        Check.Equal(
            1,
            http.Calls.Count(c => c is { Method: "POST", Path: "/api/v1/acme/item" }),
            "the class is one suite however many scenarios it holds");
    }

    [Test("The suite is named by the feature title, not by the generated class")]
    public async Task ReportPortalNamesTheSuiteByItsTitle()
    {
        var http = new FakeHttp();
        var reporter = new ReportPortalReporter(ReportPortalSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(Report("a", PreceptOutcome.Passed), CancellationToken.None);

        var suite = http.Calls.First(c => c is { Method: "POST", Path: "/api/v1/acme/item" });
        Check.Contains("\"name\":\"Checkout\"", suite.Body, "the feature title is what the dashboard shows");
        Check.False(suite.Body.Contains("CheckoutFeature", StringComparison.Ordinal), "not the class Reqnroll named after it");
        Check.Contains("I want to pay", suite.Body, "and the feature narrative is the suite's description");
    }

    [Test("A suite with no narrative sends no description at all")]
    public async Task ReportPortalOmitsAnAbsentNarrative()
    {
        var http = new FakeHttp();
        var reporter = new ReportPortalReporter(ReportPortalSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("a", PreceptOutcome.Passed) with { SuiteDescription = null },
            CancellationToken.None);

        var suite = http.Calls.First(c => c is { Method: "POST", Path: "/api/v1/acme/item" });
        Check.False(suite.Body.Contains("description", StringComparison.Ordinal), "an empty description is not sent as one");
    }

    [Test("Two features sharing a title stay two suites")]
    public async Task ReportPortalKeepsSuitesApartByClass()
    {
        var http = new FakeHttp();
        var reporter = new ReportPortalReporter(ReportPortalSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(Report("a", PreceptOutcome.Passed), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("b", PreceptOutcome.Passed) with { ClassName = "Acme.Tests.Mobile.CheckoutFeature" },
            CancellationToken.None);

        Check.Equal(
            2,
            http.Calls.Count(c => c is { Method: "POST", Path: "/api/v1/acme/item" }),
            "the class is the identity, the title only the label");
    }

    [Test("The suite opens when its first test starts, not when the first one finishes")]
    public async Task ReportPortalOpensTheSuiteWhenItsFirstTestStarts()
    {
        var http = new FakeHttp();
        var reporter = new ReportPortalReporter(ReportPortalSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestStartingAsync(Starting("a", Start.AddSeconds(1)), CancellationToken.None);
        await reporter.OnTestStartingAsync(Starting("b", Start.AddSeconds(2)), CancellationToken.None);
        await reporter.OnTestFinishedAsync(Report("b", PreceptOutcome.Passed), CancellationToken.None);

        var suite = http.Calls.Single(c => c is { Method: "POST", Path: "/api/v1/acme/item" });
        Check.Contains("\"startTime\":\"2026-03-04T09:00:01.000Z\"", suite.Body, "the first test to start is when the suite began");
        Check.Contains("\"name\":\"Checkout\"", suite.Body, "and it is still the feature's suite");
    }

    [Test("A test that started before its suite is still filed inside it")]
    public async Task ReportPortalKeepsEveryTestInsideItsSuite()
    {
        var http = new FakeHttp();
        var reporter = new ReportPortalReporter(ReportPortalSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);

        // Two tests of one class in flight at once: the events can reach the reporter in an order
        // their timestamps do not agree with, and ReportPortal answers a child that begins before its
        // parent with 406 error 40025 rather than filing it.
        await reporter.OnTestStartingAsync(Starting("b", Start.AddSeconds(5)), CancellationToken.None);
        await reporter.OnTestFinishedAsync(Report("a", PreceptOutcome.Passed), CancellationToken.None);

        var item = http.Calls.Single(c => c is { Method: "POST", Path: "/api/v1/acme/item/id-2" });
        Check.Contains("\"startTime\":\"2026-03-04T09:00:05.000Z\"", item.Body, "the start is pulled up to the suite's");

        var finish = http.Calls.Single(c => c is { Method: "PUT", Path: "/api/v1/acme/item/id-3" });
        Check.Contains("\"endTime\":\"2026-03-04T09:00:05.000Z\"", finish.Body, "and the end never precedes the start");
    }

    [Test("A suite is closed no earlier than it opened")]
    public async Task ReportPortalClosesASuiteAfterItOpened()
    {
        var http = new FakeHttp();
        var reporter = new ReportPortalReporter(ReportPortalSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestStartingAsync(Starting("a", Start.AddSeconds(1)), CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(), CancellationToken.None);

        // A suite whose tests never reported a verdict — the run was cancelled between the two
        // events — still has to close after its own start rather than at the epoch.
        var finish = http.Calls.Single(c => c is { Method: "PUT", Path: "/api/v1/acme/item/id-2" });
        Check.Contains("\"endTime\":\"2026-03-04T09:00:01.000Z\"", finish.Body, "the suite closes when it opened");
    }

    [Test("A skipped test is closed as one nobody has to triage")]
    public async Task ReportPortalMarksSkipsAsNotAnIssue()
    {
        var http = new FakeHttp();
        var reporter = new ReportPortalReporter(ReportPortalSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(Report("a", PreceptOutcome.Skipped), CancellationToken.None);

        var finish = http.Calls.Last(c => c.Method == "PUT");
        Check.Contains("\"status\":\"SKIPPED\"", finish.Body, "the verdict reaches ReportPortal");
        Check.Contains("NOT_ISSUE", finish.Body, "and it does not land in the To Investigate queue");
    }

    [Test("A failure and the lines the test logged go up as log entries")]
    public async Task ReportPortalSendsLogs()
    {
        var http = new FakeHttp();
        var reporter = new ReportPortalReporter(ReportPortalSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("a", PreceptOutcome.Failed) with { Messages = ["opened the basket"] },
            CancellationToken.None);

        var log = http.Calls.Single(c => c.Path == "/api/v1/acme/log");
        Check.Contains("opened the basket", log.Body, "what the test logged is kept");
        Check.Contains("\"level\":\"ERROR\"", log.Body, "and the failure is an error, not a note");
    }

    [Test("Each logged line is stamped later than the one before it, so ReportPortal shows them in order")]
    public async Task ReportPortalKeepsTheLoggedLinesInOrder()
    {
        var http = new FakeHttp();
        var reporter = new ReportPortalReporter(ReportPortalSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("a", PreceptOutcome.Failed) with { Messages = ["Given a basket", "When it is paid", "Then it is empty"] },
            CancellationToken.None);

        var log = http.Calls.Single(c => c.Path == "/api/v1/acme/log");

        // ReportPortal sorts a test's log by time and keeps no order of its own among equal stamps:
        // a retried scenario's two hundred lines, all stamped with the test's start, came back with
        // the second attempt's steps shuffled in among the first's.
        Check.Contains("\"time\":\"2026-03-04T09:00:00.000Z\",\"level\":\"INFO\",\"message\":\"Given a basket\"", log.Body, "the first line is stamped with the start");
        Check.Contains("\"time\":\"2026-03-04T09:00:00.001Z\",\"level\":\"INFO\",\"message\":\"When it is paid\"", log.Body, "the next a millisecond later");
        Check.Contains("\"time\":\"2026-03-04T09:00:00.002Z\",\"level\":\"INFO\",\"message\":\"Then it is empty\"", log.Body, "and so on");
        Check.Contains("\"time\":\"2026-03-04T09:00:03.000Z\",\"level\":\"ERROR\"", log.Body, "while the failure keeps the end, after every line");
    }

    [Test("Logs go up as the batch multipart the endpoint accepts, not as a JSON array")]
    public async Task ReportPortalSendsLogsAsABatch()
    {
        var http = new FakeHttp();
        var reporter = new ReportPortalReporter(ReportPortalSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("a", PreceptOutcome.Passed) with { Messages = ["opened the basket"] },
            CancellationToken.None);

        var log = http.Calls.Single(c => c.Path == "/api/v1/acme/log");

        // POST …/log as plain JSON is the single-entry endpoint and answers an array with 400, which
        // took the item's finish call down with it and left the launch to be interrupted.
        Check.Contains("multipart/form-data", log.ContentType, "the batch endpoint is the multipart one");
        Check.Contains("name=json_request_part", log.Body, "with the entries in the part the server names");
    }

    [Test("A log ReportPortal refuses still leaves the test with its verdict")]
    public async Task ReportPortalFinishesTheItemWhenLoggingFails()
    {
        var http = new FakeHttp { Reject = call => call.Path.EndsWith("/log", StringComparison.Ordinal) };
        var reporter = new ReportPortalReporter(ReportPortalSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);

        await Check.ThrowsAsync<InvalidOperationException>(
            () => reporter.OnTestFinishedAsync(
                Report("a", PreceptOutcome.Passed) with { Messages = ["opened the basket"] },
                CancellationToken.None),
            "the run is still told the log was lost");

        var finish = http.Calls.Single(c => c is { Method: "PUT", Path: "/api/v1/acme/item/id-3" });
        Check.Contains("\"status\":\"PASSED\"", finish.Body, "an item left in progress is what interrupts the launch");
    }

    [Test("A suite that will not close still lets the launch finish")]
    public async Task ReportPortalFinishesTheLaunchWhenASuiteFails()
    {
        var http = new FakeHttp { Reject = call => call is { Method: "PUT", Path: "/api/v1/acme/item/id-2" } };
        var reporter = new ReportPortalReporter(ReportPortalSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(Report("a", PreceptOutcome.Passed), CancellationToken.None);

        await Check.ThrowsAsync<InvalidOperationException>(
            () => reporter.OnRunFinishedAsync(Summary(passed: 1), CancellationToken.None),
            "the run hears about the suite that would not close");

        Check.Equal(
            1,
            http.Calls.Count(c => c.Path == "/api/v1/acme/launch/id-1/finish"),
            "a launch left open is one ReportPortal's own job marks interrupted later");
    }

    [Test("A retried test is one item, and not one ReportPortal leaves out of its statistics")]
    public async Task ReportPortalDoesNotReportATestAsARetry()
    {
        var http = new FakeHttp();
        var reporter = new ReportPortalReporter(ReportPortalSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(Report("a", PreceptOutcome.Passed) with { Attempts = 3 }, CancellationToken.None);

        var item = http.Calls.Single(c => c is { Method: "POST", Path: "/api/v1/acme/item/id-2" });
        Check.False(item.Body.Contains("\"retry\"", StringComparison.Ordinal), "no item is nested under one that was never sent");
        Check.Contains("3 attempts", item.Body, "the retries are described instead");
    }

    [Test("A launch from an Azure DevOps agent links back to the build")]
    public void ReportPortalLinksTheLaunchToItsBuild()
    {
        var description = ReportPortalReporter.LaunchDescription(
            RunStarting(),
            ReportPortalSettings(),
            Pipeline(new()
            {
                ["BUILD_BUILDID"] = "4821",
                ["BUILD_BUILDNUMBER"] = "20260304.2",
                ["SYSTEM_TEAMFOUNDATIONCOLLECTIONURI"] = "https://dev.azure.com/acme/",
                ["SYSTEM_TEAMPROJECT"] = "Web",
            }));

        Check.Contains("Precept run against 'staging'.", description, "the description it would have had is still there");
        Check.Contains(
            "[Azure DevOps build 20260304.2](https://dev.azure.com/acme/Web/_build/results?buildId=4821&view=results)",
            description,
            "and a Markdown link to the build, by the number the pipeline shows");
    }

    [Test("A build with nothing to address it is named rather than linked")]
    public void ReportPortalNamesABuildItCannotAddress()
    {
        var description = ReportPortalReporter.LaunchDescription(
            RunStarting(),
            ReportPortalSettings(),
            Pipeline(new() { ["BUILD_BUILDID"] = "4821" }));

        Check.Contains("Azure DevOps build 4821.", description, "the id alone is what somebody searches with");
        Check.False(description.Contains('[', StringComparison.Ordinal), "a link nobody could follow is not offered");
    }

    [Test("A run outside a pipeline keeps the description it was given")]
    public void ReportPortalDescribesALocalRunAsItself()
    {
        var settings = ReportPortalSettings();
        settings.Description = "Nightly regression";

        Check.Equal(
            "Nightly regression",
            ReportPortalReporter.LaunchDescription(RunStarting(), settings, Pipeline([])),
            "no build, nothing appended");

        Check.Equal(
            "Precept run against 'staging'.",
            ReportPortalReporter.LaunchDescription(RunStarting(), ReportPortalSettings(), Pipeline([])),
            "and an unconfigured one falls back to the environment it ran against");
    }

    [Test("ReportPortal reporting enabled without a project says so on the way in")]
    public async Task ReportPortalNeedsItsConfiguration()
    {
        var settings = ReportPortalSettings();
        settings.Project = null;

        var reporter = new ReportPortalReporter(settings, new FakeHttp().Client);

        var failure = await Check.ThrowsAsync<InvalidOperationException>(
            () => reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None),
            "an unconfigured reporter refuses to start");

        Check.Contains("Reporting:ReportPortal:Project", failure.Message, "the message names the key to set");
    }

    [Test("ReportPortal posts its launch where the run's other reporters can link it")]
    public async Task ReportPortalPublishesItsLaunch()
    {
        var links = new PreceptRunLinks();
        var http = new FakeHttp
        {
            Respond = call => call.Path.Contains("/launch/uuid/", StringComparison.Ordinal) ? """{"id":4711}""" : null,
        };

        await new ReportPortalReporter(ReportPortalSettings(), http.Client, links)
            .OnRunStartingAsync(RunStarting(), CancellationToken.None);

        Check.Equal(
            "https://rp.example.com/ui/#acme/launches/all/4711",
            links.All().Single().Url,
            "the dashboard page, addressed by the id only the server can give");
    }

    [Test("A deployment that will not name the launch costs a button, not the run")]
    public async Task ReportPortalSurvivesAnUnreadableLaunchId()
    {
        var links = new PreceptRunLinks();
        var http = new FakeHttp { Reject = call => call.Path.Contains("/launch/uuid/", StringComparison.Ordinal) };

        var reporter = new ReportPortalReporter(ReportPortalSettings(), http.Client, links);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);

        Check.Equal(0, links.All().Count, "nothing is posted");
        Check.Equal(
            1,
            http.Calls.Count(c => c is { Method: "POST", Path: "/api/v1/acme/launch" }),
            "and the launch itself opened as it always does");
    }

    [Test("The launch is looked up only when somebody is there to link it")]
    public async Task ReportPortalAsksForNothingItCannotUse()
    {
        var http = new FakeHttp();

        await new ReportPortalReporter(ReportPortalSettings(), http.Client)
            .OnRunStartingAsync(RunStarting(), CancellationToken.None);

        Check.Equal("POST /api/v1/acme/launch", http.Trace, "a run with no other reporter costs one call, as before");
    }

    [Test("Azure DevOps posts its test run where the run's other reporters can link it")]
    public async Task AzureDevOpsPublishesItsTestRun()
    {
        var links = new PreceptRunLinks();

        await new AzureDevOpsReporter(AzureDevOpsSettings(), new FakeHttp().Client, links)
            .OnRunStartingAsync(RunStarting(), CancellationToken.None);

        var link = links.All().Single();

        Check.Equal("Azure DevOps", link.Name, "under the name the card puts on the button");
        Check.Contains("_TestManagement/Runs", link.Url, "at the address Azure DevOps gave the run");
    }

    [Test("Every shipped reporter is CI-only until it is told otherwise")]
    public void ShippedReportersAreCiOnly()
    {
        // The default that keeps a developer's machine out of a shared dashboard, and keeps it from
        // being asked for credentials it was never given. Asserted on the reporters rather than on
        // the settings classes because it is the reporter the pipeline reads it from.
        Check.True(new ReportPortalReporter(new PreceptReportPortalSettings()).CiOnly, "ReportPortal");
        Check.True(new TeamsReporter(new PreceptTeamsSettings()).CiOnly, "Teams");
        Check.True(new AzureDevOpsReporter(new PreceptAzureDevOpsSettings()).CiOnly, "Azure DevOps");

        Check.False(
            new ReportPortalReporter(new PreceptReportPortalSettings { CiOnly = false }).CiOnly,
            "and the setting is what the reporter answers with, so an overlay can bring it home");
    }

    [Test("Teams posts one card carrying the counts")]
    public async Task TeamsPostsASummaryCard()
    {
        var http = new FakeHttp();
        var settings = new PreceptTeamsSettings { WebhookUrl = "https://teams.example.com/hook" };
        var reporter = new TeamsReporter(settings, http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 4, failed: 1), CancellationToken.None);

        var call = http.Calls.Single();
        Check.Equal("https://teams.example.com/hook", call.Url, "it goes to the configured webhook");
        Check.Contains("AdaptiveCard", call.Body, "as the card shape a Workflows webhook accepts");
        Check.Contains("1 of 5 failed", call.Body, "with the verdict on it");
        Check.Contains("Pass rate", call.Body, "and the rate the counts work out to");
    }

    [Test("The default card counts, and leaves diagnosing to the build it links to")]
    public void TeamsSummaryCarriesNoFailureMessages()
    {
        var summary = Summary(passed: 4, failed: 1, skipped: 5, flaky: 2) with
        {
            Failures = [Report("a", PreceptOutcome.Failed)],
        };

        var card = JsonSerializer.Serialize(
            TeamsReporter.BuildMessage(summary, new PreceptTeamsSettings(), NoPipeline));

        Check.Contains("\"Passed\"", card, "the counts are tiles");
        Check.Contains("\"Flaky\"", card, "including the retried ones, because the run had some");
        Check.Contains("80%", card, "the pass rate leaves the skipped tests out of both sides");
        Check.False(
            card.Contains("Expected 3, got 4.", StringComparison.Ordinal),
            "and no failure message reaches the channel");
    }

    [Test("A fact named by an environment variable is not shouted on the card")]
    public void TeamsSentenceCasesAnUppercaseFact()
    {
        // The binder copies the last segment of PRECEPT_REPORTING__TEAMS__FACTS__BUILD as the key,
        // which is how the shipped pipeline template feeds these rows.
        var settings = new PreceptTeamsSettings
        {
            Facts = { ["BUILD"] = "20260814.3", ["TRIGGERED_BY"] = "Ada", ["QA Owner"] = "Checkout squad" },
        };

        var card = JsonSerializer.Serialize(TeamsReporter.BuildMessage(Summary(passed: 4), settings, NoPipeline));

        Check.Contains("\"title\":\"Build\"", card, "an all-caps key reads as a label");
        Check.Contains("\"title\":\"Triggered by\"", card, "an underscore is the variable's way of writing a space");
        Check.Contains("\"title\":\"QA Owner\"", card, "a key written in mixed case is left as written");
    }

    [Test("A fact's value is escaped like every other value on the card")]
    public void TeamsEscapesFactValues()
    {
        var settings = new PreceptTeamsSettings { Facts = { ["Branch"] = "feature/under_score" } };

        var card = JsonSerializer.Serialize(TeamsReporter.BuildMessage(Summary(passed: 4), settings, NoPipeline));

        Check.Contains("feature/under\\\\_score", card, "an underscore would otherwise start italics");
    }

    [Test("A state nobody hit is left off the card rather than shown as a nought")]
    public void TeamsOmitsEmptyStates()
    {
        var card = JsonSerializer.Serialize(
            TeamsReporter.BuildMessage(Summary(passed: 4), new PreceptTeamsSettings(), NoPipeline));

        Check.Contains("\"Skipped\"", card, "the three states a run always has an answer for stay");
        Check.False(card.Contains("\"Flaky\"", StringComparison.Ordinal), "flaky does not");
        Check.False(card.Contains("\"Inconclusive\"", StringComparison.Ordinal), "nor inconclusive");
    }

    [Test("The compact variant is one line")]
    public void TeamsCompactIsOneBlock()
    {
        var settings = new PreceptTeamsSettings { Variant = PreceptTeamsCardVariant.Compact };

        var card = JsonSerializer.Deserialize<JsonElement>(
            JsonSerializer.Serialize(TeamsReporter.BuildMessage(Summary(passed: 4, failed: 1), settings, NoPipeline)));

        var body = card.GetProperty("attachments")[0].GetProperty("content").GetProperty("body");
        Check.Equal(1, body.GetArrayLength(), "one TextBlock and nothing else");
        Check.Contains("1 of 5 failed", body[0].GetProperty("text").GetString()!, "with the verdict in it");
    }

    [Test("The pipeline variant names the build the agent is running")]
    public void TeamsPipelineVariantDescribesTheBuild()
    {
        var settings = new PreceptTeamsSettings { Variant = PreceptTeamsCardVariant.Pipeline };

        var card = JsonSerializer.Serialize(
            TeamsReporter.BuildMessage(Summary(passed: 4), settings, AzurePipeline()));

        Check.Contains("web-nightly", card, "the pipeline");
        Check.Contains("20260304.3", card, "the build as it is named on screen, not its id");
        Check.Contains("9f3c1ad7", card, "the commit, shortened to what people quote");
        Check.Contains("\"Branch\"", card, "and the branch it was queued for");
    }

    [Test("Off an agent the pipeline variant is the summary, not a table of blanks")]
    public void TeamsPipelineVariantDegradesLocally()
    {
        var settings = new PreceptTeamsSettings { Variant = PreceptTeamsCardVariant.Pipeline };

        var card = JsonSerializer.Serialize(
            TeamsReporter.BuildMessage(Summary(passed: 4), settings, NoPipeline));

        Check.False(card.Contains("\"Branch\"", StringComparison.Ordinal), "nothing is claimed about a build");
        Check.Contains("Pass rate", card, "and the summary it is built on is still there");
    }

    [Test("A card with no configured link points at the build that produced it")]
    public void TeamsLinksTheDetectedBuild()
    {
        var card = JsonSerializer.Serialize(
            TeamsReporter.BuildMessage(Summary(passed: 4), new PreceptTeamsSettings(), AzurePipeline()));

        Check.Contains(
            "https://dev.azure.com/acme/Web/_build/results?buildId=4821",
            card,
            "built from the variables the agent set, so a test project configures nothing");
        Check.Contains("Open build 20260304.3", card, "and the button says which build it is");
    }

    [Test("A configured link wins over the detected one")]
    public void TeamsPrefersTheConfiguredLink()
    {
        var settings = new PreceptTeamsSettings { RunUrl = "https://dashboards.example.com/nightly" };

        var card = JsonSerializer.Serialize(
            TeamsReporter.BuildMessage(Summary(passed: 4), settings, AzurePipeline()));

        Check.Contains("https://dashboards.example.com/nightly", card, "the configured URL is the one on the button");
        Check.False(card.Contains("_build/results", StringComparison.Ordinal), "the detected build is not added beside it");
    }

    [Test("A self-hosted agent that cannot be addressed still says what it built")]
    public void TeamsSurvivesAnUnaddressableAgent()
    {
        var settings = new PreceptTeamsSettings { Variant = PreceptTeamsCardVariant.Pipeline };

        var card = JsonSerializer.Serialize(
            TeamsReporter.BuildMessage(Summary(passed: 4), settings, AzurePipeline(addressable: false)));

        Check.Contains("20260304.3", card, "the build number is on the card");
        Check.False(card.Contains("Action.OpenUrl", StringComparison.Ordinal), "with no button, because there is nowhere to go");
    }

    [Test("An image is placed where it was asked for, and only when there is one")]
    public void TeamsPlacesTheImage()
    {
        var settings = new PreceptTeamsSettings
        {
            ImageUrl = "https://dev.azure.com/acme/Web/_apis/build/status/nightly",
            ImagePlacement = PreceptTeamsImagePlacement.Banner,
        };

        var card = JsonSerializer.Serialize(TeamsReporter.BuildMessage(Summary(passed: 4), settings, NoPipeline));
        Check.Contains("\"size\":\"Stretch\"", card, "a banner is full width");

        settings.ImagePlacement = PreceptTeamsImagePlacement.None;
        Check.False(
            JsonSerializer.Serialize(TeamsReporter.BuildMessage(Summary(passed: 4), settings, NoPipeline))
                .Contains("\"Image\"", StringComparison.Ordinal),
            "and an overlay can drop it without losing the URL");
    }

    [Test("A green run says nothing when the channel only wants failures")]
    public async Task TeamsStaysQuietWhenAskedTo()
    {
        var http = new FakeHttp();
        var settings = new PreceptTeamsSettings
        {
            WebhookUrl = "https://teams.example.com/hook",
            NotifyOn = PreceptTeamsNotifyOn.Failure,
        };

        await new TeamsReporter(settings, http.Client).OnRunFinishedAsync(Summary(passed: 4), CancellationToken.None);

        Check.Equal(0, http.Calls.Count, "nothing is posted");
    }

    [Test("The detailed card says how many failures it is not showing")]
    public void TeamsAdmitsWhatItLeftOut()
    {
        var settings = new PreceptTeamsSettings
        {
            Variant = PreceptTeamsCardVariant.Detailed,
            MaxFailuresListed = 1,
        };

        var summary = Summary(failed: 9) with
        {
            Failures = [Report("a", PreceptOutcome.Failed), Report("b", PreceptOutcome.Failed)],
        };

        var card = JsonSerializer.Serialize(TeamsReporter.BuildMessage(summary, settings, NoPipeline));

        Check.Contains("Expected 3, got 4.", card, "the variant that lists failures lists them");
        Check.Contains("and 8 more", card, "the count comes from the run, not from the shortened list");
    }

    [Test("The card links wherever else this run was reported")]
    public void TeamsLinksTheOtherReports()
    {
        var links = new PreceptRunLinks();
        links.Add("ReportPortal", "https://rp.example.com/ui/#acme/launches/all/4711");

        var card = JsonSerializer.Serialize(
            TeamsReporter.BuildMessage(Summary(passed: 4), new PreceptTeamsSettings(), AzurePipeline(), links.All()));

        Check.Contains("Open build 20260304.3", card, "the build comes first");
        Check.Contains("Open ReportPortal", card, "then the launch that reporter opened");
        Check.Contains("launches/all/4711", card, "at the address it posted");
    }

    [Test("Two buttons into Azure DevOps are one button")]
    public void TeamsDropsTheBuildForTheTestRunBesideIt()
    {
        var links = new PreceptRunLinks();
        links.Add("Azure DevOps", "https://dev.azure.com/acme/Web/_TestManagement/Runs?runId=7");
        links.Add("ReportPortal", "https://rp.example.com/ui/#acme/launches/all/4711");

        var card = JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(
            TeamsReporter.BuildMessage(Summary(passed: 4), new PreceptTeamsSettings(), AzurePipeline(), links.All())));

        var actions = card.GetProperty("attachments")[0].GetProperty("content").GetProperty("actions");

        Check.Equal(2, actions.GetArrayLength(), "the detected build gives way to the test run in the same service");
        Check.Equal("Open Azure DevOps", actions[0].GetProperty("title").GetString()!, "which is the half that holds the results");
        Check.Equal("Open ReportPortal", actions[1].GetProperty("title").GetString()!, "and the other service keeps its own button");
    }

    [Test("A link somebody configured by hand is never the one dropped")]
    public void TeamsKeepsAConfiguredLinkBesideTheTestRun()
    {
        var links = new PreceptRunLinks();
        links.Add("Azure DevOps", "https://dev.azure.com/acme/Web/_TestManagement/Runs?runId=7");

        var settings = new PreceptTeamsSettings { RunUrl = "https://dev.azure.com/acme/Web/_build/results?buildId=4821" };

        var card = JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(
            TeamsReporter.BuildMessage(Summary(passed: 4), settings, AzurePipeline(), links.All())));

        Check.Equal(
            2,
            card.GetProperty("attachments")[0].GetProperty("content").GetProperty("actions").GetArrayLength(),
            "a URL that was asked for stays, however close to the other it leads");
    }

    [Test("A channel that only wants the build says so once")]
    public void TeamsCanRefuseTheOtherReports()
    {
        var links = new PreceptRunLinks();
        links.Add("ReportPortal", "https://rp.example.com/ui/#acme/launches/all/4711");

        var settings = new PreceptTeamsSettings { LinkToOtherReports = false };

        var card = JsonSerializer.Serialize(
            TeamsReporter.BuildMessage(Summary(passed: 4), settings, AzurePipeline(), links.All()));

        Check.Contains("Open build 20260304.3", card, "the build is still there");
        Check.False(card.Contains("ReportPortal", StringComparison.Ordinal), "the launch is not");
    }

    [Test("A run link posted twice replaces the first rather than adding a second button")]
    public void RunLinksAreNamed()
    {
        var links = new PreceptRunLinks();
        links.Add("ReportPortal", "https://rp.example.com/first");
        links.Add("reportportal", "https://rp.example.com/second");
        links.Add("Nothing", null);
        links.Add("Nothing", "   ");

        var link = links.All().Single();

        Check.Equal("https://rp.example.com/second", link.Url, "the later address wins");
        Check.Equal("ReportPortal", link.Name, "under the name it was first posted with");
    }

    [Test("Teams reporting enabled without a webhook says so on the way in")]
    public async Task TeamsNeedsAWebhook()
    {
        var reporter = new TeamsReporter(new PreceptTeamsSettings(), new FakeHttp().Client);

        var failure = await Check.ThrowsAsync<InvalidOperationException>(
            () => reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None),
            "an unconfigured reporter refuses to start");

        Check.Contains("Reporting:Teams:WebhookUrl", failure.Message, "the message names the key to set");
    }

    [Test("Azure DevOps files a result against the Test Case a scenario is tagged with")]
    public async Task AzureDevOpsLinksResultsToTestCases()
    {
        var http = new FakeHttp();
        var reporter = new AzureDevOpsReporter(AzureDevOpsSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("a", PreceptOutcome.Failed) with { Categories = ["smoke", "tc:41207"] },
            CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(failed: 1), CancellationToken.None);

        var results = http.Calls.Single(c => c.Path.EndsWith("/results", StringComparison.Ordinal));
        Check.Contains("\"testCase\":{\"id\":\"41207\"}", results.Body, "the work item is on the result");
        Check.Contains("\"outcome\":\"Failed\"", results.Body, "with the verdict Azure DevOps records");
    }

    [Test("A scenario covering two test cases is reported against both")]
    public async Task AzureDevOpsReportsEveryCoveredTestCase()
    {
        var http = new FakeHttp();
        var reporter = new AzureDevOpsReporter(AzureDevOpsSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("a", PreceptOutcome.Passed) with { Categories = ["tc:1", "tc:2"] },
            CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 1), CancellationToken.None);

        var results = http.Calls.Single(c => c.Path.EndsWith("/results", StringComparison.Ordinal));
        Check.Contains("\"id\":\"1\"", results.Body, "the first test case is covered");
        Check.Contains("\"id\":\"2\"", results.Body, "and so is the second");
    }

    [Test("Results that cannot be sent still let the Azure DevOps run finish")]
    public async Task AzureDevOpsFinishesTheRunWhenResultsFail()
    {
        var http = new FakeHttp { Reject = call => call.Path.EndsWith("/results", StringComparison.Ordinal) };
        var reporter = new AzureDevOpsReporter(AzureDevOpsSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(Report("a", PreceptOutcome.Passed), CancellationToken.None);

        await Check.ThrowsAsync<Exception>(
            () => reporter.OnRunFinishedAsync(Summary(passed: 1), CancellationToken.None),
            "the run hears about the results that were lost");

        Check.True(
            http.Calls.Any(c => c.Method == "PATCH" && c.Body.Contains("\"state\":\"Completed\"", StringComparison.Ordinal)),
            $"a run left open reads as in progress forever: {http.Trace}");
    }

    [Test("Results are sent in batches rather than one call per test")]
    public async Task AzureDevOpsBatchesResults()
    {
        var http = new FakeHttp();
        var settings = AzureDevOpsSettings();
        settings.BatchSize = 2;

        var reporter = new AzureDevOpsReporter(settings, http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        for (var i = 0; i < 5; i++)
        {
            await reporter.OnTestFinishedAsync(Report($"test-{i}", PreceptOutcome.Passed), CancellationToken.None);
        }

        await reporter.OnRunFinishedAsync(Summary(passed: 5), CancellationToken.None);

        // Two full batches while the run was going, and the remaining one flushed at the end.
        Check.Equal(
            3,
            http.Calls.Count(c => c.Path.EndsWith("/results", StringComparison.Ordinal)),
            "five results cost three calls, not five");
    }

    [Test("The test run is completed, so Azure DevOps stops showing it as in progress")]
    public async Task AzureDevOpsCompletesTheRun()
    {
        var http = new FakeHttp();
        var reporter = new AzureDevOpsReporter(AzureDevOpsSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 1), CancellationToken.None);

        var completion = http.Calls.Single(c => c.Method == "PATCH");
        Check.Contains("/_apis/test/runs/7", completion.Path, "the run it created is the run it closes");
        Check.Contains("\"state\":\"Completed\"", completion.Body, "and it is closed");
    }

    [Test("The run and its results are attributed to whoever the token belongs to")]
    public async Task AzureDevOpsAttributesTheRunToTheToken()
    {
        var http = new FakeHttp
        {
            Respond = call => call.Path.EndsWith("/connectionData", StringComparison.Ordinal)
                ? """{"authenticatedUser":{"id":"b3f0-9d1c","providerDisplayName":"Sergey"}}"""
                : null,
        };

        var reporter = new AzureDevOpsReporter(AzureDevOpsSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(Report("a", PreceptOutcome.Passed), CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 1), CancellationToken.None);

        // Without these the run and every result in it read as "Unassigned": Azure DevOps knows
        // whose token posted them and still does not fill the field in.
        var run = http.Calls.First(c => c.Path.EndsWith("/runs", StringComparison.Ordinal));
        Check.Contains("\"owner\":{\"id\":\"b3f0-9d1c\",\"displayName\":\"Sergey\"}", run.Body, "the run has an owner");

        var results = http.Calls.Single(c => c.Path.EndsWith("/results", StringComparison.Ordinal));
        Check.Contains("\"runBy\":{\"id\":\"b3f0-9d1c\"", results.Body, "and each result says who ran it");
    }

    [Test("A named identity attributes the run to somebody other than the token")]
    public async Task AzureDevOpsAttributesTheRunToANamedIdentity()
    {
        var http = new FakeHttp();
        var settings = AzureDevOpsSettings();
        settings.RunBy = "qa@acme.com";

        var reporter = new AzureDevOpsReporter(settings, http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);

        var run = http.Calls.Single(c => c.Path.EndsWith("/runs", StringComparison.Ordinal));

        Check.Contains("\"uniqueName\":\"qa@acme.com\"", run.Body, "a name goes up for Azure DevOps to resolve");
        Check.False(
            http.Calls.Any(c => c.Path.EndsWith("/connectionData", StringComparison.Ordinal)),
            "and the organization is not asked who the token is when it has been told");
    }

    [Test("A token that may not say who it is still files its run")]
    public async Task AzureDevOpsFilesAnUnattributedRun()
    {
        var http = new FakeHttp { Reject = call => call.Path.EndsWith("/connectionData", StringComparison.Ordinal) };
        var reporter = new AzureDevOpsReporter(AzureDevOpsSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(Report("a", PreceptOutcome.Passed), CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 1), CancellationToken.None);

        var run = http.Calls.First(c => c.Path.EndsWith("/runs", StringComparison.Ordinal));

        Check.False(run.Body.Contains("owner", StringComparison.Ordinal), "the run is filed unassigned rather than not at all");
        Check.Contains("\"state\":\"InProgress\"", run.Body, "and it is a run like any other");
    }

    [Test("A run filed under a test plan carries the test point each result fills")]
    public async Task AzureDevOpsFilesPlannedResultsAgainstTestPoints()
    {
        var http = new FakeHttp { Respond = PlannedProject() };
        var settings = AzureDevOpsSettings();
        settings.TestPlanId = 412;
        settings.TestSuiteId = 413;

        var reporter = new AzureDevOpsReporter(settings, http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("a", PreceptOutcome.Passed) with { Categories = ["tc:41207"] },
            CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 1), CancellationToken.None);

        var results = http.Calls.Single(c => c.Path.EndsWith("/results", StringComparison.Ordinal));

        // Without all three Azure DevOps answers 400: a planned result names the slot it fills, not
        // only the work item it covers.
        Check.Contains("\"testPoint\":{\"id\":\"9001\"}", results.Body, "the planned slot the result fills");
        Check.Contains("\"testCase\":{\"id\":\"41207\"}", results.Body, "the work item it covers");
        Check.Contains("\"testCaseRevision\":5", results.Body, "and the revision that has to come with it");
    }

    [Test("A test case the plan holds twice is reported into both of its points")]
    public async Task AzureDevOpsFilesEveryPointOfATestCase()
    {
        var http = new FakeHttp { Respond = PlannedProject() };
        var settings = AzureDevOpsSettings();
        settings.TestPlanId = 412;

        var reporter = new AzureDevOpsReporter(settings, http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("a", PreceptOutcome.Passed) with { Categories = ["tc:41207"] },
            CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 1), CancellationToken.None);

        var results = http.Calls.Single(c => c.Path.EndsWith("/results", StringComparison.Ordinal));

        Check.Contains("\"testPoint\":{\"id\":\"9001\"}", results.Body, "the point in the first suite");
        Check.Contains("\"testPoint\":{\"id\":\"9002\"}", results.Body, "and the one in the second");
        Check.Equal(2, results.Body.Split("\"testPoint\":").Length - 1, "two slots, two results, and no third");
    }

    [Test("A suite narrows a planned run to the points that belong to it")]
    public async Task AzureDevOpsNarrowsAPlannedRunToItsSuite()
    {
        var http = new FakeHttp { Respond = PlannedProject() };
        var settings = AzureDevOpsSettings();
        settings.TestPlanId = 412;
        settings.TestSuiteId = 414;

        var reporter = new AzureDevOpsReporter(settings, http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("a", PreceptOutcome.Passed) with { Categories = ["tc:41207"] },
            CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 1), CancellationToken.None);

        var results = http.Calls.Single(c => c.Path.EndsWith("/results", StringComparison.Ordinal));

        Check.Equal(1, results.Body.Split("\"testPoint\":").Length - 1, "one suite, one result");
        Check.Contains("\"testPoint\":{\"id\":\"9002\"}", results.Body, "and it is that suite's point");
    }

    [Test("A suite is filed with the suites below it, where a static plan keeps its test cases")]
    public async Task AzureDevOpsFilesTheSuitesBelowTheNamedOne()
    {
        var http = new FakeHttp { Respond = PlannedProject() };
        var settings = AzureDevOpsSettings();
        settings.TestPlanId = 412;
        settings.TestSuiteId = 413;

        var reporter = new AzureDevOpsReporter(settings, http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("a", PreceptOutcome.Passed) with { Categories = ["tc:41210"] },
            CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 1), CancellationToken.None);

        // 41210 is in suite 415, a child of 413: suite 413 itself holds no point for it, and that
        // is the whole run lost as "no test point in plan" when the children are not asked for.
        var results = http.Calls.Single(c => c.Path.EndsWith("/results", StringComparison.Ordinal));
        Check.Contains("\"testPoint\":{\"id\":\"9005\"}", results.Body, "the point in the child suite is filed");
        Check.Contains("\"testCaseRevision\":3", results.Body, "with its own revision");
    }

    [Test("A plan's points are read from the plan, not from every plan holding the test case")]
    public async Task AzureDevOpsReadsPointsFromThePlan()
    {
        var http = new FakeHttp { Respond = PlannedProject() };
        var settings = AzureDevOpsSettings();
        settings.TestPlanId = 412;

        var reporter = new AzureDevOpsReporter(settings, http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("a", PreceptOutcome.Passed) with { Categories = ["tc:41210"] },
            CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 1), CancellationToken.None);

        // The project-wide points query answered with a test case's points in every plan, cut off at
        // a thousand, so a test case reused across plans lost this plan's points off the end of it.
        var read = http.Calls.Single(c => c.Path.EndsWith("/TestPoint", StringComparison.Ordinal));
        Check.Contains("/_apis/testplan/Plans/412/Suites/400/TestPoint", read.Path, "no suite named means the plan's root suite");
        Check.Contains("isRecursive=true", read.Query, "read with everything below it");

        var results = http.Calls.Single(c => c.Path.EndsWith("/results", StringComparison.Ordinal));
        Check.Contains("\"testPoint\":{\"id\":\"9005\"}", results.Body, "so a point however deep in the plan is filed");
    }

    [Test("A suite longer than one page is read to its last page")]
    public async Task AzureDevOpsFollowsTheContinuationToken()
    {
        const string FirstPage = """{"count":1,"value":[{"id":9002,"testCaseReference":{"id":41207}}]}""";
        const string LastPage = """{"count":1,"value":[{"id":9006,"testCaseReference":{"id":41211}}]}""";

        bool IsSecondPage(Call call) => call.Query.Contains("continuationToken=page-2", StringComparison.Ordinal);

        var http = new FakeHttp
        {
            Respond = call => call.Path.EndsWith("/TestPoint", StringComparison.Ordinal)
                ? (IsSecondPage(call) ? LastPage : FirstPage)
                : null,
            Continuation = call => call.Path.EndsWith("/TestPoint", StringComparison.Ordinal) && !IsSecondPage(call)
                ? "page-2"
                : null,
        };

        var settings = AzureDevOpsSettings();
        settings.TestPlanId = 412;
        settings.TestSuiteId = 414;

        var reporter = new AzureDevOpsReporter(settings, http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("a", PreceptOutcome.Passed) with { Categories = ["tc:41211"] },
            CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 1), CancellationToken.None);

        Check.Equal(
            2,
            http.Calls.Count(c => c.Path.EndsWith("/TestPoint", StringComparison.Ordinal)),
            "the second page is asked for, and nothing after it");

        var results = http.Calls.Single(c => c.Path.EndsWith("/results", StringComparison.Ordinal));
        Check.Contains("\"testPoint\":{\"id\":\"9006\"}", results.Body, "a point on the last page is filed");
    }

    [Test("A planned run leaves out what it cannot file, and the run says how much")]
    public async Task AzureDevOpsSaysWhatAPlannedRunLeftOut()
    {
        var http = new FakeHttp { Respond = PlannedProject() };
        var settings = AzureDevOpsSettings();
        settings.TestPlanId = 412;

        var reporter = new AzureDevOpsReporter(settings, http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(Report("a", PreceptOutcome.Passed), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("b", PreceptOutcome.Passed) with { Categories = ["tc:41208"] },
            CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 2), CancellationToken.None);

        Check.False(
            http.Calls.Any(c => c.Path.EndsWith("/results", StringComparison.Ordinal)),
            "neither test could be filed, so nothing was posted rather than a batch Azure DevOps would refuse");

        var completion = http.Calls.Single(c => c.Method == "PATCH");

        Check.Contains("1 test(s) named no Test Case", completion.Body, "the untagged test is accounted for");
        Check.Contains("no test point in plan 412", completion.Body, "and so is the one whose test case is in another plan");
    }

    [Test("A token that may not read work items still files its planned results")]
    public async Task AzureDevOpsFilesPlannedResultsWithoutWorkItemAccess()
    {
        // What a token scoped to test management alone answers: it reads test points, and refuses
        // the work item the revision would come from.
        var http = new FakeHttp
        {
            Respond = PlannedProject(),
            Reject = call => call.Path.EndsWith("/workitems", StringComparison.Ordinal),
        };

        var settings = AzureDevOpsSettings();
        settings.TestPlanId = 412;
        settings.TestSuiteId = 413;
        settings.BatchSize = 1;

        var reporter = new AzureDevOpsReporter(settings, http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("a", PreceptOutcome.Passed) with { Categories = ["tc:41207"] },
            CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("b", PreceptOutcome.Passed) with { Categories = ["tc:41209"] },
            CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 2), CancellationToken.None);

        var results = http.Calls.First(c => c.Path.EndsWith("/results", StringComparison.Ordinal));

        Check.Contains("\"testCaseRevision\":1", results.Body, "the result is filed with a revision Azure DevOps accepts");
        Check.Equal(
            1,
            http.Calls.Count(c => c.Path.EndsWith("/workitems", StringComparison.Ordinal)),
            "and the refusal is taken as an answer rather than asked again every batch");

        var completion = http.Calls.Single(c => c.Method == "PATCH");

        Check.Contains("Work Items (read)", completion.Body, "the run says what the token was missing");
    }

    [Test("The suite's points are read once, however many batches need them")]
    public async Task AzureDevOpsResolvesEachTestCaseOnce()
    {
        var http = new FakeHttp { Respond = PlannedProject() };
        var settings = AzureDevOpsSettings();
        settings.TestPlanId = 412;
        settings.TestSuiteId = 413;
        settings.BatchSize = 1;

        var reporter = new AzureDevOpsReporter(settings, http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("a", PreceptOutcome.Passed) with { Categories = ["tc:41207"] },
            CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("b", PreceptOutcome.Failed) with { Categories = ["tc:41207"] },
            CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 1, failed: 1), CancellationToken.None);

        Check.Equal(
            1,
            http.Calls.Count(c => c.Path.EndsWith("/TestPoint", StringComparison.Ordinal)),
            "the second batch reads the points the first one read");
    }

    [Test("A test suite without a test plan is a setting that cannot mean anything")]
    public async Task AzureDevOpsSuiteNeedsAPlan()
    {
        var settings = AzureDevOpsSettings();
        settings.TestSuiteId = 413;

        var reporter = new AzureDevOpsReporter(settings, new FakeHttp().Client);

        var failure = await Check.ThrowsAsync<InvalidOperationException>(
            () => reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None),
            "a suite that narrows no plan is refused");

        Check.Contains("TestPlanId", failure.Message, "the message names the key that is missing");
    }

    [Test("A test plan with no way to read a test case out of a scenario is refused on the way in")]
    public async Task AzureDevOpsPlanNeedsATestCaseMapping()
    {
        var settings = AzureDevOpsSettings();
        settings.TestPlanId = 412;
        settings.TestCaseTagPrefix = "";
        settings.TestCaseTitlePattern = null;

        var reporter = new AzureDevOpsReporter(settings, new FakeHttp().Client);

        var failure = await Check.ThrowsAsync<InvalidOperationException>(
            () => reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None),
            "a planned run that could only ever be empty is refused");

        Check.Contains("TestCaseTagPrefix", failure.Message, "the message names what to set");
    }

    [Test("A test with no Test Case tag is still part of the run")]
    public void AzureDevOpsReadsTestCaseTags()
    {
        Check.Equal(0, AzureDevOpsReporter.TestCaseIds(["smoke"], "tc:").Count, "an untagged test maps to nothing");
        Check.Equal(41207, AzureDevOpsReporter.TestCaseIds(["TC:41207"], "tc:").Single(), "the prefix is case-insensitive");
        Check.Equal(0, AzureDevOpsReporter.TestCaseIds(["tc:not-a-number"], "tc:").Count, "a tag that is not an id is ignored");
    }

    [Test("A scenario can name its Test Case in the title instead of a tag")]
    public async Task AzureDevOpsReadsTestCaseIdsFromTheTitle()
    {
        var http = new FakeHttp();
        var reporter = new AzureDevOpsReporter(AzureDevOpsSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("a", PreceptOutcome.Passed) with { DisplayName = "[41207] A customer checks out with a stored card" },
            CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 1), CancellationToken.None);

        var results = http.Calls.Single(c => c.Path.EndsWith("/results", StringComparison.Ordinal));
        Check.Contains("\"testCase\":{\"id\":\"41207\"}", results.Body, "the title named the work item");
    }

    [Test("A work item named by both the title and a tag is still one result")]
    public async Task AzureDevOpsDoesNotReportATestCaseTwice()
    {
        var http = new FakeHttp();
        var reporter = new AzureDevOpsReporter(AzureDevOpsSettings(), http.Client);

        await reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None);
        await reporter.OnTestFinishedAsync(
            Report("a", PreceptOutcome.Passed) with { DisplayName = "[1] Checkout", Categories = ["tc:1", "tc:2"] },
            CancellationToken.None);
        await reporter.OnRunFinishedAsync(Summary(passed: 1), CancellationToken.None);

        var results = http.Calls.Single(c => c.Path.EndsWith("/results", StringComparison.Ordinal));
        Check.Equal(
            2,
            results.Body.Split("\"testCase\":").Length - 1,
            "two work items are covered, and the one named twice is filed once");
    }

    [Test("The default title pattern reads only ids a scenario meant to declare")]
    public void AzureDevOpsReadsTestCaseTitles()
    {
        var pattern = new PreceptAzureDevOpsSettings().TestCaseTitlePattern;

        Check.Equal(41207, AzureDevOpsReporter.TestCaseIdsInTitle("[41207] Checkout", pattern).Single(), "a leading id is the work item");
        Check.Equal(2, AzureDevOpsReporter.TestCaseIdsInTitle("[1][2] Checkout", pattern).Count, "a scenario can lead with two");
        Check.Equal(0, AzureDevOpsReporter.TestCaseIdsInTitle("The cart shows [3] items", pattern).Count, "an id mid-title is prose, not a mapping");
        Check.Equal(0, AzureDevOpsReporter.TestCaseIdsInTitle("[41207] Checkout", pattern: null).Count, "and no pattern maps nothing");
    }

    [Test("A title pattern that cannot work is reported as the setting it is")]
    public async Task AzureDevOpsRejectsAnUnusableTitlePattern()
    {
        var settings = AzureDevOpsSettings();
        settings.TestCaseTitlePattern = @"^\[(\d+)\]";

        var reporter = new AzureDevOpsReporter(settings, new FakeHttp().Client);

        var failure = await Check.ThrowsAsync<InvalidOperationException>(
            () => reporter.OnRunStartingAsync(RunStarting(), CancellationToken.None),
            "a pattern with no 'id' group would silently map nothing");

        Check.Contains("named 'id'", failure.Message, "the message says what the pattern is missing");
    }

    [Test("Every Precept verdict maps onto an Azure DevOps outcome")]
    public void AzureDevOpsMapsEveryOutcome()
    {
        Check.Equal("Passed", AzureDevOpsReporter.Outcome(PreceptOutcome.Passed), "a pass");
        Check.Equal("Failed", AzureDevOpsReporter.Outcome(PreceptOutcome.Failed), "a failure");
        Check.Equal("NotExecuted", AzureDevOpsReporter.Outcome(PreceptOutcome.Skipped), "a skip is a test that did not run");
        Check.Equal("Inconclusive", AzureDevOpsReporter.Outcome(PreceptOutcome.Inconclusive), "and a pending step is inconclusive");
    }

    /// <summary>Stands in for the variables an agent sets, so no test has to touch the process's own.</summary>
    private static Func<string, string?> Pipeline(Dictionary<string, string> variables) =>
        name => variables.GetValueOrDefault(name);

    private static PreceptReportPortalSettings ReportPortalSettings() => new()
    {
        Endpoint = "https://rp.example.com",
        Project = "acme",
        ApiKey = "key",
    };

    private static PreceptAzureDevOpsSettings AzureDevOpsSettings() => new()
    {
        OrganizationUrl = "https://dev.azure.com/acme",
        Project = "Web",
        PersonalAccessToken = "pat",
    };

    /// <summary>
    /// An Azure DevOps plan, 412, built the way a static plan is: root suite 400 holds suites 413 and
    /// 414, and 413 holds 415. Test case 41207 sits in 413 and in 414, 41209 in 413, and 41210 only
    /// in 415 — so it is under 413 without being in it. 41208 is in no suite of this plan.
    /// </summary>
    /// <remarks>
    /// A suite answers with its children's points only when it is asked recursively, as Azure DevOps
    /// does, so a reporter that forgot to ask would lose 41210.
    /// </remarks>
    private static Func<Call, string?> PlannedProject() => call =>
    {
        if (call.Path.EndsWith("/_apis/testplan/plans/412", StringComparison.Ordinal))
        {
            return """{"id":412,"rootSuite":{"id":400}}""";
        }

        if (call.Path.EndsWith("/workitems", StringComparison.Ordinal))
        {
            return """{"count":3,"value":[{"id":41207,"rev":5},{"id":41209,"rev":2},{"id":41210,"rev":3}]}""";
        }

        if (!call.Path.EndsWith("/TestPoint", StringComparison.Ordinal))
        {
            return null;
        }

        var recursive = call.Query.Contains("isRecursive=true", StringComparison.Ordinal);
        var suite = int.Parse(call.Path.Split('/')[^2], CultureInfo.InvariantCulture);

        int[] suites = suite switch
        {
            400 => recursive ? [413, 414, 415] : [],
            413 => recursive ? [413, 415] : [413],
            _ => [suite],
        };

        (int Point, int TestCase, int Suite)[] all =
        [
            (9001, 41207, 413),
            (9002, 41207, 414),
            (9004, 41209, 413),
            (9005, 41210, 415),
        ];

        var points = all
            .Where(p => suites.Contains(p.Suite))
            .Select(p => $$$"""{"id":{{{p.Point}}},"testCaseReference":{"id":{{{p.TestCase}}}},"testPlan":{"id":412},"testSuite":{"id":{{{p.Suite}}}}}""");

        return $$"""{"count":{{points.Count()}},"value":[{{string.Join(",", points)}}]}""";
    };

    private static PreceptRunStarting RunStarting() => new()
    {
        RunId = "run-1",
        Environment = "staging",
        AssemblyName = "Acme.Tests",
        StartTime = Start,
        TestCount = 1,
    };

    private static PreceptRunSummary Summary(int passed = 0, int failed = 0, int skipped = 0, int flaky = 0) => new()
    {
        RunId = "run-1",
        Environment = "staging",
        AssemblyName = "Acme.Tests",
        StartTime = Start,
        EndTime = Start.AddMinutes(2),
        Total = passed + failed + skipped,
        Passed = passed,
        Failed = failed,
        Skipped = skipped,
        Inconclusive = 0,
        Flaky = flaky,
    };

    /// <summary>An Azure DevOps agent, described rather than set on the process.</summary>
    private static Func<string, string?> AzurePipeline(bool addressable = true) => name => name switch
    {
        "BUILD_BUILDID" => "4821",
        "BUILD_BUILDNUMBER" => "20260304.3",
        "BUILD_DEFINITIONNAME" => "web-nightly",
        "BUILD_SOURCEBRANCHNAME" => "main",
        "BUILD_SOURCEVERSION" => "9f3c1ad7e2b45c",
        "BUILD_REQUESTEDFOR" => "Sergey",
        "SYSTEM_TEAMFOUNDATIONCOLLECTIONURI" => addressable ? "https://dev.azure.com/acme/" : null,
        "SYSTEM_TEAMPROJECT" => addressable ? "Web" : null,
        _ => null,
    };

    /// <summary>A machine that is running no pipeline at all.</summary>
    private static string? NoPipeline(string name) => null;

    private static PreceptTestStarting Starting(string id, DateTimeOffset startTime) => new()
    {
        TestId = id,
        DisplayName = id,
        ClassName = "Acme.Tests.CheckoutFeature",
        SuiteName = "Checkout",
        SuiteDescription = "As a shopper\nI want to pay",
        StartTime = startTime,
    };

    private static PreceptTestReport Report(string id, PreceptOutcome outcome) => new()
    {
        TestId = id,
        DisplayName = id,
        ClassName = "Acme.Tests.CheckoutFeature",
        SuiteName = "Checkout",
        SuiteDescription = "As a shopper\nI want to pay",
        MethodName = id,
        Outcome = outcome,
        StartTime = Start,
        EndTime = Start.AddSeconds(3),
        Duration = TimeSpan.FromSeconds(3),
        Failure = outcome is PreceptOutcome.Failed ? new PreceptAssertionException("Expected 3, got 4.") : null,
        SkipReason = outcome is PreceptOutcome.Skipped ? "no payment sandbox here" : null,
    };

    /// <summary>
    /// Stands in for the destination. Every call is recorded, and anything that asks for an id gets
    /// a predictable one, so a test can assert on the hierarchy a reporter built rather than only
    /// on the number of calls it made.
    /// </summary>
    private sealed class FakeHttp : HttpMessageHandler
    {
        /// <summary>The run id Azure DevOps hands back, so a test can assert the run is closed again.</summary>
        private const int AzureRunId = 7;

        private readonly HttpClient _client;

        private int _ids;

        public FakeHttp() => _client = new HttpClient(this);

        public List<Call> Calls { get; } = [];

        public HttpClient Client => _client;

        /// <summary>Calls this destination refuses, so a reporter can be watched failing one of them.</summary>
        public Func<Call, bool>? Reject { get; init; }

        /// <summary>
        /// Bodies this destination answers with, for the calls whose answer a reporter reads back —
        /// which test points a plan holds, what revision a work item is at. Returning null leaves
        /// the call to the canned answer below.
        /// </summary>
        public Func<Call, string?>? Respond { get; init; }

        /// <summary>The continuation token a paged answer carries in its headers, as Azure DevOps sends one.</summary>
        public Func<Call, string?>? Continuation { get; init; }

        /// <summary>The calls as one line, for asserting on a whole sequence at once.</summary>
        public string Trace => string.Join(",", Calls.Select(c => $"{c.Method} {c.Path}"));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);

            var call = new Call(
                request.Method.Method,
                request.RequestUri!.AbsolutePath,
                request.RequestUri.GetLeftPart(UriPartial.Path),
                body,
                request.Content?.Headers.ContentType?.ToString() ?? string.Empty,
                request.RequestUri.Query);

            Calls.Add(call);

            if (Reject?.Invoke(call) is true)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"message":"nope"}""", Encoding.UTF8, "application/json"),
                };
            }

            var id = ++_ids;

            // The two services identify things differently — ReportPortal by UUID, Azure DevOps by
            // integer — so the answer has to depend on who asked.
            var json = Respond?.Invoke(call) ?? (call.Path.Contains("/_apis/", StringComparison.Ordinal)
                ? $$"""{"id":{{AzureRunId}},"webAccessUrl":"https://dev.azure.com/acme/Web/_TestManagement/Runs","value":[{"id":{{id + 100}}}]}"""
                : $$"""{"id":"id-{{id}}"}""");

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };

            if (Continuation?.Invoke(call) is { } token)
            {
                response.Headers.Add("x-ms-continuationtoken", token);
            }

            return response;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _client.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed record Call(string Method, string Path, string Url, string Body, string ContentType, string Query = "");
}

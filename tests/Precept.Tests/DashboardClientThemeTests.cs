extern alias client;

using MudBlazor;
using EnvironmentColor = client::Precept.Dashboard.Client.Theme.EnvironmentColor;
using OutcomeSegments = client::Precept.Dashboard.Client.Shared.OutcomeSegments;
using StatusStyle = client::Precept.Dashboard.Client.Theme.StatusStyle;
using TestStatus = client::Precept.Dashboard.Client.Catalog.TestStatus;

namespace Precept.Tests;

/// <summary>What the page's statuses and environments look like, decided without a browser.</summary>
[TestSuite("Dashboard page theme")]
[TestCategory("unit")]
public class DashboardClientThemeTests
{
    [Test("Every status has a look of its own")]
    public void EveryStatusHasALook()
    {
        var looks = Enum.GetValues<TestStatus>().Select(StatusStyle.Of).ToList();

        Check.Equal(looks.Count, looks.Select(l => l.Icon).Distinct().Count(), "no two statuses share an icon: colour alone does not tell them apart");
        Check.Equal(looks.Count, looks.Select(l => l.Label).Distinct().Count(), "nor a label");
        Check.Equal(looks.Count, looks.Select(l => l.Tone).Distinct().Count(), "nor a tone");
        Check.True(looks.All(l => l.Label.Length > 0 && l.Icon.Length > 0), "and none is blank");
    }

    [Test("A verdict takes the colour a reader expects")]
    public void VerdictColours()
    {
        Check.Equal(Color.Success, StatusStyle.Of(TestStatus.Passed).Color, "passed is green");
        Check.Equal(Color.Error, StatusStyle.Of(TestStatus.Failed).Color, "failed is red");
        Check.Equal(Color.Warning, StatusStyle.Of(TestStatus.Skipped).Color, "skipped is amber");
        Check.Equal(Color.Primary, StatusStyle.Of(TestStatus.Running).Color, "running is the accent");
        Check.Equal(Color.Default, StatusStyle.Of(TestStatus.Idle).Color, "not run has no colour");
        Check.Equal("not run", StatusStyle.Of(TestStatus.Idle).Label, "and says so, not 'idle'");
    }

    // The stylesheet's status classes are these words (.dot.passed, .pv-runbar.failed): a tone that
    // spelled one differently would colour nothing, and nothing would say so.
    [Test("A status's tone is the word the stylesheet uses for it")]
    public void TonesAreTheStylesheetsWords()
    {
        Check.Equal("passed", StatusStyle.Of(TestStatus.Passed).Tone, "passed");
        Check.Equal("failed", StatusStyle.Of(TestStatus.Failed).Tone, "failed");
        Check.Equal("skipped", StatusStyle.Of(TestStatus.Skipped).Tone, "skipped");
        Check.Equal("running", StatusStyle.Of(TestStatus.Running).Tone, "running");
        Check.Equal("stopped", StatusStyle.Of(TestStatus.Stopped).Tone, "stopped");
        Check.Equal("idle", StatusStyle.Of(TestStatus.Idle).Tone, "idle");
    }

    // Pinned values: string.GetHashCode is seeded per process, and a colour that changed on every
    // reload would be worse than none. These are FNV-1a of the lower-cased name, modulo 8.
    [Test("An environment's colour is the same on every visit")]
    public void EnvironmentSlotIsStable()
    {
        Check.Equal(0, EnvironmentColor.SlotOf("local"), "local");
        Check.Equal(6, EnvironmentColor.SlotOf("staging"), "staging");
        Check.Equal(2, EnvironmentColor.SlotOf("production"), "production");
        Check.Equal(7, EnvironmentColor.SlotOf("qa"), "qa");
    }

    [Test("An environment's colour ignores case and survives any name")]
    public void EnvironmentSlotAcceptsAnyName()
    {
        Check.Equal(EnvironmentColor.SlotOf("staging"), EnvironmentColor.SlotOf("Staging"), "precept.Staging.json and precept.staging.json are one environment on most disks");

        foreach (var name in new[] { "", " ", "a b", "äöü-прод", new string('x', 500) })
        {
            var slot = EnvironmentColor.SlotOf(name);
            Check.True(slot is >= 0 and < EnvironmentColor.Slots, $"'{name}' lands inside the palette");
            Check.Equal($"env-{slot}", EnvironmentColor.CssClass(name), "and its class names that slot");
        }
    }

    // dev and prod hash to one slot, and so do development and production: by the hash alone a
    // project's two targets would be the same colour, which is the one thing the colour is for.
    [Test("Within one project no two environments share a colour")]
    public void EnvironmentsOfAProjectAreDistinct()
    {
        Check.Equal(EnvironmentColor.SlotOf("dev"), EnvironmentColor.SlotOf("prod"), "the premise: by name alone these two collide");

        string[] offered = ["local", "dev", "prod", "development", "production", "test", "uat", "qa"];
        var slots = offered.Select(name => EnvironmentColor.SlotOf(name, offered)).ToList();
        Check.Equal(offered.Length, slots.Distinct().Count(), $"eight environments, eight colours: {string.Join(",", slots)}");
        Check.True(slots.All(slot => slot is >= 0 and < EnvironmentColor.Slots), "all inside the palette");
    }

    [Test("An environment keeps its own colour in a project unless an earlier one has it")]
    public void EnvironmentKeepsItsColourWhereItCan()
    {
        string[] offered = ["local", "dev", "prod"];

        Check.Equal(EnvironmentColor.SlotOf("local"), EnvironmentColor.SlotOf("local", offered), "nothing before it");
        Check.Equal(EnvironmentColor.SlotOf("dev"), EnvironmentColor.SlotOf("dev", offered), "the first of two that collide keeps the colour");
        Check.True(EnvironmentColor.SlotOf("prod", offered) != EnvironmentColor.SlotOf("dev", offered), "the second moves");
        Check.Equal(EnvironmentColor.SlotOf("prod", offered), EnvironmentColor.SlotOf("PROD", offered), "whatever its case");
        Check.Equal(EnvironmentColor.SlotOf("staging"), EnvironmentColor.SlotOf("staging", offered), "a name the project does not offer, such as an old run's, falls back to its own colour");
        Check.Equal(EnvironmentColor.SlotOf("dev"), EnvironmentColor.SlotOf("dev", []), "and so does any name when the project offers none");
    }

    [Test("More environments than colours still each get one")]
    public void MoreEnvironmentsThanColours()
    {
        var offered = Enumerable.Range(0, 20).Select(i => $"env{i}").ToArray();

        foreach (var name in offered)
        {
            Check.True(EnvironmentColor.SlotOf(name, offered) is >= 0 and < EnvironmentColor.Slots, $"{name} lands inside the palette");
        }

        Check.Equal(EnvironmentColor.Slots, offered.Take(EnvironmentColor.Slots).Select(n => EnvironmentColor.SlotOf(n, offered)).Distinct().Count(), "and the first eight are still all different");
    }

    [Test("The outcome bar's segments fill it, failures first")]
    public void SegmentsFillTheBar()
    {
        var segments = OutcomeSegments.Of(passed: 6, failed: 2, skipped: 2);

        Check.Equal("fail,pass,skip", string.Join(",", segments.Select(s => s.Tone)), "failures lead: they are what the reader came for");
        Check.Equal(100.0, Math.Round(segments.Sum(s => s.Width), 6), "together they fill the bar");
        Check.Equal(0.0, segments[0].X, "the first starts at the left edge");
        Check.Equal(Math.Round(segments[0].Width, 6), Math.Round(segments[1].X, 6), "and each starts where the last ended");
    }

    // 1 failure in 1,000 tests is 0.1% of the bar: a tenth of a pixel on most cards, which draws nothing.
    [Test("One failure among a thousand tests can still be seen")]
    public void SmallSegmentIsVisible()
    {
        var segments = OutcomeSegments.Of(passed: 999, failed: 1, skipped: 0);

        var failed = segments.Single(s => s.Tone == "fail");
        Check.True(failed.Width >= OutcomeSegments.MinimumWidth, $"the failed segment is {failed.Width} wide");
        Check.Equal(100.0, Math.Round(segments.Sum(s => s.Width), 6), "and the bar is still exactly full");
    }

    [Test("A kind with no tests has no segment, and no tests at all have no bar")]
    public void EmptySegments()
    {
        Check.Equal("pass", string.Join(",", OutcomeSegments.Of(5, 0, 0).Select(s => s.Tone)), "only what there is");
        Check.Equal(0, OutcomeSegments.Of(0, 0, 0).Count, "nothing ran: nothing to draw");
        Check.Equal("pass,idle", string.Join(",", OutcomeSegments.Of(3, 0, 0, notRun: 7).Select(s => s.Tone)), "tests not run close the bar in grey");
        Check.Equal(0, OutcomeSegments.Of(-1, -5, 0).Count, "a count below zero is no tests, not a crash");
    }
}

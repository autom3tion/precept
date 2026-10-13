extern alias client;

using MudBlazor;
using EnvironmentColor = client::Precept.Dashboard.Client.Theme.EnvironmentColor;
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
}

namespace Precept.Tests;

[TestSuite("Dashboard settings")]
[TestCategory("unit")]
public class DashboardSettingsTests
{
    [Test("The dashboard is on unless a settings file says otherwise")]
    public void EnabledByDefault() =>
        Check.True(new PreceptSettings().Dashboard.Enabled, "a fresh settings object streams to a dashboard");

    [Test("precept.json can switch the dashboard off")]
    public async Task BindsFromTheSettingsFile()
    {
        var directory = Directory.CreateTempSubdirectory("precept-dashboard-settings").FullName;
        await File.WriteAllTextAsync(Path.Combine(directory, "precept.json"), """{ "Dashboard": { "Enabled": false } }""");

        var settings = PreceptSettings.Load(directory, "local");

        Check.False(settings.Dashboard.Enabled, "the Dashboard section binds onto PreceptSettings.Dashboard");
    }
}

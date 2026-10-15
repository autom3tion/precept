using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Precept.Tests;

/// <summary>
/// Covers the escape hatch that lets a project put settings of its own into <c>precept.json</c>:
/// custom sections bound through <see cref="PreceptSettings.GetSection{T}"/> and registered with
/// <c>AddPreceptSettings</c>.
/// </summary>
[TestSuite("Configuration")]
[TestCategory("unit")]
public class ConfigurationTests
{
    private sealed class AuthSettings
    {
        public string? TokenEndpoint { get; set; }

        public string ClientId { get; set; } = "default-client";

        public int TimeoutMilliseconds { get; set; } = 5_000;
    }

    private static PreceptSettings SettingsWith(params (string Key, string Value)[] values) =>
        PreceptSettings.FromConfiguration(new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build());

    [Test("A custom section binds onto a settings class")]
    public void CustomSectionBinds()
    {
        var settings = SettingsWith(
            ("Auth:TokenEndpoint", "https://id.example.com/token"),
            ("Auth:TimeoutMilliseconds", "12000"));

        var auth = settings.GetSection<AuthSettings>();

        Check.Equal("https://id.example.com/token", auth.TokenEndpoint, "bound value");
        Check.Equal(12_000, auth.TimeoutMilliseconds, "bound value");
        Check.Equal("default-client", auth.ClientId, "property left out of the section keeps its default");
    }

    [Test("A missing section yields the settings class defaults")]
    public void MissingSectionUsesDefaults()
    {
        var auth = SettingsWith().GetSection<AuthSettings>();

        Check.Equal("default-client", auth.ClientId, "default");
        Check.Equal(5_000, auth.TimeoutMilliseconds, "default");
    }

    [Test("An explicit section name overrides the convention")]
    public void ExplicitSectionName()
    {
        var settings = SettingsWith(("Tenants:Primary:ClientId", "primary-client"));

        Check.Equal("primary-client", settings.GetSection<AuthSettings>("Tenants:Primary").ClientId, "nested section");
    }

    private sealed class PreceptWidgetOptions;

    [Test("The default section name drops the Precept prefix and the settings suffix")]
    [TestCase(typeof(AuthSettings), "Auth")]
    [TestCase(typeof(PreceptWidgetOptions), "Widget")]
    [TestCase(typeof(PreceptSettings), "PreceptSettings", DisplayName = "Trimming everything away keeps the full name")]
    public void DefaultSectionName(Type type, string expected) =>
        Check.Equal(expected, PreceptSettings.SectionNameFor(type), $"section for {type.Name}");

    [Test("Registered settings resolve from the container")]
    public void ResolvesFromContainer()
    {
        var services = new ServiceCollection();
        services.AddSingleton(SettingsWith(("Auth:ClientId", "from-config")));
        services.AddPreceptSettings<AuthSettings>();

        var auth = services.BuildServiceProvider().GetRequiredService<AuthSettings>();

        Check.Equal("from-config", auth.ClientId, "bound from the Auth section");
    }

    [Test("Code overrides win over the bound section")]
    public void ConfigureOverridesConfiguration()
    {
        var services = new ServiceCollection();
        services.AddSingleton(SettingsWith(("Auth:ClientId", "from-config")));
        services.AddPreceptSettings<AuthSettings>(configure: a => a.ClientId = "from-code");

        var auth = services.BuildServiceProvider().GetRequiredService<AuthSettings>();

        Check.Equal("from-code", auth.ClientId, "the configure callback runs after binding");
    }

    [Test("Settings still resolve in a container without PreceptSettings")]
    public void ResolvesWithoutPreceptSettings()
    {
        var services = new ServiceCollection();
        services.AddPreceptSettings<AuthSettings>();

        var auth = services.BuildServiceProvider().GetRequiredService<AuthSettings>();

        Check.Equal("default-client", auth.ClientId, "falls back to the class defaults");
    }

    [Test("A build agent is recognised by the variable its own system sets")]
    [TestCase("TF_BUILD", "True", DisplayName = "Azure DevOps")]
    [TestCase("BUILD_BUILDID", "4821", DisplayName = "an Azure DevOps agent without TF_BUILD")]
    [TestCase("GITHUB_ACTIONS", "true", DisplayName = "GitHub Actions")]
    [TestCase("GITLAB_CI", "true", DisplayName = "GitLab")]
    [TestCase("TEAMCITY_VERSION", "2024.03", DisplayName = "TeamCity")]
    [TestCase("JENKINS_URL", "https://ci.example.com/", DisplayName = "Jenkins")]
    [TestCase("bamboo_buildKey", "WEB-REG-1", DisplayName = "Bamboo")]
    public void CiIsDetectedFromItsVariable(string name, string value) =>
        Check.True(
            PreceptSettings.DetectContinuousIntegration(n => n == name ? value : null),
            $"{name} is a build agent's");

    [Test("CI says what it says, so a shell can turn the detection off")]
    [TestCase("true", true)]
    [TestCase("1", true)]
    [TestCase("false", false, DisplayName = "CI=false is not a build agent")]
    [TestCase("0", false, DisplayName = "CI=0 is not a build agent")]
    [TestCase("", false, DisplayName = "an empty CI is no answer at all")]
    public void TheGenericVariableIsReadAsAFlag(string value, bool expected) =>
        Check.Equal(
            expected,
            PreceptSettings.DetectContinuousIntegration(n => n == "CI" ? value : null),
            $"CI={value}");

    [Test("A machine with none of the variables is not a build agent")]
    public void ADeveloperMachineIsNotCi() =>
        Check.False(PreceptSettings.DetectContinuousIntegration(_ => null), "nothing says otherwise");

    [Test("Configuration overrides the detection, so a local run can report for real")]
    public void CiCanBeDeclaredInConfiguration()
    {
        Check.True(
            SettingsWith(("IsContinuousIntegration", "true")).IsContinuousIntegration,
            "PRECEPT_ISCONTINUOUSINTEGRATION, or a key in an overlay, wins over what the machine looks like");

        Check.False(
            SettingsWith(("IsContinuousIntegration", "false")).IsContinuousIntegration,
            "and in the other direction, for an agent that should not report");
    }

    [Test("Dashboard is on locally and off on a build agent, unless it says Never or Always")]
    public void DashboardFollowsWhereTheRunIs()
    {
        static bool Enabled(PreceptDashboardMode mode, bool ci) =>
            new PreceptSettings { Dashboard = mode, IsContinuousIntegration = ci }.DashboardEnabled;

        Check.True(Enabled(PreceptDashboardMode.Auto, ci: false), "Auto follows a developer's run");
        Check.False(Enabled(PreceptDashboardMode.Auto, ci: true), "and leaves nothing behind on an agent");
        Check.False(Enabled(PreceptDashboardMode.Never, ci: false), "Never is off on a laptop");
        Check.False(Enabled(PreceptDashboardMode.Never, ci: true), "and on an agent");
        Check.True(Enabled(PreceptDashboardMode.Always, ci: true), "Always is on even on an agent");
        Check.True(Enabled(PreceptDashboardMode.Always, ci: false), "and locally");
    }

    [Test("Dashboard binds from its key, and defaults to Auto")]
    public void DashboardBinds()
    {
        Check.Equal(PreceptDashboardMode.Auto, SettingsWith().Dashboard, "nothing written is Auto");
        Check.Equal(PreceptDashboardMode.Never, SettingsWith(("Dashboard", "Never")).Dashboard, "a key turns it off");
    }
}

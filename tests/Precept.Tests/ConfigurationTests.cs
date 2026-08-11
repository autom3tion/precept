using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Precept.Tests;

/// <summary>
/// Covers the escape hatch that lets a project put settings of its own into <c>precept.json</c>:
/// custom sections bound through <see cref="PreceptSettings.GetSection{T}"/> and registered with
/// <c>AddPreceptSettings</c>.
/// </summary>
[PreceptFeature("Configuration")]
[PreceptCategory("unit")]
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

    [PreceptScenario("A custom section binds onto a settings class")]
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

    [PreceptScenario("A missing section yields the settings class defaults")]
    public void MissingSectionUsesDefaults()
    {
        var auth = SettingsWith().GetSection<AuthSettings>();

        Check.Equal("default-client", auth.ClientId, "default");
        Check.Equal(5_000, auth.TimeoutMilliseconds, "default");
    }

    [PreceptScenario("An explicit section name overrides the convention")]
    public void ExplicitSectionName()
    {
        var settings = SettingsWith(("Tenants:Primary:ClientId", "primary-client"));

        Check.Equal("primary-client", settings.GetSection<AuthSettings>("Tenants:Primary").ClientId, "nested section");
    }

    private sealed class PreceptWidgetOptions;

    [PreceptScenario("The default section name drops the Precept prefix and the settings suffix")]
    [PreceptRow(typeof(AuthSettings), "Auth")]
    [PreceptRow(typeof(PreceptWidgetOptions), "Widget")]
    [PreceptRow(typeof(PreceptSettings), "PreceptSettings", DisplayName = "Trimming everything away keeps the full name")]
    public void DefaultSectionName(Type type, string expected) =>
        Check.Equal(expected, PreceptSettings.SectionNameFor(type), $"section for {type.Name}");

    [PreceptScenario("Registered settings resolve from the container")]
    public void ResolvesFromContainer()
    {
        var services = new ServiceCollection();
        services.AddSingleton(SettingsWith(("Auth:ClientId", "from-config")));
        services.AddPreceptSettings<AuthSettings>();

        var auth = services.BuildServiceProvider().GetRequiredService<AuthSettings>();

        Check.Equal("from-config", auth.ClientId, "bound from the Auth section");
    }

    [PreceptScenario("Code overrides win over the bound section")]
    public void ConfigureOverridesConfiguration()
    {
        var services = new ServiceCollection();
        services.AddSingleton(SettingsWith(("Auth:ClientId", "from-config")));
        services.AddPreceptSettings<AuthSettings>(configure: a => a.ClientId = "from-code");

        var auth = services.BuildServiceProvider().GetRequiredService<AuthSettings>();

        Check.Equal("from-code", auth.ClientId, "the configure callback runs after binding");
    }

    [PreceptScenario("Settings still resolve in a container without PreceptSettings")]
    public void ResolvesWithoutPreceptSettings()
    {
        var services = new ServiceCollection();
        services.AddPreceptSettings<AuthSettings>();

        var auth = services.BuildServiceProvider().GetRequiredService<AuthSettings>();

        Check.Equal("default-client", auth.ClientId, "falls back to the class defaults");
    }
}

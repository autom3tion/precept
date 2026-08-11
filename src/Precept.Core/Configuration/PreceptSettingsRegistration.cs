using Microsoft.Extensions.DependencyInjection;

namespace Precept;

/// <summary>Registers project-specific settings classes in the run's container.</summary>
public static class PreceptSettingsServiceCollectionExtensions
{
    /// <summary>
    /// Binds a section of <c>precept.json</c> onto <typeparamref name="TSettings"/> and registers the
    /// result as a singleton, so tests, page objects and step definitions can take it by constructor
    /// injection.
    /// </summary>
    /// <typeparam name="TSettings">Settings class with a parameterless constructor.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <param name="section">
    /// Section name. Defaults to <see cref="PreceptSettings.SectionNameFor"/> — <c>AuthSettings</c>
    /// reads <c>"Auth"</c>.
    /// </param>
    /// <param name="configure">Optional overrides, applied after the section is bound.</param>
    /// <remarks>
    /// Binding is deferred until the settings are first resolved, which lets an
    /// <see cref="IPreceptStartup"/> mutate <see cref="PreceptSettings"/> — or the environment — after
    /// registration and still be seen.
    /// </remarks>
    /// <example>
    /// <code>
    /// public void ConfigureServices(IServiceCollection services, PreceptSettings settings)
    /// {
    ///     services.AddPreceptSettings&lt;AuthSettings&gt;();
    ///     services.AddPreceptSettings&lt;TenantSettings&gt;("Tenants:Primary");
    /// }
    ///
    /// [Binding]
    /// public class AuthSteps(AuthSettings auth) { }
    /// </code>
    /// </example>
    public static IServiceCollection AddPreceptSettings<TSettings>(
        this IServiceCollection services,
        string? section = null,
        Action<TSettings>? configure = null)
        where TSettings : class, new()
    {
        ArgumentNullException.ThrowIfNull(services);

        section ??= PreceptSettings.SectionNameFor(typeof(TSettings));

        services.AddSingleton(provider =>
        {
            // GetService, not GetRequiredService: a settings class stays usable in a bare container,
            // for example in the project's own unit tests, where it falls back to its defaults.
            var settings = provider.GetService<PreceptSettings>()?.GetSection<TSettings>(section)
                ?? new TSettings();

            configure?.Invoke(settings);
            return settings;
        });

        return services;
    }
}

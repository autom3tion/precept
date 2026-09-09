using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Precept.Reqnroll;
using Precept.Reqnroll.Generator;
using Reqnroll.BindingSkeletons;
using Reqnroll.Configuration;
using Reqnroll.Configuration.JsonConfig;

namespace Precept.Tests;

/// <summary>
/// Covers the <c>Reqnroll</c> section of <c>precept.json</c>: that it reaches Reqnroll's
/// configuration in full at runtime, that a project without it gets exactly what Reqnroll would
/// have given it, and that the generator plugin — a separate reader, because it runs inside MSBuild
/// on .NET Standard 2.0 — reads the build-time keys under the same names and to the same values.
/// </summary>
/// <remarks>
/// The two readers cannot share code, so what keeps them agreeing is the test that feeds one file
/// to both. That test is the one that matters most here: a key the generator spells differently
/// from the settings class is read by nothing, and nothing says so.
/// </remarks>
[TestSuite("Reqnroll settings")]
[TestCategory("unit")]
public class ReqnrollSettingsTests
{
    private static PreceptSettings SettingsWith(params (string Key, string Value)[] values) =>
        PreceptSettings.FromConfiguration(new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build());

    [Test("The section is named Reqnroll")]
    public void SectionName() =>
        Check.Equal("Reqnroll", PreceptSettings.SectionNameFor(typeof(PreceptReqnrollSettings)), "section name");

    [Test("A project with no Reqnroll section runs with Reqnroll's own defaults")]
    public void DefaultsAreReqnrollsDefaults()
    {
        var configuration = ConfigurationLoader.GetDefault();

        new PreceptReqnrollSettings().ApplyTo(configuration);

        CheckSame(ConfigurationLoader.GetDefault(), configuration);
    }

    [Test("Every key of the section reaches Reqnroll's configuration")]
    public void EveryKeyIsApplied()
    {
        var settings = SettingsWith(
            ("Reqnroll:FeatureLanguage", "de-DE"),
            ("Reqnroll:BindingCulture", "fr-FR"),
            ("Reqnroll:StopAtFirstError", "true"),
            ("Reqnroll:MissingOrPendingStepsOutcome", "Error"),
            ("Reqnroll:ObsoleteBehavior", "Pending"),
            ("Reqnroll:TraceSuccessfulSteps", "false"),
            ("Reqnroll:TraceTimings", "true"),
            ("Reqnroll:MinTracedDurationMilliseconds", "250"),
            ("Reqnroll:StepDefinitionSkeletonStyle", "RegexAttribute"),
            ("Reqnroll:BindingAssemblies:0", "Shared.Steps"),
            ("Reqnroll:AllowRowTests", "false"),
            ("Reqnroll:AddNonParallelizableMarkerForTags:0", "serial"),
            ("Reqnroll:AddNonParallelizableMarkerForTags:1", "database"),
            ("Reqnroll:AllowDebugGeneratedFiles", "true"),
            ("Reqnroll:DisableFriendlyTestNames", "true"))
            .GetSection<PreceptReqnrollSettings>();

        var configuration = ConfigurationLoader.GetDefault();
        settings.ApplyTo(configuration);

        Check.Equal("de-DE", configuration.FeatureLanguage.Name, "feature language");
        Check.Equal("fr-FR", configuration.BindingCulture?.Name, "binding culture");
        Check.True(configuration.StopAtFirstError, "stop at first error");
        Check.Equal(MissingOrPendingStepsOutcome.Error, configuration.MissingOrPendingStepsOutcome, "missing step outcome");
        Check.Equal(ObsoleteBehavior.Pending, configuration.ObsoleteBehavior, "obsolete behaviour");
        Check.False(configuration.TraceSuccessfulSteps, "trace successful steps");
        Check.True(configuration.TraceTimings, "trace timings");
        Check.Equal(TimeSpan.FromMilliseconds(250), configuration.MinTracedDuration, "min traced duration");
        Check.Equal(StepDefinitionSkeletonStyle.RegexAttribute, configuration.StepDefinitionSkeletonStyle, "skeleton style");
        Check.Equal("Shared.Steps", string.Join(",", configuration.AdditionalStepAssemblies), "binding assemblies");
        Check.False(configuration.AllowRowTests, "row tests");
        Check.Equal("serial,database", string.Join(",", configuration.AddNonParallelizableMarkerForTags), "non-parallelizable tags");
        Check.True(configuration.AllowDebugGeneratedFiles, "debug generated files");
        Check.True(configuration.DisableFriendlyTestNames, "friendly test names");
    }

    [Test("An empty binding culture means the feature language, as it does for Reqnroll")]
    public void EmptyBindingCultureIsNull()
    {
        var configuration = ConfigurationLoader.GetDefault();
        configuration.BindingCulture = CultureInfo.GetCultureInfo("fr-FR");

        new PreceptReqnrollSettings { BindingCulture = " " }.ApplyTo(configuration);

        Check.True(configuration.BindingCulture is null, "no culture of its own");
    }

    [Test("The section wins over reqnroll.json for the keys it models, and adds to its binding assemblies")]
    public void SectionWinsOverReqnrollJson()
    {
        const string reqnrollJson = """
            {
              "trace": { "traceSuccessfulSteps": false, "traceTimings": true },
              "runtime": { "stopAtFirstError": true },
              "bindingAssemblies": [ { "assembly": "Legacy.Steps" } ]
            }
            """;

        var configuration = new JsonConfigurationLoader().LoadJson(ConfigurationLoader.GetDefault(), reqnrollJson);
        Check.False(configuration.TraceSuccessfulSteps, "reqnroll.json was read");

        // The defaults of the section, plus one assembly already listed and one that is not.
        new PreceptReqnrollSettings { BindingAssemblies = ["legacy.steps", "Shared.Steps"] }.ApplyTo(configuration);

        Check.True(configuration.TraceSuccessfulSteps, "the section's value, not the file's");
        Check.False(configuration.TraceTimings, "the section's value, not the file's");
        Check.False(configuration.StopAtFirstError, "the section's value, not the file's");
        Check.Equal(
            "Legacy.Steps,Shared.Steps",
            string.Join(",", configuration.AdditionalStepAssemblies),
            "an assembly is searched once, whichever file named it");
    }

    [Test("A registered settings instance is read ahead of binding the section")]
    public void RegisteredSettingsComeFirst()
    {
        var services = new ServiceCollection();
        services.AddSingleton(SettingsWith(("Reqnroll:StopAtFirstError", "true")));
        services.AddPreceptSettings<PreceptReqnrollSettings>(configure: reqnroll => reqnroll.TraceTimings = true);

        var settings = PreceptRuntimePlugin.ReadSettings(services.BuildServiceProvider());

        Check.True(settings is not null, "settings found");
        Check.True(settings!.StopAtFirstError, "bound from the section");
        Check.True(settings.TraceTimings, "then overridden in code");
    }

    [Test("Without a registration the section is bound from the run's settings")]
    public void SectionIsBoundFromRunSettings()
    {
        var services = new ServiceCollection();
        services.AddSingleton(SettingsWith(("Reqnroll:MissingOrPendingStepsOutcome", "Ignore")));

        var settings = PreceptRuntimePlugin.ReadSettings(services.BuildServiceProvider());

        Check.Equal(MissingOrPendingStepsOutcome.Ignore, settings?.MissingOrPendingStepsOutcome, "bound from the section");
    }

    [Test("A container that is not a run's yields nothing to apply")]
    public void NoRunSettingsMeansNothingToApply() =>
        Check.True(
            PreceptRuntimePlugin.ReadSettings(new ServiceCollection().BuildServiceProvider()) is null,
            "nothing to read from");

    [Test("The generator reads the build-time keys, whatever their case, with comments and trailing commas")]
    public void GeneratorReadsBuildTimeKeys()
    {
        using var project = new Project($$"""
            {
              // Only the section matters to the generator; the rest of the file is the run's.
              "MaxParallelism": 4,
              "reqnroll": {
                "{{nameof(PreceptReqnrollSettings.FeatureLanguage).ToLowerInvariant()}}": "de-DE",
                "{{nameof(PreceptReqnrollSettings.AllowRowTests)}}": false,
                "{{nameof(PreceptReqnrollSettings.AddNonParallelizableMarkerForTags)}}": [ "serial", "database" ],
                "{{nameof(PreceptReqnrollSettings.AllowDebugGeneratedFiles)}}": "true",
                "{{nameof(PreceptReqnrollSettings.DisableFriendlyTestNames).ToUpperInvariant()}}": true,
                "{{nameof(PreceptReqnrollSettings.StopAtFirstError)}}": true,
              },
            }
            """);

        var configuration = ConfigurationLoader.GetDefault();
        PreceptSettingsFile.ApplyTo(configuration, project.Folder);

        Check.Equal("de-DE", configuration.FeatureLanguage.Name, "feature language");
        Check.False(configuration.AllowRowTests, "row tests");
        Check.Equal("serial,database", string.Join(",", configuration.AddNonParallelizableMarkerForTags), "non-parallelizable tags");
        Check.True(configuration.AllowDebugGeneratedFiles, "debug generated files, spelled as a string");
        Check.True(configuration.DisableFriendlyTestNames, "friendly test names");
        Check.False(configuration.StopAtFirstError, "a runtime key is the runtime plugin's to apply");
    }

    [Test("The generator and the runtime read one file to the same build-time configuration")]
    public void GeneratorAgreesWithRuntime()
    {
        using var project = new Project("""
            {
              "Reqnroll": {
                "FeatureLanguage": "sv-SE",
                "AllowRowTests": false,
                "AddNonParallelizableMarkerForTags": [ "serial" ],
                "AllowDebugGeneratedFiles": true,
                "DisableFriendlyTestNames": true
              }
            }
            """);

        var runtime = ConfigurationLoader.GetDefault();
        PreceptSettings.FromConfiguration(new ConfigurationBuilder()
                .AddJsonFile(Path.Combine(project.Folder, PreceptSettingsFile.FileName))
                .Build())
            .GetSection<PreceptReqnrollSettings>()
            .ApplyTo(runtime);

        var generator = ConfigurationLoader.GetDefault();
        PreceptSettingsFile.ApplyTo(generator, project.Folder);

        Check.Equal(runtime.FeatureLanguage.Name, generator.FeatureLanguage.Name, "feature language");
        Check.Equal(runtime.AllowRowTests, generator.AllowRowTests, "row tests");
        Check.Equal(
            string.Join(",", runtime.AddNonParallelizableMarkerForTags),
            string.Join(",", generator.AddNonParallelizableMarkerForTags),
            "non-parallelizable tags");
        Check.Equal(runtime.AllowDebugGeneratedFiles, generator.AllowDebugGeneratedFiles, "debug generated files");
        Check.Equal(runtime.DisableFriendlyTestNames, generator.DisableFriendlyTestNames, "friendly test names");

        // Every build-time value above differs from the default, so agreement is not agreement on
        // having read nothing.
        CheckDiffersFromDefault(generator);
    }

    [Test("The generator leaves a project with no file, or no section, as it is")]
    [TestCase(new object?[] { null }, DisplayName = "no precept.json")]
    [TestCase("{ \"Web\": { \"Headless\": true } }", DisplayName = "no Reqnroll section")]
    [TestCase("{ \"Reqnroll\": null }", DisplayName = "an empty section")]
    public void GeneratorIgnoresAbsentSection(string? json)
    {
        using var project = new Project(json);

        var configuration = ConfigurationLoader.GetDefault();
        PreceptSettingsFile.ApplyTo(configuration, project.Folder);

        CheckSame(ConfigurationLoader.GetDefault(), configuration);
    }

    [Test("A precept.json that is not JSON fails the build, naming the file")]
    public void GeneratorRejectsBrokenFile()
    {
        using var project = new Project("{ \"Reqnroll\": { \"AllowRowTests\": ");

        var error = Check.Throws<InvalidOperationException>(
            () => PreceptSettingsFile.ApplyTo(ConfigurationLoader.GetDefault(), project.Folder),
            "invalid JSON");

        Check.Contains(PreceptSettingsFile.FileName, error.Message, "names the file");
    }

    [Test("A build-time key of the wrong kind fails the build, naming the key")]
    [TestCase("\"AllowRowTests\": \"yes\"", "Reqnroll:AllowRowTests")]
    [TestCase("\"FeatureLanguage\": 12", "Reqnroll:FeatureLanguage")]
    [TestCase("\"AddNonParallelizableMarkerForTags\": \"serial\"", "Reqnroll:AddNonParallelizableMarkerForTags")]
    public void GeneratorRejectsWrongKind(string key, string named)
    {
        using var project = new Project($"{{ \"Reqnroll\": {{ {key} }} }}");

        var error = Check.Throws<InvalidOperationException>(
            () => PreceptSettingsFile.ApplyTo(ConfigurationLoader.GetDefault(), project.Folder),
            "wrong kind of value");

        Check.Contains(named, error.Message, "names the key");
        Check.Contains(PreceptSettingsFile.FileName, error.Message, "names the file");
    }

    private static void CheckSame(ReqnrollConfiguration expected, ReqnrollConfiguration actual)
    {
        Check.Equal(expected.FeatureLanguage.Name, actual.FeatureLanguage.Name, "feature language");
        Check.Equal(expected.BindingCulture?.Name, actual.BindingCulture?.Name, "binding culture");
        Check.Equal(expected.StopAtFirstError, actual.StopAtFirstError, "stop at first error");
        Check.Equal(expected.MissingOrPendingStepsOutcome, actual.MissingOrPendingStepsOutcome, "missing step outcome");
        Check.Equal(expected.ObsoleteBehavior, actual.ObsoleteBehavior, "obsolete behaviour");
        Check.Equal(expected.TraceSuccessfulSteps, actual.TraceSuccessfulSteps, "trace successful steps");
        Check.Equal(expected.TraceTimings, actual.TraceTimings, "trace timings");
        Check.Equal(expected.MinTracedDuration, actual.MinTracedDuration, "min traced duration");
        Check.Equal(expected.StepDefinitionSkeletonStyle, actual.StepDefinitionSkeletonStyle, "skeleton style");
        Check.Equal(
            string.Join(",", expected.AdditionalStepAssemblies),
            string.Join(",", actual.AdditionalStepAssemblies),
            "binding assemblies");
        Check.Equal(expected.AllowRowTests, actual.AllowRowTests, "row tests");
        Check.Equal(
            string.Join(",", expected.AddNonParallelizableMarkerForTags),
            string.Join(",", actual.AddNonParallelizableMarkerForTags),
            "non-parallelizable tags");
        Check.Equal(expected.AllowDebugGeneratedFiles, actual.AllowDebugGeneratedFiles, "debug generated files");
        Check.Equal(expected.DisableFriendlyTestNames, actual.DisableFriendlyTestNames, "friendly test names");
    }

    private static void CheckDiffersFromDefault(ReqnrollConfiguration configuration)
    {
        var defaults = ConfigurationLoader.GetDefault();

        Check.True(configuration.FeatureLanguage.Name != defaults.FeatureLanguage.Name, "feature language was read");
        Check.True(configuration.AllowRowTests != defaults.AllowRowTests, "row tests were read");
        Check.True(configuration.AddNonParallelizableMarkerForTags.Length > 0, "tags were read");
        Check.True(configuration.AllowDebugGeneratedFiles != defaults.AllowDebugGeneratedFiles, "debug generated files were read");
        Check.True(configuration.DisableFriendlyTestNames != defaults.DisableFriendlyTestNames, "friendly test names were read");
    }

    /// <summary>A throwaway project folder holding one <c>precept.json</c>, or none.</summary>
    private sealed class Project : IDisposable
    {
        public Project(string? preceptJson)
        {
            Folder = Directory.CreateTempSubdirectory("precept-reqnroll-").FullName;

            if (preceptJson is not null)
            {
                File.WriteAllText(Path.Combine(Folder, PreceptSettingsFile.FileName), preceptJson);
            }
        }

        public string Folder { get; }

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }
}

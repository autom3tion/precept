using Microsoft.Extensions.DependencyInjection;

namespace Precept.Files;

/// <summary>
/// How the files module behaves, bound from the <c>Files</c> section of <c>precept.json</c>.
/// </summary>
/// <remarks>
/// Registered by <see cref="PreceptFilesServiceCollectionExtensions.AddPreceptFiles"/>, so a project
/// that has not taken up the module has no file settings to configure and none to get wrong.
/// </remarks>
/// <example>
/// <code>
/// {
///   "Files": { "InferCellTypes": true, "AttachWrittenFiles": true }
/// }
/// </code>
/// </example>
public sealed class PreceptFilesSettings
{
    /// <summary>
    /// Write a cell that arrives as text — every cell of a Gherkin data table does — as the number,
    /// date or boolean it spells, so that <c>| 42 |</c> becomes a numeric cell in a sheet, and a
    /// number in a JSON document, that the system under test can add up. Only an unambiguous
    /// spelling is converted: <c>42</c>, <c>-1.5</c>, <c>true</c>, <c>2026-03-01</c>,
    /// <c>2026-03-01T09:30:00</c>. A value with leading zeros, thousands separators or a local date
    /// format stays text. Applies to the cells of rows; a value set directly is written as the type
    /// it has.
    /// </summary>
    public bool InferCellTypes { get; set; } = true;

    /// <summary>
    /// The field separator CSV files are written and read with, unless a call names one. A comma,
    /// as the name says — but a locale whose decimal separator is the comma exports with a
    /// semicolon, and a suite in one changes this once rather than on every call.
    /// </summary>
    public string CsvDelimiter { get; set; } = ",";

    /// <summary>
    /// Record every file the module writes during a test as an artifact of that test, so it reaches
    /// the TRX, the test explorer and every reporter alongside the screenshots and logs.
    /// </summary>
    public bool AttachWrittenFiles { get; set; } = true;
}

/// <summary>Registers the files module.</summary>
public static class PreceptFilesServiceCollectionExtensions
{
    /// <summary>
    /// Adds Excel, CSV, JSON and XML file handling: workbooks and CSV files written from a data
    /// table, rows appended, files read back as rows, JSON and XML built, queried and changed in
    /// place — every file a test writes landing in its artifact directory and attached to its result.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Overrides applied after the <c>Files</c> section is bound.</param>
    /// <example>
    /// <code>services.AddPreceptFiles();</code>
    /// </example>
    public static IServiceCollection AddPreceptFiles(
        this IServiceCollection services,
        Action<PreceptFilesSettings>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddPreceptSettings<PreceptFilesSettings>(configure: configure);
        return services;
    }
}

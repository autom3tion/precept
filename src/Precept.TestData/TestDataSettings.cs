namespace Precept;

/// <summary>
/// Where the test data lives and how it behaves. Bound from the <c>TestData</c> section of
/// <c>precept.json</c>, like any other Precept settings class.
/// </summary>
/// <remarks>
/// This section configures the module; it does not hold the data itself. Data lives in its own
/// files so that a data set can be replaced per environment without touching run settings, and so a
/// large body of fixtures does not drown the handful of knobs in <c>precept.json</c>.
/// </remarks>
/// <example>
/// <code>
/// {
///   "TestData": {
///     "Files": [ "testdata.json", "vehicles.json" ],
///     "LeaseTimeoutMilliseconds": 60000
///   }
/// }
/// </code>
/// </example>
public sealed class TestDataSettings
{
    /// <summary>
    /// Directory the data files are read from, relative to the test binary unless rooted.
    /// </summary>
    public string Directory { get; set; } = ".";

    /// <summary>
    /// Data files to load, in increasing order of precedence. Each one is optional, and each is
    /// followed by its environment overlay — <c>testdata.json</c> then <c>testdata.staging.json</c>.
    /// </summary>
    public List<string> Files { get; set; } = ["testdata.json"];

    /// <summary>
    /// Load the <c>{file}.{environment}.json</c> overlay beside each file in <see cref="Files"/>.
    /// </summary>
    public bool EnvironmentOverlay { get; set; } = true;

    /// <summary>
    /// How long <see cref="TestData.LeaseAsync{T}"/> waits for a pooled item to come free before
    /// giving up. Overridable per pool.
    /// </summary>
    public int LeaseTimeoutMilliseconds { get; set; } = 30_000;
}

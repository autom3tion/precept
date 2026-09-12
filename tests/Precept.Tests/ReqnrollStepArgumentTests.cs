using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Precept.Reqnroll;
using Reqnroll;

namespace Precept.Tests;

/// <summary>
/// Covers what Precept.Reqnroll does to a step argument on its way into a step definition: with
/// <c>Reqnroll:ExpandTestDataTokens</c> on, test data tokens are expanded, a data table cell by
/// cell; off — the default — or in a run that registered no test data module, nothing happens at all.
/// </summary>
/// <remarks>
/// The expansion is tested on its own rather than through Reqnroll's converter, whose constructor
/// wants a tracer, a binding registry, a context manager and an invoker. Whether the decorator is
/// wired into Reqnroll at all is what the sample's "Test data" feature proves, in a real run.
/// </remarks>
[TestSuite("Reqnroll step arguments")]
[TestCategory("unit")]
public class ReqnrollStepArgumentTests
{
    private static readonly (string Key, string Value) Enabled = ("Reqnroll:ExpandTestDataTokens", "true");

    /// <summary>Enters a test whose services do, or do not, include the test data module.</summary>
    private static IDisposable EnterTest(bool withTestData, params (string Key, string Value)[] settings)
    {
        var services = new ServiceCollection();
        services.AddSingleton(PreceptSettings.FromConfiguration(new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)))
            .Build()));

        if (withTestData)
        {
            services.AddPreceptTestData();
        }

        var context = new PreceptTestContext(
            "test-1",
            "A test",
            "Precept.Tests.ReqnrollStepArgumentTests",
            "Scenario",
            [],
            services.BuildServiceProvider(),
            CancellationToken.None);

        return PreceptTestContext.Enter(context);
    }

    [Test("Off by default: a step argument arrives exactly as it was written")]
    public void OffByDefault()
    {
        using var test = EnterTest(withTestData: true);

        Check.Equal(
            "{{unique}}",
            (string)PreceptStepArgumentTypeConverter.Expand("{{unique}}"),
            "nothing in the section, nothing expanded: the step calls TestData.Resolve itself if it wants a value");
        Check.Equal(
            "{{unique}}",
            (string)PreceptStepArgumentTypeConverter.Expand("{{unique}}"),
            "and the answer is the same the second time, when it comes from the test's own cache");
    }

    [Test("With the setting on, a string argument has its tokens expanded before the step sees it")]
    public void StringIsExpanded()
    {
        using var test = EnterTest(withTestData: true, Enabled);

        var brand = (string)PreceptStepArgumentTypeConverter.Expand("Autotest_{{unique}}");

        Check.True(brand.StartsWith("Autotest_", StringComparison.Ordinal), "the literal text is kept");
        Check.False(brand.Contains("{{", StringComparison.Ordinal), "the token is gone");
        Check.Equal(
            brand,
            (string)PreceptStepArgumentTypeConverter.Expand("Autotest_{{unique}}"),
            "a later step saying the same thing gets the same value: {{unique}} is stable within the test");
    }

    [Test("A data table is expanded cell by cell, headers included")]
    public void TableIsExpanded()
    {
        using var test = EnterTest(withTestData: true, Enabled);

        // The generated code-behind hands over the base Table, not a DataTable; a converter that
        // only recognised the derived type would pass every real table through untouched.
        var table = new Table(["brand", "{{letters:4#column}}"]);
        table.AddRow(["Autotest_{{unique}}", "{{digits:4#code}}"]);
        table.AddRow(["plain", "{{digits:4#code}}"]);

        var expanded = (DataTable)PreceptStepArgumentTypeConverter.Expand(table);

        Check.False(ReferenceEquals(table, expanded), "a table that carried a token is rebuilt");
        Check.Equal(2, expanded.RowCount, "with every row");
        Check.Equal("plain", expanded.Rows[1]["brand"], "a cell without a token is copied as it is");
        Check.False(expanded.Rows[0]["brand"].Contains("{{", StringComparison.Ordinal), "a cell with one is expanded");

        var column = expanded.Header.Last();
        Check.Equal(4, column.Length, "a header is expanded too");
        Check.Equal(expanded.Rows[0][column], expanded.Rows[1][column], "a remembered token agrees across cells");
    }

    [Test("A data table with nothing to expand is passed through as the same instance")]
    public void PlainTableIsUntouched()
    {
        using var test = EnterTest(withTestData: true, Enabled);

        var table = new DataTable(["brand"]);
        table.AddRow(["plain"]);

        Check.True(ReferenceEquals(table, PreceptStepArgumentTypeConverter.Expand(table)), "no token, no rebuild");
    }

    [Test("A backslash keeps the braces literal")]
    public void EscapedBracesStayLiteral()
    {
        using var test = EnterTest(withTestData: true, Enabled);

        Check.Equal(
            "{{unique}} is a token",
            (string)PreceptStepArgumentTypeConverter.Expand(@"\{{unique}} is a token"),
            "the step that is about the template syntax itself still has a way to say so");
    }

    [Test("Arguments pass through untouched when no test data module is registered, whatever the setting says")]
    public void NothingRegisteredMeansNothingChanges()
    {
        using var test = EnterTest(withTestData: false, Enabled);

        Check.Equal(
            "{{unique}}",
            (string)PreceptStepArgumentTypeConverter.Expand("{{unique}}"),
            "no expander, no expansion — and no error either");
        Check.Equal(42, PreceptStepArgumentTypeConverter.Expand(42), "a value that is not text is never touched");
    }
}

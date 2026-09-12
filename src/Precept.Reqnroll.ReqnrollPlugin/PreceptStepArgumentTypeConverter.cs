using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using global::Reqnroll;
using global::Reqnroll.Bindings;
using global::Reqnroll.Bindings.Reflection;

namespace Precept.Reqnroll;

/// <summary>
/// Expands <c>{{token}}</c> placeholders in step arguments before Reqnroll converts them, so a
/// feature file can say <c>"Autotest_{{unique}}"</c> and the step definition receives the generated
/// name.
/// </summary>
/// <remarks>
/// <para>
/// With <c>Reqnroll:ExpandTestDataTokens</c> on, every string argument, doc string and data table
/// cell goes through the run's <see cref="IPreceptTokenExpander"/> — the service
/// <c>Precept.TestData</c> registers. Off, which is the default, or with no test data module
/// registered, arguments pass through untouched and a step resolves what it wants resolved. Doing
/// it here rather than in each step definition is what the setting buys: a step that forgot to
/// call <c>TestData.Resolve</c> would hand the literal token to the system under test, and the first
/// sign would be a record named <c>{{unique}}</c> in a shared environment. A literal <c>{{</c> is
/// written <c>\{{</c>.
/// </para>
/// <para>
/// This decorates Reqnroll's own converter rather than replacing it, so
/// <c>[StepArgumentTransformation]</c> bindings, enum and number parsing and table-to-object
/// conversion behave exactly as they did; they merely see the expanded text.
/// </para>
/// </remarks>
public sealed class PreceptStepArgumentTypeConverter : IStepArgumentTypeConverter
{
    private readonly StepArgumentTypeConverter _inner;

    /// <param name="inner">Reqnroll's converter, which does the converting.</param>
    public PreceptStepArgumentTypeConverter(StepArgumentTypeConverter inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
    }

    /// <inheritdoc />
    public bool CanConvert(object value, IBindingType typeToConvertTo, CultureInfo cultureInfo) =>
        _inner.CanConvert(value, typeToConvertTo, cultureInfo);

    /// <inheritdoc />
    public Task<object> ConvertAsync(object value, IBindingType typeToConvertTo, CultureInfo cultureInfo) =>
        _inner.ConvertAsync(Expand(value), typeToConvertTo, cultureInfo);

    /// <summary>
    /// The expansion on its own: strings and data tables go through the running test's expander;
    /// anything else — and everything, outside a test or with no expander registered — comes back
    /// as it went in.
    /// </summary>
    internal static object Expand(object value)
    {
        if (PreceptTestContext.Current is not { } test ||
            test.Services.GetService<IPreceptTokenExpander>() is not { } expander ||
            !IsEnabled(test))
        {
            return value;
        }

        // The generated code-behind builds a step's table as the base Table, not a DataTable, which
        // is why the base type is what is matched here.
        return value switch
        {
            string text => expander.Expand(text),
            Table table => Expand(table, expander),
            _ => value,
        };
    }

    /// <summary>
    /// Whether <c>Reqnroll:ExpandTestDataTokens</c> is on for this test. Read once per test and kept
    /// in its property bag: binding the section costs more than a step argument should, and a
    /// scenario has many.
    /// </summary>
    private static bool IsEnabled(PreceptTestContext test)
    {
        const string Slot = "precept.reqnroll.expandTestDataTokens";

        if (test.Get<bool?>(Slot) is { } known)
        {
            return known;
        }

        var enabled = PreceptRuntimePlugin.ReadSettings(test.Services)?.ExpandTestDataTokens ?? false;
        test.Set(Slot, enabled);
        return enabled;
    }

    private static Table Expand(Table table, IPreceptTokenExpander expander)
    {
        // A table with nothing to expand goes back as the same instance; rebuilding it would be work
        // for nothing, and the common table carries no token at all.
        if (!table.Header.Concat(table.Rows.SelectMany(row => row.Values))
                .Any(cell => cell.Contains("{{", StringComparison.Ordinal)))
        {
            return table;
        }

        var expanded = new DataTable([.. table.Header.Select(expander.Expand)]);

        foreach (var row in table.Rows)
        {
            expanded.AddRow([.. row.Values.Select(expander.Expand)]);
        }

        return expanded;
    }
}

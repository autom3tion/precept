using Precept.Assertions;

namespace Precept.Files;

/// <summary>
/// What a sheet, a CSV file and a JSON array have in common: a header and rows under it. The row
/// assertions are written once against this, and each format's public assertions hand their
/// subject over — a <c>Subject&lt;ExcelSheet&gt;</c> is not a <c>Subject&lt;ITable&gt;</c>, so
/// the public entry points have to be per type, but the sentences and the failure text are one.
/// </summary>
internal interface ITable
{
    /// <summary>How the table is named in a failure: the sheet, the file, the array.</summary>
    string Description { get; }

    IReadOnlyList<string> Columns { get; }

    int RowCount { get; }

    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows();
}

/// <summary>The row assertions, shared by every <see cref="ITable"/>.</summary>
internal static class TableAssertions
{
    public static Task HaveRowCount<T>(Subject<T> subject, int expected)
        where T : ITable =>
        subject.ExpectAsync(Expectation.For<T>(
            $"have {expected} row(s)",
            table => table.RowCount == expected,
            table => $"{table.RowCount}"));

    public static Task HaveColumns<T>(Subject<T> subject, string[] columns)
        where T : ITable =>
        subject.ExpectAsync(Expectation.For<T>(
            $"have the columns {Describe(columns)}",
            table => columns.All(column => table.Columns.Any(actual => RowSource.SameColumn(actual, column))),
            table => $"the columns {Describe(table.Columns)}"));

    public static Task ContainRows<T>(Subject<T> subject, List<Row> expected)
        where T : ITable
    {
        var description = expected.Count == 1
            ? $"contain a row with {Describe(expected[0])}"
            : $"contain {expected.Count} rows";

        return subject.ExpectAsync(new Expectation<T>(description, (table, context) =>
        {
            var rows = table.Rows();
            var missing = expected.Where(row => !rows.Any(actual => Matches(actual, row))).ToArray();

            if ((missing.Length == 0) != context.IsNegated)
            {
                return new ValueTask<AssertionOutcome>(AssertionOutcome.Satisfied);
            }

            var actual = context.IsNegated
                ? "it did"
                : missing.Length == expected.Count && expected.Count > 1
                    ? "none of them"
                    : $"no row with {string.Join("; ", missing.Select(Describe))}";

            var detail = $"{table.Description} has {rows.Count} row(s) with columns {Describe(table.Columns)}." +
                         (rows.Count > 0 ? Environment.NewLine + Render(rows) : string.Empty);

            return new ValueTask<AssertionOutcome>(AssertionOutcome.Failed(actual, detail));
        }));
    }

    private static bool Matches(IReadOnlyDictionary<string, object?> actual, Row expected) =>
        expected.Cells.All(cell =>
            actual.Keys.FirstOrDefault(column => RowSource.SameColumn(column, cell.Key)) is { } column
            && RowSource.Same(cell.Value, actual[column]));

    private static string Describe(Row row) =>
        string.Join(", ", row.Cells.Select(cell => $"{cell.Key} = \"{RowSource.Text(cell.Value)}\""));

    public static string Describe(IEnumerable<string> names) =>
        $"[{string.Join(", ", names.Select(name => $"\"{name}\""))}]";

    /// <summary>The first rows, as the lines a failure needs to show what was there.</summary>
    private static string Render(IReadOnlyList<IReadOnlyDictionary<string, object?>> rows) =>
        string.Join(Environment.NewLine, rows.Take(20).Select((row, index) =>
            $"  {index + 1}: {string.Join(", ", row.Select(cell => $"{cell.Key} = \"{RowSource.Text(cell.Value)}\""))}"))
        + (rows.Count > 20 ? $"{Environment.NewLine}  … and {rows.Count - 20} more" : string.Empty);
}

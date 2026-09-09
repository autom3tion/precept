using Precept.Assertions;

namespace Precept.Files;

/// <summary>
/// Assertions over a workbook and a sheet:
/// <c>await Assert.That(sheet).ToContainRowsAsync(table.Rows)</c>.
/// </summary>
/// <remarks>
/// Cells are compared the way a data table compares them, by the text each would show, so a number
/// the sheet holds as <c>3</c> matches the <c>| 3 |</c> a scenario wrote and a date matches its ISO
/// spelling. Column names match loosely, as everywhere in the module.
/// </remarks>
/// <example>
/// <code>
/// var export = Excel.Open("export.xlsx");
///
/// await Assert.That(export).ToHaveSheetAsync("Clients");
/// await Assert.That(export.Sheet("Clients")).ToHaveColumnsAsync("Id", "Name", "Email");
/// await Assert.That(export.Sheet("Clients")).ToHaveRowCountAsync(3);
/// await Assert.That(export.Sheet("Clients")).ToContainRowAsync(new { Name = "Acme", Email = "acme@example.test" });
/// await Assert.That(export.Sheet("Clients")).ToContainRowsAsync(table.Rows);
/// </code>
/// </example>
public static class ExcelAssertions
{
    /// <summary>Expects the workbook to have a sheet of that name.</summary>
    public static Task ToHaveSheetAsync(this Subject<ExcelWorkbook> subject, string name)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<ExcelWorkbook>(
            $"have a sheet named \"{name}\"",
            workbook => workbook.HasSheet(name),
            workbook => $"the sheets {Describe(workbook.SheetNames)}"));
    }

    /// <summary>Expects exactly that many rows below the header.</summary>
    public static Task ToHaveRowCountAsync(this Subject<ExcelSheet> subject, int expected)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<ExcelSheet>(
            $"have {expected} row(s)",
            sheet => sheet.RowCount == expected,
            sheet => $"{sheet.RowCount}"));
    }

    /// <summary>Expects the header to include every one of <paramref name="columns"/>, in any order.</summary>
    public static Task ToHaveColumnsAsync(this Subject<ExcelSheet> subject, params string[] columns)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(columns);

        return subject.ExpectAsync(Expectation.For<ExcelSheet>(
            $"have the columns {Describe(columns)}",
            sheet => columns.All(column => sheet.Columns.Any(actual => RowSource.SameColumn(actual, column))),
            sheet => $"the columns {Describe(sheet.Columns)}"));
    }

    /// <summary>
    /// Expects some row to carry every cell of <paramref name="expected"/> — a dictionary, or an
    /// object whose properties are the columns, an anonymous one usually. Columns it does not name
    /// are not compared.
    /// </summary>
    public static Task ToContainRowAsync(this Subject<ExcelSheet> subject, object expected)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(expected);

        return subject.ContainRows([RowSource.FromObject(expected)]);
    }

    /// <summary>
    /// Expects every one of <paramref name="expected"/> to be present as a row — the assertion a
    /// <c>Then the export should contain:</c> step with a data table makes, with <c>table.Rows</c>
    /// as the argument. Rows the sheet has beyond those are allowed; pair it with
    /// <see cref="ToHaveRowCountAsync"/> when they are not.
    /// </summary>
    public static Task ToContainRowsAsync<T>(this Subject<ExcelSheet> subject, IEnumerable<T> expected)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ContainRows(RowSource.From(expected));
    }

    /// <summary>Expects the cell at <paramref name="address"/> — <c>"B2"</c> — to show <paramref name="expected"/>.</summary>
    public static Task ToHaveValueAsync(this Subject<ExcelSheet> subject, string address, object? expected)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<ExcelSheet>(
            $"have {RowSource.Text(expected)} at {address}",
            sheet => RowSource.Same(expected, sheet.Value(address)),
            sheet => RowSource.Text(sheet.Value(address)) is { Length: > 0 } text ? $"\"{text}\"" : "a blank cell"));
    }

    private static Task ContainRows(this Subject<ExcelSheet> subject, List<Row> expected)
    {
        var description = expected.Count == 1
            ? $"contain a row with {Describe(expected[0])}"
            : $"contain {expected.Count} rows";

        return subject.ExpectAsync(new Expectation<ExcelSheet>(description, (sheet, context) =>
        {
            var rows = sheet.Rows();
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

            var detail = $"Sheet '{sheet.Name}' has {rows.Count} row(s) with columns {Describe(sheet.Columns)}." +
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

    private static string Describe(IEnumerable<string> names) =>
        $"[{string.Join(", ", names.Select(name => $"\"{name}\""))}]";

    /// <summary>The first rows of the sheet, as the lines a failure needs to show what was there.</summary>
    private static string Render(IReadOnlyList<IReadOnlyDictionary<string, object?>> rows) =>
        string.Join(Environment.NewLine, rows.Take(20).Select((row, index) =>
            $"  {index + 1}: {string.Join(", ", row.Select(cell => $"{cell.Key} = \"{RowSource.Text(cell.Value)}\""))}"))
        + (rows.Count > 20 ? $"{Environment.NewLine}  … and {rows.Count - 20} more" : string.Empty);
}

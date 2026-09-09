using Precept.Assertions;

namespace Precept.Files;

/// <summary>
/// Assertions over a CSV file: <c>await Assert.That(csv).ToContainRowsAsync(table.Rows)</c>. The
/// same sentences as a sheet's, compared the same way — by the text of each cell, with column
/// names matched loosely.
/// </summary>
public static class CsvAssertions
{
    /// <summary>Expects exactly that many rows below the header.</summary>
    public static Task ToHaveRowCountAsync(this Subject<CsvFile> subject, int expected)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return TableAssertions.HaveRowCount(subject, expected);
    }

    /// <summary>Expects the header to include every one of <paramref name="columns"/>, in any order.</summary>
    public static Task ToHaveColumnsAsync(this Subject<CsvFile> subject, params string[] columns)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(columns);

        return TableAssertions.HaveColumns(subject, columns);
    }

    /// <summary>
    /// Expects some row to carry every cell of <paramref name="expected"/> — a dictionary, or an
    /// object whose properties are the columns. Columns it does not name are not compared.
    /// </summary>
    public static Task ToContainRowAsync(this Subject<CsvFile> subject, object expected)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(expected);

        return TableAssertions.ContainRows(subject, [RowSource.FromObject(expected)]);
    }

    /// <summary>
    /// Expects every one of <paramref name="expected"/> to be present as a row. Rows the file has
    /// beyond those are allowed; pair it with <see cref="ToHaveRowCountAsync"/> when they are not.
    /// </summary>
    public static Task ToContainRowsAsync<T>(this Subject<CsvFile> subject, IEnumerable<T> expected)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return TableAssertions.ContainRows(subject, RowSource.From(expected));
    }
}

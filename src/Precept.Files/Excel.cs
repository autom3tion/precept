using ClosedXML.Excel;

namespace Precept.Files;

/// <summary>
/// Excel workbooks for tests: one written from a data table for the system under test to import,
/// one it exported read back as rows, one it already has with a row appended.
/// </summary>
/// <remarks>
/// <para>
/// Rows are anything dictionary-shaped — a Reqnroll <c>table.Rows</c>, a <c>Db.QueryAsync</c> result,
/// a list of dictionaries — or a list of objects, one column per property. A bare file name is
/// written into the running test's artifact directory and attached to its result; a file is read
/// from there first and then from beside the test binary.
/// </para>
/// <para>
/// The workbook and every sheet expose the ClosedXML object underneath, so formatting, formulas and
/// anything else this type does not name are one property away.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// [When("the clients are imported from a spreadsheet")]
/// public async Task ImportClients(DataTable table)
/// {
///     var path = await Excel.WriteAsync("clients.xlsx", table.Rows, sheet: "Clients");
///     await (await Browser.PageAsync()).SetInputFilesAsync("input[type=file]", path);
/// }
///
/// [Then("the export should contain")]
/// public async Task ExportContains(DataTable table)
/// {
///     var export = Excel.Open("export.xlsx").Sheet("Clients");
///     await Assert.That(export).ToContainRowsAsync(table.Rows);
/// }
/// </code>
/// </example>
public static class Excel
{
    /// <summary>A new, empty workbook. Inside a test it is disposed when the test ends.</summary>
    public static ExcelWorkbook New() => Track(new ExcelWorkbook(new XLWorkbook(), path: null));

    /// <summary>
    /// Opens an existing workbook. A relative <paramref name="path"/> is looked for in the running
    /// test's artifact directory, then beside the test binary, then in the current directory.
    /// </summary>
    /// <exception cref="FileNotFoundException">None of those places has it.</exception>
    public static ExcelWorkbook Open(string path)
    {
        FileLocations.EnsureRegistered();
        var resolved = FileLocations.ForReading(path);
        return Track(new ExcelWorkbook(new XLWorkbook(resolved), resolved));
    }

    /// <summary>Opens a workbook from a stream — a download, an API response body.</summary>
    public static ExcelWorkbook Open(Stream content)
    {
        ArgumentNullException.ThrowIfNull(content);
        FileLocations.EnsureRegistered();

        return Track(new ExcelWorkbook(new XLWorkbook(content), path: null));
    }

    /// <summary>Opens a workbook from its bytes.</summary>
    public static ExcelWorkbook Open(ReadOnlyMemory<byte> content)
    {
        using var stream = new MemoryStream(content.ToArray());
        return Open(stream);
    }

    /// <summary>
    /// Writes rows to a new workbook with one sheet and returns the path. The columns are the keys
    /// of dictionary-shaped rows — a Reqnroll <c>table.Rows</c>, a query result — in the order they
    /// were first seen, or the public properties of objects, in declaration order.
    /// </summary>
    /// <param name="fileName">Where to write, relative to the running test's artifact directory unless rooted.</param>
    /// <param name="rows">The rows.</param>
    /// <param name="sheet">The sheet's name.</param>
    public static async Task<string> WriteAsync<T>(
        string fileName,
        IEnumerable<T> rows,
        string sheet = ExcelWorkbook.DefaultSheetName)
    {
        using var workbook = New();
        workbook.Sheet(sheet).AddRows(rows);
        return await workbook.SaveAsync(fileName).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads a sheet as rows, the first row as the column names. Cells come back typed: a number as a
    /// <see cref="double"/>, a date as a <see cref="DateTime"/>, a blank as <see langword="null"/>.
    /// </summary>
    /// <param name="path">The workbook, resolved as <see cref="Open(string)"/> resolves it.</param>
    /// <param name="sheet">The sheet, or the first one when omitted.</param>
    public static IReadOnlyList<IReadOnlyDictionary<string, object?>> Read(string path, string? sheet = null)
    {
        using var workbook = Open(path);
        return workbook.Sheet(sheet).Rows();
    }

    /// <summary>Reads a sheet as objects, columns matched to properties by name.</summary>
    public static IReadOnlyList<T> Read<T>(string path, string? sheet = null)
        where T : new()
    {
        using var workbook = Open(path);
        return workbook.Sheet(sheet).Rows<T>();
    }

    private static ExcelWorkbook Track(ExcelWorkbook workbook)
    {
        PreceptTestContext.Current?.RegisterForDisposal(workbook);
        return workbook;
    }
}

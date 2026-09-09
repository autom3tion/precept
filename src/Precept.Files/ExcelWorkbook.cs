using ClosedXML.Excel;

namespace Precept.Files;

/// <summary>
/// A workbook — new, opened from a file, or opened from a download — and its sheets.
/// </summary>
/// <remarks>
/// <see cref="Workbook"/> is the ClosedXML <see cref="IXLWorkbook"/> underneath, for everything this
/// type does not name: named ranges, styles, formulas, protection.
/// </remarks>
public sealed class ExcelWorkbook : IDisposable
{
    internal const string DefaultSheetName = "Sheet1";

    private bool _disposed;

    internal ExcelWorkbook(XLWorkbook workbook, string? path)
    {
        FileLocations.EnsureRegistered();

        Workbook = workbook;
        Path = path;
    }

    /// <summary>The ClosedXML workbook, for anything this type does not offer.</summary>
    public IXLWorkbook Workbook { get; }

    /// <summary>Where the workbook was opened from or last saved to, or <see langword="null"/> for one never on disk.</summary>
    public string? Path { get; private set; }

    /// <summary>The sheets' names, in workbook order.</summary>
    public IReadOnlyList<string> SheetNames => [.. Workbook.Worksheets.Select(sheet => sheet.Name)];

    /// <summary>Whether a sheet of that name exists. Excel sheet names are not case-sensitive, and neither is this.</summary>
    public bool HasSheet(string name) => Workbook.Worksheets.Contains(name);

    /// <summary>
    /// The named sheet, created empty if the workbook has no such sheet. With no name, the first
    /// sheet — created as <c>Sheet1</c> in an empty workbook.
    /// </summary>
    public ExcelSheet Sheet(string? name = null)
    {
        if (name is null)
        {
            var first = Workbook.Worksheets.FirstOrDefault() ?? Workbook.Worksheets.Add(DefaultSheetName);
            return new ExcelSheet(this, first);
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return new ExcelSheet(this, Workbook.Worksheets.TryGetWorksheet(name, out var existing)
            ? existing
            : Workbook.Worksheets.Add(name));
    }

    /// <summary>Every sheet, in workbook order.</summary>
    public IReadOnlyList<ExcelSheet> Sheets => [.. Workbook.Worksheets.Select(sheet => new ExcelSheet(this, sheet))];

    /// <summary>
    /// Saves the workbook and returns the path. A relative <paramref name="fileName"/> lands in the
    /// running test's artifact directory, where the file is attached to the test's result; with no
    /// name, the workbook is saved back where it was opened from.
    /// </summary>
    /// <param name="fileName">Where to write, or <see langword="null"/> for <see cref="Path"/>.</param>
    /// <param name="description">How the attachment is labelled in reports. Defaults to the file name.</param>
    /// <exception cref="InvalidOperationException">No name was given and the workbook has never been on disk.</exception>
    public Task<string> SaveAsync(string? fileName = null, string? description = null)
    {
        var target = fileName is null
            ? Path ?? throw new InvalidOperationException(
                "This workbook was not opened from a file, so SaveAsync needs a file name to write it to.")
            : FileLocations.ForWriting(fileName);

        Workbook.SaveAs(target);
        Path = target;

        FileLocations.Written(target, description ?? System.IO.Path.GetFileName(target));
        return Task.FromResult(target);
    }

    /// <summary>The workbook as <c>.xlsx</c> bytes, for a request body that never needs a file on disk.</summary>
    public byte[] ToBytes()
    {
        using var stream = new MemoryStream();
        Workbook.SaveAs(stream);
        return stream.ToArray();
    }

    /// <summary>
    /// Releases the workbook. Safe to call twice: a workbook opened inside a test is disposed by
    /// the test as well as by the <c>using</c> that opened it.
    /// </summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            Workbook.Dispose();
        }
    }

    /// <inheritdoc />
    public override string ToString() => Path ?? $"workbook with {Workbook.Worksheets.Count} sheet(s)";
}

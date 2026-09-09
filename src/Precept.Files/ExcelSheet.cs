using ClosedXML.Excel;

namespace Precept.Files;

/// <summary>
/// One sheet of a workbook: rows added under its header, rows read back by column name.
/// </summary>
/// <remarks>
/// <para>
/// The first row is the header. Adding rows to an empty sheet writes one from the rows' keys;
/// adding to a sheet that has one places each value under the column of the same name, and a key
/// the header does not have becomes a new column on the right — which is how a row is appended to
/// a sheet the system under test produced without the test knowing its column order.
/// </para>
/// <para>
/// Column names match loosely: <c>First name</c>, <c>first_name</c> and <c>FirstName</c> are one
/// column, so a Gherkin table can name a column the way a person would and a property the way C#
/// does.
/// </para>
/// </remarks>
public sealed class ExcelSheet : ITable
{
    private readonly ExcelWorkbook _workbook;
    private readonly bool _inferCellTypes;

    internal ExcelSheet(ExcelWorkbook workbook, IXLWorksheet worksheet)
    {
        _workbook = workbook;
        _inferCellTypes = FileLocations.Settings().InferCellTypes;
        Worksheet = worksheet;
    }

    /// <summary>The ClosedXML worksheet, for anything this type does not offer.</summary>
    public IXLWorksheet Worksheet { get; }

    /// <summary>The sheet's name.</summary>
    public string Name => Worksheet.Name;

    /// <summary>The column names, from the first row. Empty for an empty sheet.</summary>
    public IReadOnlyList<string> Columns
    {
        get
        {
            var last = Worksheet.LastColumnUsed()?.ColumnNumber() ?? 0;

            if (last == 0 || Worksheet.LastRowUsed() is null)
            {
                return [];
            }

            return [.. Enumerable.Range(1, last).Select(ColumnName)];
        }
    }

    /// <summary>How many rows the sheet has below its header.</summary>
    public int RowCount => Math.Max(0, (Worksheet.LastRowUsed()?.RowNumber() ?? 0) - 1);

    /// <summary>
    /// Writes the header row of an empty sheet, fixing the columns and their order before any rows
    /// arrive — for a file whose importer wants columns the rows do not all carry.
    /// </summary>
    /// <exception cref="InvalidOperationException">The sheet already has a header.</exception>
    public ExcelSheet Header(params string[] columns)
    {
        ArgumentNullException.ThrowIfNull(columns);

        if (Worksheet.LastRowUsed() is not null)
        {
            throw new InvalidOperationException(
                $"Sheet '{Name}' already has a header ({string.Join(", ", Columns)}). " +
                "Header() lays out an empty sheet; rows added to this one go under the columns it has.");
        }

        WriteHeader(columns);
        return this;
    }

    /// <summary>
    /// Adds rows under the header, one per item. Anything dictionary-shaped is read by its keys — a
    /// Reqnroll <c>table.Rows</c>, a <c>Db.QueryAsync</c> result, a list of dictionaries — and
    /// anything else by its public properties, one column each.
    /// </summary>
    public ExcelSheet AddRows<T>(IEnumerable<T> rows) => Add(RowSource.From(rows));

    /// <summary>
    /// Adds one row: a dictionary, or an object whose properties are the columns — an anonymous
    /// object is the shortest way to write one. A single value is a one-cell positional row.
    /// </summary>
    public ExcelSheet AddRow(object row)
    {
        ArgumentNullException.ThrowIfNull(row);

        return RowSource.IsScalar(row.GetType())
            ? AddRow([row])
            : Add([RowSource.FromObject(row)]);
    }

    /// <summary>
    /// Adds one row of positional cells, left to right, in the next row below the header —
    /// row 1 stays the header, blank if the sheet has none.
    /// </summary>
    public ExcelSheet AddRow(params object?[] cells)
    {
        ArgumentNullException.ThrowIfNull(cells);

        var next = (Worksheet.LastRowUsed()?.RowNumber() ?? 1) + 1;

        for (var i = 0; i < cells.Length; i++)
        {
            Write(Worksheet.Cell(next, i + 1), cells[i]);
        }

        return this;
    }

    /// <summary>
    /// Every row below the header as a case-insensitive column/value map, cells typed as the sheet
    /// holds them: a number as a <see cref="double"/>, a date as a <see cref="DateTime"/>, a blank
    /// as <see langword="null"/>.
    /// </summary>
    public IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows()
    {
        var columns = Columns;
        var last = Worksheet.LastRowUsed()?.RowNumber() ?? 0;
        var rows = new List<IReadOnlyDictionary<string, object?>>();

        for (var r = 2; r <= last; r++)
        {
            var row = new Dictionary<string, object?>(columns.Count, StringComparer.OrdinalIgnoreCase);

            for (var c = 0; c < columns.Count; c++)
            {
                row[columns[c]] = Read(Worksheet.Cell(r, c + 1));
            }

            rows.Add(row);
        }

        return rows;
    }

    /// <summary>Every row below the header as a <typeparamref name="T"/>, columns matched to properties by name.</summary>
    public IReadOnlyList<T> Rows<T>()
        where T : new()
    {
        var properties = typeof(T).GetProperties()
            .Where(property => property.SetMethod is { IsPublic: true })
            .ToArray();

        return [.. Rows().Select(row =>
        {
            var item = new T();

            foreach (var property in properties)
            {
                var column = row.Keys.FirstOrDefault(key => RowSource.SameColumn(key, property.Name));

                if (column is not null)
                {
                    property.SetValue(item, RowSource.ConvertTo(row[column], property.PropertyType));
                }
            }

            return item;
        })];
    }

    /// <summary>The value of one cell by address — <c>"B2"</c> — typed as <see cref="Rows()"/> types it.</summary>
    public object? Value(string address) => Read(Worksheet.Cell(address));

    /// <summary>The value of one cell by position, 1-based, typed as <see cref="Rows()"/> types it.</summary>
    public object? Value(int row, int column) => Read(Worksheet.Cell(row, column));

    /// <summary>Saves the workbook this sheet belongs to; see <see cref="ExcelWorkbook.SaveAsync"/>.</summary>
    public Task<string> SaveAsync(string? fileName = null, string? description = null) =>
        _workbook.SaveAsync(fileName, description);

    /// <inheritdoc />
    public override string ToString() => $"sheet '{Name}' of {_workbook}";

    string ITable.Description => $"Sheet '{Name}'";

    private ExcelSheet Add(List<Row> rows)
    {
        if (rows.Count == 0)
        {
            return this;
        }

        var columns = new List<string>(Columns);

        if (columns.Count == 0)
        {
            columns.AddRange(rows
                .SelectMany(row => row.Cells.Select(cell => cell.Key))
                .Distinct(StringComparer.OrdinalIgnoreCase));

            WriteHeader(columns);
        }

        var next = (Worksheet.LastRowUsed()?.RowNumber() ?? 1) + 1;

        foreach (var row in rows)
        {
            foreach (var (key, value) in row.Cells)
            {
                var index = columns.FindIndex(column => RowSource.SameColumn(column, key));

                if (index < 0)
                {
                    columns.Add(key);
                    index = columns.Count - 1;
                    Write(Worksheet.Cell(1, index + 1), key);
                }

                Write(Worksheet.Cell(next, index + 1), value);
            }

            next++;
        }

        return this;
    }

    private void WriteHeader(IReadOnlyList<string> columns)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            var cell = Worksheet.Cell(1, i + 1);
            cell.Value = columns[i];
            cell.Style.Font.Bold = true;
        }
    }

    /// <summary>A column's name from its header cell, or its letter when the header is blank there.</summary>
    private string ColumnName(int column)
    {
        var header = Worksheet.Cell(1, column);
        var name = header.Value.IsBlank ? string.Empty : RowSource.Text(Read(header));
        return name.Length == 0 ? header.WorksheetColumn().ColumnLetter() : name;
    }

    private void Write(IXLCell cell, object? value)
    {
        if (value is string text && _inferCellTypes)
        {
            value = RowSource.Infer(text);
        }

        switch (value)
        {
            case null:
                cell.Value = Blank.Value;
                break;
            case bool flag:
                cell.Value = flag;
                break;
            case string s:
                cell.Value = s;
                break;
            case DateTime date:
                cell.Value = date;
                cell.Style.DateFormat.Format = date.TimeOfDay == TimeSpan.Zero ? "yyyy-mm-dd" : "yyyy-mm-dd hh:mm:ss";
                break;
            case DateTimeOffset offset:
                Write(cell, offset.DateTime);
                break;
            case DateOnly day:
                Write(cell, day.ToDateTime(TimeOnly.MinValue));
                break;
            case TimeOnly time:
                cell.Value = time.ToTimeSpan();
                break;
            case TimeSpan span:
                cell.Value = span;
                break;
            case int or long or short or byte or sbyte or ushort or uint or ulong:
                cell.Value = Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
                break;
            case double number:
                cell.Value = number;
                break;
            case float number:
                cell.Value = number;
                break;
            case decimal number:
                cell.Value = number;
                break;
            default:
                cell.Value = RowSource.Text(value);
                break;
        }
    }

    private static object? Read(IXLCell cell)
    {
        var value = cell.Value;

        return value.Type switch
        {
            XLDataType.Blank => null,
            XLDataType.Boolean => value.GetBoolean(),
            XLDataType.Number => value.GetNumber(),
            XLDataType.Text => value.GetText(),
            XLDataType.DateTime => value.GetDateTime(),
            XLDataType.TimeSpan => value.GetTimeSpan(),
            XLDataType.Error => value.GetError().ToString(),
            _ => value.ToString(),
        };
    }
}

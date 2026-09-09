using System.Text;

namespace Precept.Files;

/// <summary>
/// One CSV file: a header, rows added under it by column name, rows read back the same way.
/// </summary>
/// <remarks>
/// The model is the one a sheet has. The first record is the header; rows added to an empty file
/// write one from their keys, rows added to a file that has one go under the column of the same
/// name — loosely matched, so <c>First name</c>, <c>first_name</c> and <c>FirstName</c> are one
/// column — and a key the header lacks becomes a new column on the right. Every cell is text; a
/// value written is its text, and <see cref="Rows{T}"/> converts on the way back into a property.
/// </remarks>
public sealed class CsvFile : ITable
{
    private readonly List<string> _columns = [];
    private readonly List<List<string>> _rows = [];

    internal CsvFile(string delimiter, string? path)
    {
        FileLocations.EnsureRegistered();

        Delimiter = delimiter;
        Path = path;
    }

    /// <summary>The field separator this file is read and written with.</summary>
    public string Delimiter { get; }

    /// <summary>Where the file was opened from or last saved to, or <see langword="null"/> for one never on disk.</summary>
    public string? Path { get; private set; }

    /// <summary>
    /// The column names, from the first record — plus one named by position for every cell a
    /// ragged row has past the header. Empty for an empty file.
    /// </summary>
    public IReadOnlyList<string> Columns => [.. Enumerable.Range(0, Width).Select(ColumnName)];

    /// <summary>How many rows the file has below its header.</summary>
    public int RowCount => _rows.Count;

    /// <summary>Writes the header of an empty file, fixing the columns and their order before any rows arrive.</summary>
    /// <exception cref="InvalidOperationException">The file already has a header.</exception>
    public CsvFile Header(params string[] columns)
    {
        ArgumentNullException.ThrowIfNull(columns);

        if (_columns.Count > 0)
        {
            throw new InvalidOperationException(
                $"The file already has a header ({string.Join(", ", _columns)}). " +
                "Header() lays out an empty file; rows added to this one go under the columns it has.");
        }

        _columns.AddRange(columns);
        return this;
    }

    /// <summary>
    /// Adds rows under the header, one per item. Anything dictionary-shaped is read by its keys — a
    /// Reqnroll <c>table.Rows</c>, a <c>Db.QueryAsync</c> result, a list of dictionaries — and
    /// anything else by its public properties, one column each.
    /// </summary>
    public CsvFile AddRows<T>(IEnumerable<T> rows) => Add(RowSource.From(rows));

    /// <summary>
    /// Adds one row: a dictionary, or an object whose properties are the columns — an anonymous
    /// object is the shortest way to write one. A single value is a one-cell positional row.
    /// </summary>
    public CsvFile AddRow(object row)
    {
        ArgumentNullException.ThrowIfNull(row);

        return RowSource.IsScalar(row.GetType())
            ? AddRow([row])
            : Add([RowSource.FromObject(row)]);
    }

    /// <summary>Adds one row of positional cells, left to right, whatever the header says.</summary>
    public CsvFile AddRow(params object?[] cells)
    {
        ArgumentNullException.ThrowIfNull(cells);

        _rows.Add([.. cells.Select(RowSource.Text)]);
        return this;
    }

    /// <summary>Every row below the header as a case-insensitive column/value map, every cell as text.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, string>> Rows() =>
        [.. _rows.Select(row =>
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < Width; i++)
            {
                map[ColumnName(i)] = i < row.Count ? row[i] : string.Empty;
            }

            return (IReadOnlyDictionary<string, string>)map;
        })];

    /// <summary>Every row below the header as a <typeparamref name="T"/>, columns matched to properties by name and converted to their types.</summary>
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

    /// <summary>The file as text: the header, then the rows, RFC 4180 quoting, CRLF line ends.</summary>
    public string ToText()
    {
        var text = new StringBuilder();
        text.Append(string.Join(Delimiter, Enumerable.Range(0, Width).Select(i => Quote(ColumnName(i))))).Append("\r\n");

        foreach (var row in _rows)
        {
            text.Append(string.Join(Delimiter, Enumerable.Range(0, Width).Select(i => Quote(i < row.Count ? row[i] : string.Empty)))).Append("\r\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Saves the file and returns the path. A relative <paramref name="fileName"/> lands in the
    /// running test's artifact directory, where the file is attached to the test's result; with no
    /// name, the file is saved back where it was opened from.
    /// </summary>
    /// <param name="fileName">Where to write, or <see langword="null"/> for <see cref="Path"/>.</param>
    /// <param name="description">How the attachment is labelled in reports. Defaults to the file name.</param>
    /// <exception cref="InvalidOperationException">No name was given and the file has never been on disk.</exception>
    public async Task<string> SaveAsync(string? fileName = null, string? description = null)
    {
        var target = fileName is null
            ? Path ?? throw new InvalidOperationException(
                "This file was not opened from disk, so SaveAsync needs a file name to write it to.")
            : FileLocations.ForWriting(fileName);

        var token = PreceptTestContext.Current?.CancellationToken ?? CancellationToken.None;
        await File.WriteAllTextAsync(target, ToText(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), token).ConfigureAwait(false);
        Path = target;

        FileLocations.Written(target, description ?? System.IO.Path.GetFileName(target));
        return target;
    }

    /// <inheritdoc />
    public override string ToString() => Path ?? $"CSV with {_rows.Count} row(s)";

    string ITable.Description => Path is null ? "The CSV" : $"'{System.IO.Path.GetFileName(Path)}'";

    IReadOnlyList<IReadOnlyDictionary<string, object?>> ITable.Rows() =>
        [.. Rows().Select(row => (IReadOnlyDictionary<string, object?>)row.ToDictionary(
            cell => cell.Key, cell => (object?)cell.Value, StringComparer.OrdinalIgnoreCase))];

    /// <summary>Reads text into an empty file: the first record is the header, the rest the rows.</summary>
    internal void Load(string text)
    {
        var records = CsvText.Parse(text, Delimiter);

        if (records.Count == 0)
        {
            return;
        }

        _columns.AddRange(records[0]);
        _rows.AddRange(records.Skip(1));
    }

    /// <summary>The widest of the header and the rows: a ragged file is read at its full width.</summary>
    private int Width => Math.Max(_columns.Count, _rows.Count == 0 ? 0 : _rows.Max(row => row.Count));

    /// <summary>A column's name, or its 1-based position when the header does not reach or is blank there.</summary>
    private string ColumnName(int index) =>
        index < _columns.Count && _columns[index].Length > 0 ? _columns[index] : $"Column{index + 1}";

    private CsvFile Add(List<Row> rows)
    {
        if (_columns.Count == 0)
        {
            _columns.AddRange(rows
                .SelectMany(row => row.Cells.Select(cell => cell.Key))
                .Distinct(StringComparer.OrdinalIgnoreCase));
        }

        foreach (var row in rows)
        {
            var cells = new List<string>(Enumerable.Repeat(string.Empty, _columns.Count));

            foreach (var (key, value) in row.Cells)
            {
                var index = _columns.FindIndex(column => RowSource.SameColumn(column, key));

                if (index < 0)
                {
                    _columns.Add(key);
                    index = _columns.Count - 1;
                }

                while (cells.Count <= index)
                {
                    cells.Add(string.Empty);
                }

                cells[index] = RowSource.Text(value);
            }

            _rows.Add(cells);
        }

        return this;
    }

    private string Quote(string field)
    {
        var needsQuotes = field.Contains(Delimiter, StringComparison.Ordinal)
            || field.Contains('"')
            || field.Contains('\n')
            || field.Contains('\r')
            || (field.Length > 0 && (char.IsWhiteSpace(field[0]) || char.IsWhiteSpace(field[^1])));

        return needsQuotes ? $"\"{field.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : field;
    }
}

/// <summary>An RFC 4180 reader. Small enough to own: the format has three rules.</summary>
internal static class CsvText
{
    public static List<List<string>> Parse(string text, string delimiter)
    {
        var records = new List<List<string>>();
        var record = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var fieldStarted = false;
        var i = text.Length > 0 && text[0] == '\uFEFF' ? 1 : 0;

        void EndField()
        {
            record.Add(field.ToString());
            field.Clear();
            fieldStarted = false;
        }

        void EndRecord()
        {
            // A line with no delimiter and no character is a blank line, and a blank line is not a
            // row; "a," is a row of two fields, the second empty.
            if (record.Count > 0 || field.Length > 0 || fieldStarted)
            {
                EndField();
                records.Add(record);
            }
            else
            {
                record.Clear();
                field.Clear();
            }

            record = [];
        }

        for (; i < text.Length; i++)
        {
            var c = text[i];

            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    field.Append(c);
                }

                continue;
            }

            if (c == '"' && field.Length == 0)
            {
                quoted = true;
                fieldStarted = true;
            }
            else if (string.CompareOrdinal(text, i, delimiter, 0, delimiter.Length) == 0)
            {
                EndField();
                i += delimiter.Length - 1;
            }
            else if (c == '\r' || c == '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                EndRecord();
            }
            else
            {
                field.Append(c);
                fieldStarted = true;
            }
        }

        EndRecord();
        return records;
    }
}

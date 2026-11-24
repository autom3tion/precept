using Precept.Dashboard.Projects;

namespace Precept.Dashboard.Client.Catalog;

/// <summary>One row of the Variables dialog, as the reader is editing it.</summary>
internal sealed class VariableRow
{
    public string Name { get; set; } = "";

    public string Value
    {
        get;
        set
        {
            field = value;
            Typed = true;
        }
    } = "";

    public bool Secret { get; set; }

    /// <summary>
    /// A secret the dashboard holds a value for and never sent: the row has no value to show, and
    /// saving it untouched keeps the stored one.
    /// </summary>
    public bool HasStoredValue { get; init; }

    /// <summary>Whether the reader has typed a value since the row was loaded.</summary>
    public bool Typed { get; private set; }

    /// <summary>Saved with no value, which tells the dashboard to keep what it has.</summary>
    public bool KeepsStoredValue => HasStoredValue && !Typed;

    internal static VariableRow From(VariableView view)
    {
        var row = new VariableRow { Name = view.Name, Secret = view.Secret, HasStoredValue = view.Secret && view.Value is null };
        if (view.Value is { } value)
        {
            row.Value = value;
        }

        row.Typed = false;
        return row;
    }
}

/// <summary>
/// The Variables dialog's working copy of one set: the rows the reader edits, whether they differ
/// from what the dashboard last said, and the edits a save sends. Kept out of the component so the
/// rules are testable without rendering it.
/// </summary>
internal sealed class VariablesEditor
{
    private readonly List<VariableRow> _rows = [];
    private string _loaded = "";

    public IReadOnlyList<VariableRow> Rows => _rows;

    /// <summary>Replaces the rows with a set as the dashboard sent it.</summary>
    public void Load(IReadOnlyList<VariableView> variables)
    {
        _rows.Clear();
        _rows.AddRange(variables.Select(VariableRow.From));
        _loaded = Signature();
    }

    public VariableRow Add()
    {
        var row = new VariableRow();
        _rows.Add(row);
        return row;
    }

    public void Remove(VariableRow row) => _rows.Remove(row);

    public bool IsDirty => Signature() != _loaded;

    /// <summary>
    /// The set as a save sends it. A row with neither a name nor a value is one the reader added and
    /// left, not a variable with no name, so it is left out rather than refused.
    /// </summary>
    public IReadOnlyList<VariableEdit> Edits() =>
        [.. _rows.Where(row => !IsBlank(row)).Select(row => new VariableEdit(row.Name.Trim(), row.KeepsStoredValue ? null : row.Value, row.Secret))];

    private static bool IsBlank(VariableRow row) => row.Name.Trim().Length == 0 && row.Value.Length == 0 && !row.HasStoredValue;

    // What the rows hold, blank ones left out, so adding a row and leaving it is not a change.
    private string Signature() =>
        string.Join('\n', _rows.Where(row => !IsBlank(row)).Select(row =>
            $"{row.Name.Trim()}\u0001{(row.KeepsStoredValue ? "\u0002" : row.Value)}\u0001{row.Secret}"));
}

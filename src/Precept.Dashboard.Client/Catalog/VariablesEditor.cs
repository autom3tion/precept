using Precept.Dashboard.Projects;

namespace Precept.Dashboard.Client.Catalog;

/// <summary>How a row differs from the set the dashboard last sent, which is what Save would change.</summary>
internal enum RowChange
{
    Unchanged,
    Added,
    Changed,
}

/// <summary>One row of the Variables dialog, as the reader is editing it.</summary>
internal sealed class VariableRow
{
    public string Name { get; set; } = "";

    /// <summary>The value. Typing one makes it the reader's own, so it no longer names a file it came from.</summary>
    public string Value
    {
        get;
        set
        {
            field = value;
            Typed = true;
            Origin = null;
        }
    } = "";

    /// <summary>The file the value was imported from; null for one typed in.</summary>
    public string? Origin { get; set; }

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
        row.Origin = view.Origin;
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

    // The set as loaded, by name, to tell an added or changed row from one Save would leave as it is.
    private Dictionary<string, (string? Value, bool Secret)> _was = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<VariableRow> Rows => _rows;

    /// <summary>Replaces the rows with a set as the dashboard sent it.</summary>
    public void Load(IReadOnlyList<VariableView> variables)
    {
        _rows.Clear();
        _rows.AddRange(variables.Select(VariableRow.From));
        _loaded = Signature();
        _was = variables.GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (g.First().Value, g.First().Secret), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Puts a file's variables into the rows. Merging sets a row of the same name and adds the rest;
    /// replacing drops every row first. Nothing is saved until the reader presses Save, so the rows
    /// marked added or changed, and <see cref="Removed"/>, are the preview of what the import does.
    /// A row already secret stays secret: a file cannot make a value the reader hid readable again.
    /// </summary>
    public void Import(IReadOnlyList<ImportedVariable> variables, string origin, bool replace)
    {
        if (replace)
        {
            _rows.Clear();
        }

        foreach (var variable in variables)
        {
            var row = _rows.FirstOrDefault(r => string.Equals(r.Name.Trim(), variable.Name, StringComparison.OrdinalIgnoreCase));
            if (row is null)
            {
                row = new VariableRow { Name = variable.Name, Secret = variable.Secret };
                _rows.Add(row);
            }
            else
            {
                row.Secret |= variable.Secret;
            }

            row.Value = variable.Value;
            row.Origin = origin;
        }
    }

    /// <summary>What Save would do to this row.</summary>
    public RowChange ChangeOf(VariableRow row)
    {
        if (!_was.TryGetValue(row.Name.Trim(), out var was))
        {
            return RowChange.Added;
        }

        // A stored secret was never sent (its Value is null), so a typed one always reads as changed:
        // it may be the same value, but Save does replace it.
        return was.Secret == row.Secret && (row.KeepsStoredValue || was.Value == row.Value) ? RowChange.Unchanged : RowChange.Changed;
    }

    /// <summary>The names in the loaded set that Save would remove.</summary>
    public IReadOnlyList<string> Removed
    {
        get
        {
            var kept = _rows.Where(row => !IsBlank(row)).Select(row => row.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return [.. _was.Keys.Where(name => !kept.Contains(name)).Order(StringComparer.OrdinalIgnoreCase)];
        }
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
        [.. _rows.Where(row => !IsBlank(row)).Select(row => new VariableEdit(row.Name.Trim(), row.KeepsStoredValue ? null : row.Value, row.Secret) { Origin = row.Origin })];

    private static bool IsBlank(VariableRow row) => row.Name.Trim().Length == 0 && row.Value.Length == 0 && !row.HasStoredValue;

    // What the rows hold, blank ones left out, so adding a row and leaving it is not a change.
    private string Signature() =>
        string.Join('\n', _rows.Where(row => !IsBlank(row)).Select(row =>
            $"{row.Name.Trim()}\u0001{(row.KeepsStoredValue ? "\u0002" : row.Value)}\u0001{row.Secret}\u0001{row.Origin}"));
}

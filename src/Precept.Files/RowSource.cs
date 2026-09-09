using System.Collections;
using System.Globalization;
using System.Reflection;

namespace Precept.Files;

/// <summary>
/// The shape a row has on its way into a file: named cells, in order. Every source a test has —
/// a Reqnroll <c>table.Rows</c>, a <c>Db.QueryAsync</c> result, a list of dictionaries, a list of
/// objects — is brought to this before anything is written.
/// </summary>
internal sealed class Row
{
    public Row(IReadOnlyList<KeyValuePair<string, object?>> cells) => Cells = cells;

    public IReadOnlyList<KeyValuePair<string, object?>> Cells { get; }
}

/// <summary>
/// Turns whatever a test holds its data in into rows. Anything dictionary-shaped is read by its
/// keys: a Reqnroll <c>DataTableRow</c> is an <c>IDictionary&lt;string, string&gt;</c>, a
/// <c>Db.QueryAsync</c> row is an <c>IReadOnlyDictionary&lt;string, object?&gt;</c>, and both are
/// an <c>IEnumerable&lt;KeyValuePair&lt;string, T&gt;&gt;</c> — which is what lets one method take
/// either without the package referencing Reqnroll. Anything else is read by its properties.
/// </summary>
/// <remarks>
/// The shape is decided per item at run time rather than by overload: a list of dictionaries is
/// also a list of objects to the compiler, and given the two overloads it picks the one for
/// objects, so the dictionary one would never be called.
/// </remarks>
internal static class RowSource
{
    /// <summary>Rows from a sequence of dictionary-shaped items or objects.</summary>
    /// <exception cref="ArgumentException">The items are single values, which have no columns.</exception>
    public static List<Row> From<T>(IEnumerable<T> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        if (IsScalar(typeof(T)))
        {
            throw new ArgumentException(
                $"Rows cannot be made from {typeof(T).Name} values: a row needs columns, which a dictionary's " +
                "keys or an object's properties supply. For positional cells, add each row with AddRow(cell, cell, ...).",
                nameof(rows));
        }

        return [.. rows.Select(item => FromObject(item))];
    }

    /// <summary>
    /// One row from an item: a dictionary-shaped item is read by its keys, an object by its public
    /// properties.
    /// </summary>
    /// <exception cref="ArgumentException">The item is a single value or a sequence, neither of which has columns.</exception>
    public static Row FromObject(object? item)
    {
        if (item is null)
        {
            return new Row([]);
        }

        if (KeyValuePairs(item) is { } pairs)
        {
            return new Row(pairs);
        }

        if (item is IDictionary dictionary)
        {
            return new Row([.. dictionary.Keys.Cast<object>()
                .Select(key => new KeyValuePair<string, object?>(key.ToString() ?? string.Empty, dictionary[key]))]);
        }

        if (IsScalar(item.GetType()))
        {
            throw new ArgumentException(
                $"A row cannot be made from a {item.GetType().Name}: a row needs columns, which a dictionary's " +
                "keys or an object's properties supply. For positional cells, use AddRow(cell, cell, ...).",
                nameof(item));
        }

        if (item is IEnumerable)
        {
            throw new ArgumentException(
                $"A row cannot be made from a {item.GetType().Name}: it is a sequence, not an object with " +
                "properties or a dictionary with keys. Pass positional cells as AddRow(cell, cell, ...).",
                nameof(item));
        }

        var properties = item.GetType()
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.CanRead && property.GetIndexParameters().Length == 0)
            .OrderBy(property => property.MetadataToken);

        return new Row([.. properties.Select(property =>
            new KeyValuePair<string, object?>(property.Name, property.GetValue(item)))]);
    }

    /// <summary>
    /// The item's cells, when it is an <c>IEnumerable&lt;KeyValuePair&lt;string, T&gt;&gt;</c> for
    /// any <c>T</c>. The two shapes a test nearly always hands over are matched without reflection.
    /// </summary>
    private static IReadOnlyList<KeyValuePair<string, object?>>? KeyValuePairs(object item)
    {
        switch (item)
        {
            case IEnumerable<KeyValuePair<string, object?>> named:
                return [.. named];
            case IEnumerable<KeyValuePair<string, string>> strings:
                return [.. strings.Select(cell => new KeyValuePair<string, object?>(cell.Key, cell.Value))];
            case not IEnumerable:
                return null;
        }

        var pairType = item.GetType().GetInterfaces()
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            .Select(i => i.GetGenericArguments()[0])
            .FirstOrDefault(element => element.IsGenericType
                && element.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)
                && element.GetGenericArguments()[0] == typeof(string));

        if (pairType is null)
        {
            return null;
        }

        var key = pairType.GetProperty(nameof(KeyValuePair<string, object>.Key))!;
        var value = pairType.GetProperty(nameof(KeyValuePair<string, object>.Value))!;

        return [.. ((IEnumerable)item).Cast<object>()
            .Select(pair => new KeyValuePair<string, object?>((string)key.GetValue(pair)!, value.GetValue(pair)))];
    }

    /// <summary>
    /// Whether the type is a single value rather than a thing with columns. Anything the file
    /// formats have a cell for is a scalar here, plus the handful of value types that write as text.
    /// </summary>
    public static bool IsScalar(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;

        return type.IsPrimitive
            || type.IsEnum
            || type == typeof(string)
            || type == typeof(decimal)
            || type == typeof(DateTime)
            || type == typeof(DateTimeOffset)
            || type == typeof(DateOnly)
            || type == typeof(TimeOnly)
            || type == typeof(TimeSpan)
            || type == typeof(Guid)
            || type == typeof(Uri);
    }

    /// <summary>
    /// The value a text cell spells, when it spells one unambiguously; otherwise the text. Gherkin
    /// hands every cell over as a string, and a sheet of text-typed numbers is the thing a system
    /// under test rejects on import.
    /// </summary>
    public static object? Infer(string text)
    {
        var trimmed = text.Trim();

        if (trimmed.Length == 0)
        {
            return text;
        }

        if (bool.TryParse(trimmed, out var flag))
        {
            return flag;
        }

        // Round-tripping is the guard against "007" and "+1" arriving as 7 and 1: an identifier that
        // happens to be digits has to stay the text it was.
        if (long.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer)
            && integer.ToString(CultureInfo.InvariantCulture) == trimmed)
        {
            return integer;
        }

        if (LooksDecimal(trimmed)
            && decimal.TryParse(trimmed, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
        {
            return number;
        }

        if (DateTime.TryParseExact(trimmed, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        return text;
    }

    /// <summary>
    /// Values compared the way a data table compares them: as the text each would show. A cell read
    /// back from a sheet as <c>3.0</c> and an expected <c>"3"</c> are the same value to a test.
    /// </summary>
    public static string Text(object? value) => value switch
    {
        null => string.Empty,
        string text => text,
        bool flag => flag ? "true" : "false",
        DateTime { TimeOfDay.Ticks: 0 } date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime date => date.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
        DateTimeOffset date => date.ToString("O", CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        double number => number.ToString("R", CultureInfo.InvariantCulture),
        float number => number.ToString("R", CultureInfo.InvariantCulture),
        decimal number => number.ToString(CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>Whether two values are the same to a test, by their text.</summary>
    public static bool Same(object? expected, object? actual)
    {
        var left = Normalise(Text(expected));
        var right = Normalise(Text(actual));

        return string.Equals(left, right, StringComparison.Ordinal);
    }

    /// <summary>Column names are matched loosely: <c>First name</c>, <c>first_name</c> and <c>FirstName</c> are one column.</summary>
    public static bool SameColumn(string left, string right) =>
        string.Equals(Key(left), Key(right), StringComparison.OrdinalIgnoreCase);

    /// <summary>A column name with everything that is not a letter or digit removed.</summary>
    public static string Key(string column) =>
        string.Concat(column.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd",
        "yyyy-MM-ddTHH:mm",
        "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-dd HH:mm",
        "yyyy-MM-dd HH:mm:ss",
    ];

    /// <summary>Digits, one point, digits, an optional sign — not an exponent and not a separator.</summary>
    private static bool LooksDecimal(string text)
    {
        var start = text[0] is '-' or '+' ? 1 : 0;
        var points = 0;

        for (var i = start; i < text.Length; i++)
        {
            if (text[i] == '.')
            {
                points++;
            }
            else if (!char.IsAsciiDigit(text[i]))
            {
                return false;
            }
        }

        return points == 1 && text.Length - start > 1;
    }

    /// <summary>
    /// "3.0", "3.00" and "3" are one number; the comparison reads them all as the shortest. Dividing
    /// a decimal by 1.000…m is the documented way to drop its trailing zeros: the quotient takes
    /// the smallest scale that represents it exactly.
    /// </summary>
    private static string Normalise(string text)
    {
        var trimmed = text.Trim();

        if (decimal.TryParse(trimmed, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
        {
            return (number / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);
        }

        return trimmed;
    }

    /// <summary>
    /// A cell value as the type a property asks for — the conversions a sheet needs and the BCL's
    /// <see cref="System.Convert"/> does not do: a number read back as a double into an int, a text
    /// cell into an enum, a date into a <see cref="DateOnly"/>.
    /// </summary>
    public static object? ConvertTo(object? value, Type target)
    {
        var type = Nullable.GetUnderlyingType(target) ?? target;

        if (value is null || (value is string blank && blank.Length == 0 && type != typeof(string)))
        {
            return target.IsValueType && Nullable.GetUnderlyingType(target) is null
                ? Activator.CreateInstance(target)
                : null;
        }

        if (type.IsInstanceOfType(value))
        {
            return value;
        }

        var text = Text(value);

        if (type == typeof(string))
        {
            return text;
        }

        if (type.IsEnum)
        {
            return Enum.Parse(type, text, ignoreCase: true);
        }

        if (type == typeof(Guid))
        {
            return Guid.Parse(text);
        }

        if (type == typeof(DateOnly))
        {
            return value is DateTime date ? DateOnly.FromDateTime(date) : DateOnly.Parse(text, CultureInfo.InvariantCulture);
        }

        if (type == typeof(TimeOnly))
        {
            return value switch
            {
                DateTime date => TimeOnly.FromDateTime(date),
                TimeSpan span => TimeOnly.FromTimeSpan(span),
                _ => TimeOnly.Parse(text, CultureInfo.InvariantCulture),
            };
        }

        if (type == typeof(DateTime) && value is string)
        {
            return DateTime.Parse(text, CultureInfo.InvariantCulture);
        }

        if (type == typeof(TimeSpan))
        {
            return TimeSpan.Parse(text, CultureInfo.InvariantCulture);
        }

        if (type == typeof(bool) && value is string)
        {
            return bool.Parse(text);
        }

        return System.Convert.ChangeType(value is string ? text : value, type, CultureInfo.InvariantCulture);
    }
}

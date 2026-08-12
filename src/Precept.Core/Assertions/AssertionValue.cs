using System.Collections;
using System.Globalization;

namespace Precept.Assertions;

/// <summary>
/// Renders values into failure messages. Assertions that want a different rendering pass their own
/// <c>describeActual</c> to <see cref="Expectation.For{T}"/> rather than configuring this.
/// </summary>
public static class AssertionValue
{
    private const int MaxTextLength = 500;
    private const int MaxItems = 10;

    /// <summary>
    /// Describes <paramref name="value"/> the way it appears in an assertion message: strings
    /// quoted, collections bracketed, everything formatted invariantly so a message does not change
    /// with the machine's locale.
    /// </summary>
    public static string Describe(object? value) => value switch
    {
        null => "null",
        string text => $"\"{Truncate(text)}\"",
        bool flag => flag ? "true" : "false",
        char character => $"'{character}'",
        DateTime date => date.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset date => date.ToString("O", CultureInfo.InvariantCulture),
        IEnumerable items => DescribeItems(items),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => Truncate(value.ToString() ?? value.GetType().Name),
    };

    /// <summary>
    /// Describes a collection, stopping after <see cref="MaxItems"/>. A failing assertion over a
    /// ten-thousand-row query result should still produce a message someone can read.
    /// </summary>
    private static string DescribeItems(IEnumerable items)
    {
        var described = new List<string>(MaxItems + 1);

        foreach (var item in items)
        {
            if (described.Count == MaxItems)
            {
                described.Add("…");
                break;
            }

            described.Add(Describe(item));
        }

        return $"[{string.Join(", ", described)}]";
    }

    private static string Truncate(string text) =>
        text.Length <= MaxTextLength ? text : string.Concat(text.AsSpan(0, MaxTextLength), "…");
}

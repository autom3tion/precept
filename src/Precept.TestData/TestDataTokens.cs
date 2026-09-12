using System.Globalization;
using System.Text;

namespace Precept;

/// <summary>
/// Expands <c>{{token}}</c> placeholders found in test data values, which is what makes a data set
/// dynamic rather than a fixed table of literals.
/// </summary>
/// <remarks>
/// <para>
/// Expansion happens when a value is read, not when the files are loaded, so a token can depend on
/// the test that is asking — <c>{{unique}}</c> is stable within one scenario and different in the
/// next, which is exactly what a suite needs from an email address or an order reference.
/// </para>
/// <para>
/// Only <c>{{unique}}</c> and <c>{{run}}</c> hold still by themselves; every other generator is
/// drawn afresh each time it is expanded. A <c>#name</c> after any token remembers its value under
/// that name for the rest of the scope, so <c>{{digits:6#code}}</c> written twice in one scenario
/// agrees with itself.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// {
///   "clients": {
///     "new": {
///       "name": "Acme {{unique}}",
///       "email": "acme-{{unique}}@example.test",
///       "registeredOn": "{{now:-30d:yyyy-MM-dd}}",
///       "apiKey": "{{env:ACME_API_KEY}}"
///     }
///   }
/// }
/// </code>
/// </example>
public sealed class TestDataTokens
{
    /// <summary>How deep <c>{{ref:...}}</c> chains may go before the resolver calls it a cycle.</summary>
    private const int MaxDepth = 16;

    private const string Digits = "0123456789";
    private const string Letters = "abcdefghijklmnopqrstuvwxyz";

    private readonly Dictionary<string, Func<TestDataTokenContext, string>> _tokens =
        new(StringComparer.OrdinalIgnoreCase);

    internal TestDataTokens()
    {
        Add("guid", c => c.Argument is { } format
            ? Guid.NewGuid().ToString(format, CultureInfo.InvariantCulture)
            : Guid.NewGuid().ToString());

        Add("unique", Unique);
        Add("run", c => c.Store.RunScope.Value("run", ShortId));
        Add("now", c => Moment(c, DateTimeOffset.UtcNow));
        Add("today", c => Moment(c, DateTimeOffset.UtcNow, defaultFormat: "yyyy-MM-dd"));
        Add("yesterday", c => Moment(c, DateTimeOffset.UtcNow.AddDays(-1), defaultFormat: "yyyy-MM-dd"));
        Add("tomorrow", c => Moment(c, DateTimeOffset.UtcNow.AddDays(1), defaultFormat: "yyyy-MM-dd"));
        Add("date", RandomDate);
        Add("random", RandomNumber);
        Add("decimal", RandomDecimal);
        Add("bool", _ => Random.Shared.Next(2) == 0 ? "false" : "true");
        Add("pick", Pick);
        Add("digits", c => RandomText(c, Digits));
        Add("letters", c => RandomText(c, Letters));
        Add("alphanumeric", c => RandomText(c, Digits + Letters));
        Add("hex", c => RandomText(c, "0123456789abcdef"));
        Add("env", EnvironmentVariable);
        Add("setting", c => c.Store.Settings.Configuration[c.RequireArgument()]
            ?? throw new InvalidOperationException(
                $"{{{{setting:{c.Argument}}}}} found no value at '{c.Argument}' in precept.json."));
        Add("ref", c => c.Store.ReadValue(c.RequireArgument(), c.Depth + 1, c.Scope));
    }

    /// <summary>The token names this resolver knows, in the order they are reported in errors.</summary>
    public IEnumerable<string> Names => _tokens.Keys.OrderBy(n => n, StringComparer.Ordinal);

    /// <summary>
    /// Registers a token of your own, which then works anywhere in the data files.
    /// </summary>
    /// <param name="name">Token name, without braces. Case-insensitive; replaces a built-in of the same name.</param>
    /// <param name="expand">
    /// Produces the replacement text. The context carries whatever followed the first colon, so
    /// <c>{{vin:BMW}}</c> arrives with an argument of <c>"BMW"</c>.
    /// </param>
    /// <example>
    /// <code>
    /// services.AddPreceptTestData(data => data.AddToken("vin", c => VinGenerator.For(c.Argument ?? "ANY")));
    /// </code>
    /// </example>
    public TestDataTokens Add(string name, Func<TestDataTokenContext, string> expand)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(expand);

        _tokens[name] = expand;
        return this;
    }

    /// <summary>Whether a token by this name is registered.</summary>
    public bool Contains(string name) => _tokens.ContainsKey(name);

    /// <summary>
    /// Replaces every <c>{{token}}</c> in <paramref name="value"/>. Text outside the braces is left
    /// alone, a value with no braces is returned unchanged, and <c>\{{</c> is a literal <c>{{</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A token is unknown, malformed, or part of a <c>{{ref:...}}</c> cycle.
    /// </exception>
    internal string Expand(string value, TestDataStore store, int depth, TestDataScope scope)
    {
        if (!value.Contains("{{", StringComparison.Ordinal))
        {
            return value;
        }

        if (depth > MaxDepth)
        {
            throw new InvalidOperationException(
                $"Test data token expansion went {MaxDepth} levels deep while resolving '{value}'. " +
                "This is almost always a {{ref:...}} pointing back at itself.");
        }

        var result = new StringBuilder(value.Length);
        var position = 0;

        while (position < value.Length)
        {
            var open = value.IndexOf("{{", position, StringComparison.Ordinal);
            if (open < 0)
            {
                result.Append(value, position, value.Length - position);
                break;
            }

            // A backslash before the braces asks for them literally, for the value that is itself a
            // template for the system under test: "\{{name}}" reaches it as "{{name}}".
            if (open > 0 && value[open - 1] == '\\')
            {
                result.Append(value, position, open - 1 - position).Append("{{");
                position = open + 2;
                continue;
            }

            var close = value.IndexOf("}}", open + 2, StringComparison.Ordinal);
            if (close < 0)
            {
                throw new InvalidOperationException(
                    $"Test data value '{value}' opens a token with '{{{{' that is never closed with '}}}}'.");
            }

            result.Append(value, position, open - position);
            result.Append(ExpandOne(value[(open + 2)..close], value, store, depth, scope));
            position = close + 2;
        }

        return result.ToString();
    }

    private string ExpandOne(string token, string value, TestDataStore store, int depth, TestDataScope scope)
    {
        // "#name" after a token remembers what it produced under that name for the rest of the
        // scope, which gives any generator the stability {{unique}} has: a code written twice in
        // one scenario — or in the name and the email of one record — agrees with itself.
        var memo = token.LastIndexOf('#');
        if (memo >= 0)
        {
            var name = token[(memo + 1)..].Trim();
            if (name.Length == 0)
            {
                throw new InvalidOperationException(
                    $"Test data token '{{{{{token}}}}}' in '{value}' ends with '#' but names nothing. " +
                    "Write {{digits:6#code}} to remember the value as 'code'.");
            }

            var inner = token[..memo];
            return scope.Value("#" + name, () => ExpandOne(inner, value, store, depth, scope));
        }

        var separator = token.IndexOf(':', StringComparison.Ordinal);
        var tokenName = (separator < 0 ? token : token[..separator]).Trim();
        var argument = separator < 0 ? null : token[(separator + 1)..];

        if (!_tokens.TryGetValue(tokenName, out var expand))
        {
            throw new InvalidOperationException(
                $"Unknown test data token '{{{{{token}}}}}' in '{value}'. " +
                $"Known tokens: {string.Join(", ", Names)}. " +
                "Register your own with services.AddPreceptTestData(data => data.AddToken(...)).");
        }

        return expand(new TestDataTokenContext(tokenName, argument, store, depth, scope));
    }

    /// <summary>
    /// A short identifier that is the same everywhere in one read and different in the next, so a
    /// username and the email beside it agree while two scenarios never collide.
    /// </summary>
    /// <remarks>
    /// Stability comes from the scope: one per test, so everything a scenario reads matches, and a
    /// fresh one for each <see cref="TestDataStore.New{T}"/> so a second customer really is a second
    /// customer. A retry gets new values too, because the test context — and with it the scope — is
    /// rebuilt per attempt, which is what a test that failed on a duplicate key needs from a rerun.
    /// An argument names an independent value: <c>{{unique:buyer}}</c> and <c>{{unique:seller}}</c>
    /// differ inside the same scope.
    /// </remarks>
    private static string Unique(TestDataTokenContext context) =>
        context.Scope.Value($"unique:{context.Argument ?? string.Empty}", ShortId);

    /// <summary>
    /// A timestamp, optionally shifted and formatted: <c>{{now}}</c>, <c>{{now:yyyy-MM-dd}}</c>,
    /// <c>{{now:+2d:yyyy-MM-dd HH:mm}}</c>, <c>{{today:-1y:yyyy}}</c>.
    /// </summary>
    private static string Moment(TestDataTokenContext context, DateTimeOffset now, string defaultFormat = "O")
    {
        var argument = context.Argument;
        var format = defaultFormat;

        if (argument is { Length: > 0 })
        {
            // Only an argument that starts with a sign is an offset; a bare argument is a format, so
            // "HH:mm:ss" keeps its colons instead of being split into pieces.
            if (argument[0] is '+' or '-')
            {
                var split = argument.IndexOf(':', StringComparison.Ordinal);
                var offset = split < 0 ? argument : argument[..split];

                now = Shift(now, offset, context);
                format = split < 0 ? defaultFormat : argument[(split + 1)..];
            }
            else
            {
                format = argument;
            }
        }

        return now.ToString(format, CultureInfo.InvariantCulture);
    }

    /// <summary>Applies a signed offset such as <c>-30d</c>, <c>+2h</c> or <c>-18y</c>.</summary>
    private static DateTimeOffset Shift(DateTimeOffset moment, string offset, TestDataTokenContext context)
    {
        var unit = offset[^1];
        var digits = offset[..^1];

        if (!int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var amount))
        {
            throw context.Invalid($"'{offset}' is not a signed amount followed by a unit, such as '+2d' or '-30m'.");
        }

        // Calendar units go through the calendar. A year is not 365 days when a leap day falls
        // inside it, and a scenario about someone who turns eighteen today notices the difference.
        return unit switch
        {
            's' or 'S' => moment.AddSeconds(amount),
            'm' => moment.AddMinutes(amount),
            'h' or 'H' => moment.AddHours(amount),
            'd' or 'D' => moment.AddDays(amount),
            'w' or 'W' => moment.AddDays(7L * amount),
            'M' => moment.AddMonths(amount),
            'y' or 'Y' => moment.AddYears(amount),
            _ => throw context.Invalid($"'{unit}' is not a known offset unit. Use s, m, h, d, w, M (months) or y."),
        };
    }

    /// <summary>
    /// A date between two bounds, each a signed offset from now or a date written
    /// <c>yyyy-MM-dd</c>: <c>{{date:-80y:-18y}}</c> is an adult's date of birth,
    /// <c>{{date:2024-01-01:2024-12-31}}</c> a day in that year. Formatted like <c>{{today}}</c>
    /// unless a format follows the bounds.
    /// </summary>
    private static string RandomDate(TestDataTokenContext context)
    {
        var parts = context.RequireArgument().Split(':', 3);
        if (parts.Length < 2)
        {
            throw context.Invalid("it needs a lower and an upper bound, as in {{date:-80y:-18y}} or {{date:2024-01-01:2024-12-31}}.");
        }

        var now = DateTimeOffset.UtcNow;
        var from = Bound(parts[0]);
        var to = Bound(parts[1]);

        if (from > to)
        {
            throw context.Invalid($"the lower bound '{parts[0]}' is after the upper bound '{parts[1]}'.");
        }

        var moment = from + TimeSpan.FromTicks((long)(Random.Shared.NextDouble() * (to - from).Ticks));
        return moment.ToString(parts.Length == 3 ? parts[2] : "yyyy-MM-dd", CultureInfo.InvariantCulture);

        DateTimeOffset Bound(string bound) =>
            bound.Length > 0 && bound[0] is '+' or '-'
                ? Shift(now, bound, context)
                : DateTimeOffset.TryParseExact(bound, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
                    ? date
                    : throw context.Invalid($"'{bound}' is neither a signed offset such as '-18y' nor a date written yyyy-MM-dd.");
    }

    /// <summary><c>{{random}}</c>, or <c>{{random:1000-9999}}</c> for a bounded value.</summary>
    private static string RandomNumber(TestDataTokenContext context)
    {
        if (context.Argument is not { Length: > 0 } range)
        {
            return Random.Shared.Next(100_000, 1_000_000).ToString(CultureInfo.InvariantCulture);
        }

        // Split on the last '-' so a negative lower bound such as "-50--10" still parses.
        var separator = range.LastIndexOf('-');
        if (separator > 0 &&
            int.TryParse(range[..separator], NumberStyles.Integer, CultureInfo.InvariantCulture, out var min) &&
            int.TryParse(range[(separator + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var max) &&
            min <= max)
        {
            return Random.Shared.Next(min, max == int.MaxValue ? max : max + 1).ToString(CultureInfo.InvariantCulture);
        }

        throw context.Invalid($"'{range}' is not an inclusive range such as '1000-9999'.");
    }

    /// <summary>
    /// <c>{{decimal:1.00-99.99}}</c>: a value in an inclusive range, with as many decimal places as
    /// the bounds were written with. A range is required — a price and a quantity have nothing in
    /// common, and only the suite knows what is plausible.
    /// </summary>
    private static string RandomDecimal(TestDataTokenContext context)
    {
        const NumberStyles Styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

        var range = context.RequireArgument();
        var separator = range.LastIndexOf('-');

        if (separator > 0 &&
            decimal.TryParse(range[..separator], Styles, CultureInfo.InvariantCulture, out var min) &&
            decimal.TryParse(range[(separator + 1)..], Styles, CultureInfo.InvariantCulture, out var max) &&
            min <= max)
        {
            var places = Math.Max(Places(range[..separator]), Places(range[(separator + 1)..]));
            var value = Math.Round(min + (decimal)Random.Shared.NextDouble() * (max - min), places);

            return value.ToString($"F{places}", CultureInfo.InvariantCulture);
        }

        throw context.Invalid($"'{range}' is not an inclusive range such as '1.00-99.99'.");

        static int Places(string number)
        {
            var point = number.IndexOf('.', StringComparison.Ordinal);
            return point < 0 ? 0 : number.Length - point - 1;
        }
    }

    /// <summary><c>{{pick:red|green|blue}}</c>: one of the listed values.</summary>
    private static string Pick(TestDataTokenContext context)
    {
        var options = context.RequireArgument().Split('|');
        return options[Random.Shared.Next(options.Length)].Trim();
    }

    /// <summary>
    /// <c>{{digits:6}}</c>, <c>{{letters:8:upper}}</c>, <c>{{alphanumeric}}</c>: random text of a
    /// length, eight by default, in lower case unless <c>upper</c> is asked for.
    /// </summary>
    private static string RandomText(TestDataTokenContext context, string alphabet)
    {
        var length = 8;
        var upper = false;

        foreach (var part in (context.Argument ?? string.Empty).Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                length = parsed;
            }
            else if (part.Equals("upper", StringComparison.OrdinalIgnoreCase))
            {
                upper = true;
            }
            else if (part.Equals("lower", StringComparison.OrdinalIgnoreCase))
            {
                upper = false;
            }
            else
            {
                throw context.Invalid($"'{part}' is neither a length nor 'upper' or 'lower'.");
            }
        }

        if (length is < 1 or > 4096)
        {
            throw context.Invalid($"a length of {length} is out of range (1 to 4096).");
        }

        var text = string.Create(length, alphabet, static (span, chars) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = chars[Random.Shared.Next(chars.Length)];
            }
        });

        return upper ? text.ToUpperInvariant() : text;
    }

    /// <summary>
    /// <c>{{env:BUILD_ID}}</c>, or <c>{{env:BUILD_ID|local}}</c> to fall back when the variable is
    /// not set — the difference between a suite that runs on a developer machine and one that only
    /// runs on the build agent.
    /// </summary>
    private static string EnvironmentVariable(TestDataTokenContext context)
    {
        var argument = context.RequireArgument();
        var separator = argument.IndexOf('|', StringComparison.Ordinal);

        var name = separator < 0 ? argument : argument[..separator];
        var fallback = separator < 0 ? null : argument[(separator + 1)..];

        return Environment.GetEnvironmentVariable(name.Trim())
            ?? fallback
            ?? throw context.Invalid(
                $"environment variable '{name.Trim()}' is not set, and no '|fallback' was given.");
    }

    /// <summary>Eight lowercase base-36 characters: short enough for a username, wide enough not to collide.</summary>
    internal static string ShortId()
    {
        const string Alphabet = "0123456789abcdefghijklmnopqrstuvwxyz";

        var value = (ulong)DateTime.UtcNow.Ticks ^ ((ulong)Random.Shared.NextInt64() << 20);
        return string.Create(8, value, static (span, state) =>
        {
            for (var i = span.Length - 1; i >= 0; i--)
            {
                span[i] = Alphabet[(int)(state % 36)];
                state /= 36;
            }
        });
    }
}

/// <summary>What a token expansion is given: its own name, its argument, and the store it belongs to.</summary>
public sealed class TestDataTokenContext
{
    internal TestDataTokenContext(string name, string? argument, TestDataStore store, int depth, TestDataScope scope)
    {
        Name = name;
        Argument = argument;
        Store = store;
        Depth = depth;
        Scope = scope;
    }

    /// <summary>The token name, without braces.</summary>
    public string Name { get; }

    /// <summary>Everything after the first colon, or <see langword="null"/> for a bare token.</summary>
    public string? Argument { get; }

    /// <summary>The store the value came from, for tokens that read other data or settings.</summary>
    public TestDataStore Store { get; }

    /// <summary>
    /// Where generated values are remembered, for a token that must agree with itself across the
    /// fields of one item. <c>{{unique}}</c> is built on nothing else.
    /// </summary>
    public TestDataScope Scope { get; }

    /// <summary>How many nested expansions deep this one is; guards <c>{{ref:...}}</c> cycles.</summary>
    internal int Depth { get; }

    /// <summary>The argument, or a clear failure when the token was written without one.</summary>
    public string RequireArgument() =>
        Argument is { Length: > 0 }
            ? Argument
            : throw Invalid("it needs an argument, as in {{" + Name + ":value}}.");

    /// <summary>Reports a malformed token with enough context to find it in the data file.</summary>
    public InvalidOperationException Invalid(string problem) =>
        new($"Test data token '{{{{{Name}{(Argument is null ? "" : ":" + Argument)}}}}}' is not valid: {problem}");
}

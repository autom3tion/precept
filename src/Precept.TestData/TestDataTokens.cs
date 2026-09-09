using System.Globalization;
using System.Text;

namespace Precept;

/// <summary>
/// Expands <c>{{token}}</c> placeholders found in test data values, which is what makes a data set
/// dynamic rather than a fixed table of literals.
/// </summary>
/// <remarks>
/// Expansion happens when a value is read, not when the files are loaded, so a token can depend on
/// the test that is asking — <c>{{unique}}</c> is stable within one scenario and different in the
/// next, which is exactly what a suite needs from an email address or an order reference.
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

    private readonly Dictionary<string, Func<TestDataTokenContext, string>> _tokens =
        new(StringComparer.OrdinalIgnoreCase);

    internal TestDataTokens()
    {
        Add("guid", c => c.Argument is { } format
            ? Guid.NewGuid().ToString(format, CultureInfo.InvariantCulture)
            : Guid.NewGuid().ToString());

        Add("unique", Unique);
        Add("now", c => Moment(c, DateTimeOffset.UtcNow));
        Add("today", c => Moment(c, DateTimeOffset.UtcNow, defaultFormat: "yyyy-MM-dd"));
        Add("yesterday", c => Moment(c, DateTimeOffset.UtcNow.AddDays(-1), defaultFormat: "yyyy-MM-dd"));
        Add("tomorrow", c => Moment(c, DateTimeOffset.UtcNow.AddDays(1), defaultFormat: "yyyy-MM-dd"));
        Add("random", RandomNumber);
        Add("digits", c => RandomText(c, "0123456789"));
        Add("letters", c => RandomText(c, "abcdefghijklmnopqrstuvwxyz"));
        Add("alphanumeric", c => RandomText(c, "abcdefghijklmnopqrstuvwxyz0123456789"));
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
    /// alone, and a value with no braces is returned unchanged.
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
        var separator = token.IndexOf(':', StringComparison.Ordinal);
        var name = (separator < 0 ? token : token[..separator]).Trim();
        var argument = separator < 0 ? null : token[(separator + 1)..];

        if (!_tokens.TryGetValue(name, out var expand))
        {
            throw new InvalidOperationException(
                $"Unknown test data token '{{{{{token}}}}}' in '{value}'. " +
                $"Known tokens: {string.Join(", ", Names)}. " +
                "Register your own with services.AddPreceptTestData(data => data.AddToken(...)).");
        }

        return expand(new TestDataTokenContext(name, argument, store, depth, scope));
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

                now = now.Add(ParseOffset(offset, context));
                format = split < 0 ? defaultFormat : argument[(split + 1)..];
            }
            else
            {
                format = argument;
            }
        }

        return now.ToString(format, CultureInfo.InvariantCulture);
    }

    private static TimeSpan ParseOffset(string offset, TestDataTokenContext context)
    {
        var unit = offset[^1];
        var digits = offset[..^1];

        if (!int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var amount))
        {
            throw context.Invalid($"'{offset}' is not a signed amount followed by a unit, such as '+2d' or '-30m'.");
        }

        return unit switch
        {
            'd' or 'D' => TimeSpan.FromDays(amount),
            'h' or 'H' => TimeSpan.FromHours(amount),
            'm' => TimeSpan.FromMinutes(amount),
            's' or 'S' => TimeSpan.FromSeconds(amount),
            'y' or 'Y' => TimeSpan.FromDays(365 * amount),
            _ => throw context.Invalid($"'{unit}' is not a known offset unit. Use d, h, m, s or y."),
        };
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

    private static string RandomText(TestDataTokenContext context, string alphabet)
    {
        var length = 8;

        if (context.Argument is { Length: > 0 } argument &&
            !int.TryParse(argument, NumberStyles.Integer, CultureInfo.InvariantCulture, out length))
        {
            throw context.Invalid($"'{argument}' is not a length.");
        }

        if (length is < 1 or > 4096)
        {
            throw context.Invalid($"a length of {length} is out of range (1 to 4096).");
        }

        return string.Create(length, alphabet, static (span, chars) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = chars[Random.Shared.Next(chars.Length)];
            }
        });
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

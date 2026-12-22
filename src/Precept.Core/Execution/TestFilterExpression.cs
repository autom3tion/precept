namespace Precept;

/// <summary>
/// A boolean expression over a test's categories, name and declaring class, in the shape teams
/// already write Gherkin tag filters: <c>@smoke</c>, <c>@smoke and not @slow</c>,
/// <c>(@api or @web) and not @wip</c>.
/// </summary>
/// <remarks>
/// <para>
/// A bare word is a category. <c>tag:</c>, <c>name:</c> and <c>class:</c> select what the word is
/// matched against — the test's categories, its display name, or its declaring type's name or full
/// name. The leading <c>@</c> on a tag is optional and matching is case-insensitive throughout, so
/// <c>@Smoke</c> and <c>smoke</c> select the same tests.
/// </para>
/// <para>
/// Every operand is a glob: <c>*</c> stands for any run of characters and <c>?</c> for one, so a
/// substring match is written <c>name:*checkout*</c>. A pattern with no wildcard in it is an exact
/// match. Wrap anything containing spaces in double quotes — <c>name:"A customer checks out"</c>.
/// </para>
/// </remarks>
public sealed class TestFilterExpression
{
    private readonly Node _root;

    private readonly IReadOnlyList<(string Text, Node Node)> _operands;

    private TestFilterExpression(Node root, IReadOnlyList<(string Text, Node Node)> operands, string text)
    {
        _root = root;
        _operands = operands;
        Text = text;
    }

    /// <summary>The expression as it was written.</summary>
    public string Text { get; }

    /// <summary>
    /// Parses <paramref name="expression"/>.
    /// </summary>
    /// <exception cref="FormatException">The expression is malformed.</exception>
    public static TestFilterExpression Parse(string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);

        if (string.IsNullOrWhiteSpace(expression))
        {
            throw new FormatException("A test filter cannot be empty.");
        }

        var tokens = Tokenize(expression);
        var parser = new Parser(tokens, expression);
        var root = parser.ParseExpression();
        parser.ExpectEnd();

        return new TestFilterExpression(root, parser.Operands, expression);
    }

    /// <summary>Attempts to parse <paramref name="expression"/>, reporting why it failed.</summary>
    public static bool TryParse(string expression, out TestFilterExpression? result, out string? error)
    {
        try
        {
            result = Parse(expression);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentNullException)
        {
            result = null;
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Evaluates the expression against a test's categories alone. A <c>name:</c> or <c>class:</c>
    /// predicate has nothing to match against here and evaluates to <see langword="false"/>.
    /// </summary>
    public bool Matches(IEnumerable<string> categories)
    {
        ArgumentNullException.ThrowIfNull(categories);
        return Matches(new TestFilterSubject(categories: categories));
    }

    /// <summary>Evaluates the expression against everything known about a test.</summary>
    public bool Matches(in TestFilterSubject subject) => _root.Evaluate(subject);

    /// <summary>
    /// The operands that match none of <paramref name="subjects"/> by themselves. A misspelled one is
    /// silent in a run: <c>smoke and not slwo</c> parses, selects tests, and excludes nothing.
    /// </summary>
    internal IReadOnlyList<string> OperandsMatchingNone(IReadOnlyCollection<TestFilterSubject> subjects) =>
        [.. _operands.Where(o => !subjects.Any(s => o.Node.Evaluate(s))).Select(o => o.Text).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <inheritdoc />
    public override string ToString() => Text;

    internal static string NormalizeTag(string tag) =>
        tag.StartsWith('@') ? tag[1..] : tag;

    private static List<Token> Tokenize(string expression)
    {
        var tokens = new List<Token>();
        var index = 0;

        while (index < expression.Length)
        {
            var c = expression[index];

            if (char.IsWhiteSpace(c))
            {
                index++;
                continue;
            }

            if (c == '(')
            {
                tokens.Add(Token.Operator(TokenKind.OpenParen, "(", index++));
                continue;
            }

            if (c == ')')
            {
                tokens.Add(Token.Operator(TokenKind.CloseParen, ")", index++));
                continue;
            }

            tokens.Add(ReadWord(expression, ref index));
        }

        return tokens;
    }

    /// <summary>
    /// Reads one operator or operand. A double-quoted run is taken verbatim, which is what lets a
    /// display name carry spaces, parentheses, or a word that would otherwise read as an operator.
    /// </summary>
    private static Token ReadWord(string expression, ref int index)
    {
        var start = index;
        var builder = new StringBuilder();
        var quoted = false;

        // A parenthesis inside quotes never reaches this condition: the quoted run below is consumed
        // whole, so grouping stays unambiguous while a name may still contain one.
        while (index < expression.Length && !char.IsWhiteSpace(expression[index]) &&
               expression[index] != '(' && expression[index] != ')')
        {
            if (expression[index] != '"')
            {
                builder.Append(expression[index++]);
                continue;
            }

            var close = expression.IndexOf('"', index + 1);
            if (close < 0)
            {
                throw Malformed(expression, "a '\"' is never closed", index);
            }

            builder.Append(expression, index + 1, close - index - 1);
            index = close + 1;
            quoted = true;
        }

        var word = builder.ToString();

        if (!quoted)
        {
            switch (word.ToLowerInvariant())
            {
                case "and" or "&&":
                    return Token.Operator(TokenKind.And, word, start);
                case "or" or "||":
                    return Token.Operator(TokenKind.Or, word, start);
                case "not" or "!":
                    return Token.Operator(TokenKind.Not, word, start);
            }
        }

        return ReadOperand(word, start);
    }

    /// <summary>
    /// Splits an operand into its predicate and its pattern. A word whose prefix is not one of the
    /// known predicates is a category, so a tag may contain a colon of its own.
    /// </summary>
    private static Token ReadOperand(string word, int position)
    {
        var colon = word.IndexOf(':');

        if (colon > 0)
        {
            var pattern = word[(colon + 1)..];

            switch (word[..colon].ToLowerInvariant())
            {
                case "tag":
                    return Token.Operand(PredicateKind.Tag, NormalizeTag(pattern), position);
                case "name":
                    return Token.Operand(PredicateKind.Name, pattern, position);
                case "class":
                    return Token.Operand(PredicateKind.Class, pattern, position);
            }
        }

        return Token.Operand(PredicateKind.Tag, NormalizeTag(word), position);
    }

    private static FormatException Malformed(string source, string problem, int position) =>
        new($"Invalid test filter '{source}': {problem} (position {position}).");

    private enum TokenKind
    {
        Operand,
        And,
        Or,
        Not,
        OpenParen,
        CloseParen,
    }

    private enum PredicateKind
    {
        Tag,
        Name,
        Class,
    }

    private readonly record struct Token(TokenKind Kind, PredicateKind Predicate, string Text, int Position)
    {
        public static Token Operator(TokenKind kind, string text, int position) =>
            new(kind, PredicateKind.Tag, text, position);

        public static Token Operand(PredicateKind predicate, string text, int position) =>
            new(TokenKind.Operand, predicate, text, position);
    }

    private abstract class Node
    {
        public abstract bool Evaluate(in TestFilterSubject subject);
    }

    private sealed class TagNode(Glob tag) : Node
    {
        public override bool Evaluate(in TestFilterSubject subject)
        {
            foreach (var category in subject.Categories)
            {
                if (tag.IsMatch(category))
                {
                    return true;
                }
            }

            return false;
        }
    }

    private sealed class NameNode(Glob name) : Node
    {
        public override bool Evaluate(in TestFilterSubject subject) => name.IsMatch(subject.DisplayName);
    }

    private sealed class ClassNode(Glob type) : Node
    {
        public override bool Evaluate(in TestFilterSubject subject) =>
            type.IsMatch(subject.ClassName) || type.IsMatch(subject.ClassFullName);
    }

    private sealed class NotNode(Node inner) : Node
    {
        public override bool Evaluate(in TestFilterSubject subject) => !inner.Evaluate(subject);
    }

    private sealed class AndNode(Node left, Node right) : Node
    {
        public override bool Evaluate(in TestFilterSubject subject) =>
            left.Evaluate(subject) && right.Evaluate(subject);
    }

    private sealed class OrNode(Node left, Node right) : Node
    {
        public override bool Evaluate(in TestFilterSubject subject) =>
            left.Evaluate(subject) || right.Evaluate(subject);
    }

    /// <summary>
    /// A <c>*</c>/<c>?</c> pattern. A pattern with no wildcard in it stays a string comparison, which
    /// is both faster and the overwhelmingly common case.
    /// </summary>
    private sealed class Glob
    {
        private readonly string _pattern;
        private readonly Regex? _regex;

        public Glob(string pattern)
        {
            _pattern = pattern;

            if (pattern.AsSpan().IndexOfAny('*', '?') >= 0)
            {
                var translated = Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal)
                                                      .Replace("\\?", ".", StringComparison.Ordinal);

                _regex = new Regex($"^{translated}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
        }

        public bool IsMatch(string? value)
        {
            if (value is null)
            {
                return false;
            }

            return _regex?.IsMatch(value) ?? string.Equals(_pattern, value, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Recursive descent over the usual precedence: <c>not</c> binds tightest, then <c>and</c>,
    /// then <c>or</c>.
    /// </summary>
    private sealed class Parser(List<Token> tokens, string source)
    {
        private readonly List<(string Text, Node Node)> _operands = [];
        private int _position;

        public IReadOnlyList<(string Text, Node Node)> Operands => _operands;

        public Node ParseExpression() => ParseOr();

        public void ExpectEnd()
        {
            if (_position < tokens.Count)
            {
                throw Error($"unexpected '{tokens[_position].Text}'", tokens[_position].Position);
            }
        }

        private Node ParseOr()
        {
            var left = ParseAnd();

            while (Current is { Kind: TokenKind.Or })
            {
                _position++;
                left = new OrNode(left, ParseAnd());
            }

            return left;
        }

        private Node ParseAnd()
        {
            var left = ParseUnary();

            while (Current is { Kind: TokenKind.And })
            {
                _position++;
                left = new AndNode(left, ParseUnary());
            }

            return left;
        }

        private Node ParseUnary()
        {
            if (Current is { Kind: TokenKind.Not })
            {
                _position++;
                return new NotNode(ParseUnary());
            }

            return ParsePrimary();
        }

        private Node ParsePrimary()
        {
            var token = Current ?? throw Error("the expression ends unexpectedly", source.Length);

            switch (token.Kind)
            {
                case TokenKind.Operand:
                    _position++;

                    if (token.Text.Length == 0)
                    {
                        throw Error("an operand is empty", token.Position);
                    }

                    var glob = new Glob(token.Text);

                    (string Text, Node Node) operand = token.Predicate switch
                    {
                        PredicateKind.Name => ($"name:{token.Text}", new NameNode(glob)),
                        PredicateKind.Class => ($"class:{token.Text}", new ClassNode(glob)),
                        _ => (token.Text, new TagNode(glob)),
                    };

                    _operands.Add(operand);
                    return operand.Node;

                case TokenKind.OpenParen:
                    _position++;
                    var inner = ParseOr();

                    if (Current is not { Kind: TokenKind.CloseParen })
                    {
                        throw Error("a '(' is never closed", token.Position);
                    }

                    _position++;
                    return inner;

                default:
                    throw Error($"'{token.Text}' is not an operand", token.Position);
            }
        }

        private Token? Current => _position < tokens.Count ? tokens[_position] : null;

        private FormatException Error(string problem, int position) => Malformed(source, problem, position);
    }
}

/// <summary>
/// What a <see cref="TestFilterExpression"/> is evaluated against: everything about one test that
/// the expression language can talk about.
/// </summary>
/// <remarks>
/// The test model itself is internal to the runner, so this is the shape the runner hands across.
/// A leading <c>@</c> is stripped from each category as it is taken in, matching how tags are
/// written in the expression. Anything left out simply matches nothing.
/// </remarks>
public readonly struct TestFilterSubject(
    string? displayName = null,
    string? className = null,
    string? classFullName = null,
    IEnumerable<string>? categories = null)
{
    private static readonly string[] NoCategories = [];

    /// <summary>The test's display name, as a test explorer shows it.</summary>
    public string? DisplayName { get; } = displayName;

    /// <summary>The declaring type's name, without its namespace.</summary>
    public string? ClassName { get; } = className;

    /// <summary>The declaring type's namespace-qualified name.</summary>
    public string? ClassFullName { get; } = classFullName;

    /// <summary>The test's categories, with any leading <c>@</c> removed.</summary>
    public IReadOnlyList<string> Categories { get; } = categories is null
        ? NoCategories
        : [.. categories.Select(TestFilterExpression.NormalizeTag)];
}

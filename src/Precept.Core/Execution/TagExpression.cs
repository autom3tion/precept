namespace Precept;

/// <summary>
/// A boolean expression over test categories, in the shape teams already write Gherkin tag filters:
/// <c>@smoke</c>, <c>@smoke and not @slow</c>, <c>(@api or @web) and not @wip</c>.
/// </summary>
/// <remarks>
/// The leading <c>@</c> is optional, and tag matching is case-insensitive, so <c>@Smoke</c> and
/// <c>smoke</c> select the same tests.
/// </remarks>
public sealed class TagExpression
{
    private readonly Node _root;

    private TagExpression(Node root, string text)
    {
        _root = root;
        Text = text;
    }

    /// <summary>The expression as it was written.</summary>
    public string Text { get; }

    /// <summary>
    /// Parses <paramref name="expression"/>.
    /// </summary>
    /// <exception cref="FormatException">The expression is malformed.</exception>
    public static TagExpression Parse(string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);

        if (string.IsNullOrWhiteSpace(expression))
        {
            throw new FormatException("A tag filter cannot be empty.");
        }

        var tokens = Tokenize(expression);
        var parser = new Parser(tokens, expression);
        var root = parser.ParseExpression();
        parser.ExpectEnd();

        return new TagExpression(root, expression);
    }

    /// <summary>Attempts to parse <paramref name="expression"/>, reporting why it failed.</summary>
    public static bool TryParse(string expression, out TagExpression? result, out string? error)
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

    /// <summary>Evaluates the expression against a test's categories.</summary>
    public bool Matches(IEnumerable<string> categories)
    {
        ArgumentNullException.ThrowIfNull(categories);

        var set = new HashSet<string>(categories.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        return _root.Evaluate(set);
    }

    /// <inheritdoc />
    public override string ToString() => Text;

    private static string Normalize(string tag) =>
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
                tokens.Add(new Token(TokenKind.OpenParen, "(", index++));
                continue;
            }

            if (c == ')')
            {
                tokens.Add(new Token(TokenKind.CloseParen, ")", index++));
                continue;
            }

            var start = index;
            while (index < expression.Length && !char.IsWhiteSpace(expression[index]) &&
                   expression[index] != '(' && expression[index] != ')')
            {
                index++;
            }

            var word = expression[start..index];

            tokens.Add(word.ToLowerInvariant() switch
            {
                "and" or "&&" => new Token(TokenKind.And, word, start),
                "or" or "||" => new Token(TokenKind.Or, word, start),
                "not" or "!" => new Token(TokenKind.Not, word, start),
                _ => new Token(TokenKind.Tag, Normalize(word), start),
            });
        }

        return tokens;
    }

    private enum TokenKind
    {
        Tag,
        And,
        Or,
        Not,
        OpenParen,
        CloseParen,
    }

    private readonly record struct Token(TokenKind Kind, string Text, int Position);

    private abstract class Node
    {
        public abstract bool Evaluate(HashSet<string> categories);
    }

    private sealed class TagNode(string tag) : Node
    {
        public override bool Evaluate(HashSet<string> categories) => categories.Contains(tag);
    }

    private sealed class NotNode(Node inner) : Node
    {
        public override bool Evaluate(HashSet<string> categories) => !inner.Evaluate(categories);
    }

    private sealed class AndNode(Node left, Node right) : Node
    {
        public override bool Evaluate(HashSet<string> categories) =>
            left.Evaluate(categories) && right.Evaluate(categories);
    }

    private sealed class OrNode(Node left, Node right) : Node
    {
        public override bool Evaluate(HashSet<string> categories) =>
            left.Evaluate(categories) || right.Evaluate(categories);
    }

    /// <summary>
    /// Recursive descent over the usual precedence: <c>not</c> binds tightest, then <c>and</c>,
    /// then <c>or</c>.
    /// </summary>
    private sealed class Parser(List<Token> tokens, string source)
    {
        private int _position;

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
                case TokenKind.Tag:
                    _position++;
                    return new TagNode(token.Text);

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
                    throw Error($"'{token.Text}' is not a tag", token.Position);
            }
        }

        private Token? Current => _position < tokens.Count ? tokens[_position] : null;

        private FormatException Error(string problem, int position) =>
            new($"Invalid tag filter '{source}': {problem} (position {position}).");
    }
}

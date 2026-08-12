namespace Precept.Tests;

[TestSuite("Test filter expressions")]
[TestCategory("unit")]
public class TestFilterExpressionTests
{
    private static TestFilterSubject Subject(
        string? name = null,
        string? className = null,
        string? classFullName = null,
        params string[] categories) =>
        new(name, className, classFullName, categories);

    [Test("A bare tag matches when present")]
    [TestCase("smoke", "smoke", true)]
    [TestCase("@smoke", "smoke", true)]
    [TestCase("smoke", "@smoke", true)]
    [TestCase("SMOKE", "smoke", true)]
    [TestCase("smoke", "slow", false)]
    [TestCase("tag:smoke", "smoke", true, DisplayName = "the explicit tag: prefix means the same thing")]
    public void BareTag(string expression, string category, bool expected) =>
        Check.Equal(
            expected,
            TestFilterExpression.Parse(expression).Matches([category]),
            $"'{expression}' against '{category}'");

    [Test("and requires both tags")]
    public void And()
    {
        var filter = TestFilterExpression.Parse("smoke and api");

        Check.True(filter.Matches(["smoke", "api"]), "both tags present");
        Check.False(filter.Matches(["smoke"]), "only one tag present");
        Check.False(filter.Matches([]), "no tags present");
    }

    [Test("or accepts either tag")]
    public void Or()
    {
        var filter = TestFilterExpression.Parse("smoke or api");

        Check.True(filter.Matches(["api"]), "second tag present");
        Check.True(filter.Matches(["smoke", "slow"]), "first tag present among others");
        Check.False(filter.Matches(["slow"]), "neither tag present");
    }

    [Test("not inverts the operand")]
    public void Not()
    {
        var filter = TestFilterExpression.Parse("not wip");

        Check.True(filter.Matches(["smoke"]), "tag absent");
        Check.False(filter.Matches(["wip"]), "tag present");
    }

    [Test("not binds tighter than and, which binds tighter than or")]
    public void Precedence()
    {
        // Reads as: (smoke and (not slow)) or critical
        var filter = TestFilterExpression.Parse("smoke and not slow or critical");

        Check.True(filter.Matches(["smoke"]), "smoke without slow");
        Check.False(filter.Matches(["smoke", "slow"]), "smoke with slow, and not critical");
        Check.True(filter.Matches(["smoke", "slow", "critical"]), "critical wins through the or");
    }

    [Test("Parentheses override precedence")]
    public void Parentheses()
    {
        var filter = TestFilterExpression.Parse("(smoke or api) and not wip");

        Check.True(filter.Matches(["api"]), "api and not wip");
        Check.False(filter.Matches(["api", "wip"]), "wip excludes");
        Check.False(filter.Matches(["other"]), "neither smoke nor api");
    }

    [Test("Symbolic operators are accepted")]
    public void SymbolicOperators()
    {
        Check.True(TestFilterExpression.Parse("smoke && api").Matches(["smoke", "api"]), "&& means and");
        Check.True(TestFilterExpression.Parse("smoke || api").Matches(["api"]), "|| means or");
        Check.True(TestFilterExpression.Parse("! wip").Matches(["smoke"]), "! means not");
    }

    [Test("name: matches the display name")]
    [TestCase("name:Checkout", "Checkout", true)]
    [TestCase("name:checkout", "Checkout", true, DisplayName = "matching ignores case")]
    [TestCase("name:Checkout", "Checkout with PayPal", false, DisplayName = "a pattern without wildcards is exact")]
    [TestCase("name:*PayPal*", "Checkout with PayPal", true)]
    [TestCase("name:Checkout*", "Checkout with PayPal", true)]
    [TestCase("name:*PayPal*", "Checkout with a card", false)]
    [TestCase("name:Checkout?", "Checkouts", true, DisplayName = "? stands for one character")]
    [TestCase("name:Checkout?", "Checkout", false)]
    public void NamePredicate(string expression, string displayName, bool expected) =>
        Check.Equal(
            expected,
            TestFilterExpression.Parse(expression).Matches(Subject(name: displayName)),
            $"'{expression}' against '{displayName}'");

    [Test("class: matches either the class name or its full name")]
    public void ClassPredicate()
    {
        var subject = Subject(className: "LegacyTests", classFullName: "Shop.Tests.LegacyTests");

        Check.True(TestFilterExpression.Parse("class:LegacyTests").Matches(subject), "the bare name");
        Check.True(TestFilterExpression.Parse("class:Shop.Tests.LegacyTests").Matches(subject), "the full name");
        Check.True(TestFilterExpression.Parse("class:*.Legacy*").Matches(subject), "a glob over the full name");
        Check.False(TestFilterExpression.Parse("class:CheckoutTests").Matches(subject), "a different class");
    }

    [Test("A quoted operand may contain spaces, parentheses and operator words")]
    public void QuotedOperands()
    {
        var subject = Subject(name: "A customer checks out (with a card) or not");

        Check.True(TestFilterExpression.Parse("name:\"A customer checks out (with a card) or not\"").Matches(subject), "quoted verbatim");
        Check.True(TestFilterExpression.Parse("name:\"A customer checks out*\"").Matches(subject), "quoting and globbing combine");
        Check.False(TestFilterExpression.Parse("name:\"A customer checks out\"").Matches(subject), "still an exact match");
    }

    [Test("Predicates combine with the operators")]
    public void PredicatesCombine()
    {
        var filter = TestFilterExpression.Parse("smoke and not (name:*PayPal* or class:*.LegacyTests)");

        Check.True(
            filter.Matches(Subject("Checkout with a card", "CheckoutTests", "Shop.Tests.CheckoutTests", "smoke")),
            "tagged smoke, and neither exclusion applies");

        Check.False(
            filter.Matches(Subject("Checkout with PayPal", "CheckoutTests", "Shop.Tests.CheckoutTests", "smoke")),
            "the name is excluded");

        Check.False(
            filter.Matches(Subject("Checkout with a card", "LegacyTests", "Shop.Tests.LegacyTests", "smoke")),
            "the class is excluded");
    }

    [Test("A predicate with nothing to match against is false, not a match")]
    public void UnknownSubjectDoesNotMatch()
    {
        // The categories-only overload is what a caller with no test model uses; a name predicate
        // there has to fail rather than quietly pass and take the whole suite with it.
        Check.False(TestFilterExpression.Parse("name:*").Matches(["smoke"]), "no name is available");
        Check.True(TestFilterExpression.Parse("not name:*").Matches(["smoke"]), "and inverts to true");
    }

    [Test("Malformed expressions are rejected with a useful message")]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("and smoke")]
    [TestCase("smoke and")]
    [TestCase("(smoke")]
    [TestCase("smoke)")]
    [TestCase("not")]
    [TestCase("name:\"unclosed")]
    [TestCase("name:")]
    public void Malformed(string expression)
    {
        Check.False(TestFilterExpression.TryParse(expression, out _, out var error), $"'{expression}' should not parse");
        Check.True(!string.IsNullOrWhiteSpace(error), "an explanation is provided");
    }

    [Test("A parsed expression reports the text it was built from")]
    public void KeepsText() =>
        Check.Equal(
            "smoke and not slow",
            TestFilterExpression.Parse("smoke and not slow").Text,
            "Text round-trips");
}

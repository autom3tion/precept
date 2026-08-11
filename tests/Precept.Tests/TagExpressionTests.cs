namespace Precept.Tests;

[PreceptFeature("Tag expressions")]
[PreceptCategory("unit")]
public class TagExpressionTests
{
    [PreceptScenario("A bare tag matches when present")]
    [PreceptRow("smoke", "smoke", true)]
    [PreceptRow("@smoke", "smoke", true)]
    [PreceptRow("smoke", "@smoke", true)]
    [PreceptRow("SMOKE", "smoke", true)]
    [PreceptRow("smoke", "slow", false)]
    public void BareTag(string expression, string category, bool expected) =>
        Check.Equal(expected, TagExpression.Parse(expression).Matches([category]), $"'{expression}' against '{category}'");

    [PreceptScenario("and requires both tags")]
    public void And()
    {
        var filter = TagExpression.Parse("smoke and api");

        Check.True(filter.Matches(["smoke", "api"]), "both tags present");
        Check.False(filter.Matches(["smoke"]), "only one tag present");
        Check.False(filter.Matches([]), "no tags present");
    }

    [PreceptScenario("or accepts either tag")]
    public void Or()
    {
        var filter = TagExpression.Parse("smoke or api");

        Check.True(filter.Matches(["api"]), "second tag present");
        Check.True(filter.Matches(["smoke", "slow"]), "first tag present among others");
        Check.False(filter.Matches(["slow"]), "neither tag present");
    }

    [PreceptScenario("not inverts the operand")]
    public void Not()
    {
        var filter = TagExpression.Parse("not wip");

        Check.True(filter.Matches(["smoke"]), "tag absent");
        Check.False(filter.Matches(["wip"]), "tag present");
    }

    [PreceptScenario("not binds tighter than and, which binds tighter than or")]
    public void Precedence()
    {
        // Reads as: (smoke and (not slow)) or critical
        var filter = TagExpression.Parse("smoke and not slow or critical");

        Check.True(filter.Matches(["smoke"]), "smoke without slow");
        Check.False(filter.Matches(["smoke", "slow"]), "smoke with slow, and not critical");
        Check.True(filter.Matches(["smoke", "slow", "critical"]), "critical wins through the or");
    }

    [PreceptScenario("Parentheses override precedence")]
    public void Parentheses()
    {
        var filter = TagExpression.Parse("(smoke or api) and not wip");

        Check.True(filter.Matches(["api"]), "api and not wip");
        Check.False(filter.Matches(["api", "wip"]), "wip excludes");
        Check.False(filter.Matches(["other"]), "neither smoke nor api");
    }

    [PreceptScenario("Symbolic operators are accepted")]
    public void SymbolicOperators()
    {
        Check.True(TagExpression.Parse("smoke && api").Matches(["smoke", "api"]), "&& means and");
        Check.True(TagExpression.Parse("smoke || api").Matches(["api"]), "|| means or");
        Check.True(TagExpression.Parse("! wip").Matches(["smoke"]), "! means not");
    }

    [PreceptScenario("Malformed expressions are rejected with a useful message")]
    [PreceptRow("")]
    [PreceptRow("   ")]
    [PreceptRow("and smoke")]
    [PreceptRow("smoke and")]
    [PreceptRow("(smoke")]
    [PreceptRow("smoke)")]
    [PreceptRow("not")]
    public void Malformed(string expression)
    {
        Check.False(TagExpression.TryParse(expression, out _, out var error), $"'{expression}' should not parse");
        Check.True(!string.IsNullOrWhiteSpace(error), "an explanation is provided");
    }

    [PreceptScenario("A parsed expression reports the text it was built from")]
    public void KeepsText() =>
        Check.Equal("smoke and not slow", TagExpression.Parse("smoke and not slow").Text, "Text round-trips");
}

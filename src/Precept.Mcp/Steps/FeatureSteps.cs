using Gherkin;
using global::Reqnroll.Bindings;
using global::Reqnroll.Configuration;
using global::Reqnroll.Parser;
using Ast = Gherkin.Ast;

namespace Precept.Mcp.Steps;

/// <summary>One step as a run would execute it, with the values of its example row filled in.</summary>
internal sealed record FeatureStep(
    string File,
    int Line,
    StepDefinitionType Type,
    string Text,
    object? Argument,
    StepContext Scope,
    CultureInfo Culture);

/// <summary>The steps of a feature file, in the form Reqnroll matches them.</summary>
internal static class FeatureSteps
{
    /// <exception cref="ParserException">The file is not valid Gherkin.</exception>
    public static IReadOnlyList<FeatureStep> Read(string file, ReqnrollConfiguration configuration)
    {
        var dialects = new ReqnrollGherkinDialectProvider(configuration.FeatureLanguage.Name);
        using var reader = new StreamReader(file);
        var feature = new Parser().Parse(new TokenScanner(reader), new TokenMatcher(dialects)).Feature;

        if (feature is null)
        {
            return [];
        }

        var language = CultureInfo.GetCultureInfo(feature.Language);
        var walk = new Walk(
            file,
            feature.Name,
            dialects.GetDialect(feature.Language, null),
            language,
            configuration.BindingCulture ?? language);

        return [.. walk.Children(feature.Children, Names(feature.Tags), [])];
    }

    /// <summary>Which of Given, When and Then a keyword stands for, or null for one that repeats the last.</summary>
    /// <remarks>"And" comes first, as it does in Reqnroll: <c>*</c> is among the keywords of every kind.</remarks>
    public static StepDefinitionType? TypeOf(GherkinDialect dialect, string keyword) =>
        dialect.AndStepKeywords.Contains(keyword) ? null
            : dialect.GivenStepKeywords.Contains(keyword) ? StepDefinitionType.Given
            : dialect.WhenStepKeywords.Contains(keyword) ? StepDefinitionType.When
            : dialect.ThenStepKeywords.Contains(keyword) ? StepDefinitionType.Then
            : null;

    private static string[] Names(IEnumerable<Ast.Tag> tags) => [.. tags.Select(t => t.Name.TrimStart('@'))];

    private sealed record Walk(string File, string Feature, GherkinDialect Dialect, CultureInfo Language, CultureInfo Culture)
    {
        public IEnumerable<FeatureStep> Children(IEnumerable<Ast.IHasLocation> children, string[] tags, Ast.Background[] backgrounds)
        {
            foreach (var child in children)
            {
                switch (child)
                {
                    case Ast.Background background:
                        backgrounds = [.. backgrounds, background];
                        break;

                    case Ast.Rule rule:
                        foreach (var step in Children(rule.Children, [.. tags, .. Names(rule.Tags)], backgrounds))
                        {
                            yield return step;
                        }

                        break;

                    case Ast.Scenario scenario:
                        foreach (var step in Scenario(scenario, [.. tags, .. Names(scenario.Tags)], backgrounds))
                        {
                            yield return step;
                        }

                        break;
                }
            }
        }

        private IEnumerable<FeatureStep> Scenario(Ast.Scenario scenario, string[] tags, Ast.Background[] backgrounds)
        {
            var examples = scenario.Examples.ToArray();
            if (examples.Length == 0)
            {
                return Steps(scenario, tags, backgrounds, []);
            }

            return
                from table in examples
                let names = table.TableHeader?.Cells.Select(c => c.Value).ToArray() ?? []
                from row in table.TableBody ?? []
                let values = names.Zip(row.Cells.Select(c => c.Value)).ToArray()
                from step in Steps(scenario, [.. tags, .. Names(table.Tags)], backgrounds, values)
                select step;
        }

        private IEnumerable<FeatureStep> Steps(
            Ast.Scenario scenario,
            string[] tags,
            Ast.Background[] backgrounds,
            (string Name, string Value)[] values)
        {
            var scope = new StepContext(Feature, scenario.Name, tags, Language);

            // A background runs with the scenario, so a scope sees the scenario's tags and title.
            return backgrounds.SelectMany(b => Steps(b.Steps, scope, [])).Concat(Steps(scenario.Steps, scope, values));
        }

        private IEnumerable<FeatureStep> Steps(IEnumerable<Ast.Step> steps, StepContext scope, (string Name, string Value)[] values)
        {
            var type = StepDefinitionType.Given;
            foreach (var step in steps)
            {
                type = TypeOf(Dialect, step.Keyword) ?? type;
                object? argument = step.Argument switch
                {
                    Ast.DocString doc => Fill(doc.Content, values),
                    Ast.DataTable table => new global::Reqnroll.DataTable([.. table.Rows.First().Cells.Select((_, i) => $"{i}")]),
                    _ => null,
                };

                yield return new FeatureStep(File, step.Location.Line, type, Fill(step.Text, values), argument, scope, Culture);
            }
        }

        private static string Fill(string text, (string Name, string Value)[] values) =>
            values.Aggregate(text, (filled, value) => filled.Replace($"<{value.Name}>", value.Value, StringComparison.Ordinal));
    }
}

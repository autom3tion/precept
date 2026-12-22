namespace Precept.Tests;

/// <summary>Covers what every MCP tool declares, and what a call with wrong arguments is answered.</summary>
[TestSuite("MCP tool arguments")]
[TestCategory("unit")]
public class McpToolArgumentsTests
{
    private static readonly JsonElement Schema = JsonElement.Parse("""
        {
          "type": "object",
          "properties": { "expression": { "type": "string" }, "projectPath": { "type": ["string", "null"] } },
          "required": ["expression"]
        }
        """);

    [Test("Every tool is marked read-only, so a client need not ask before each call")]
    public void EveryToolIsReadOnly()
    {
        var tools = typeof(FilterTools).Assembly.GetTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>())
            .OfType<McpServerToolAttribute>()
            .ToArray();

        Check.True(tools.Length > 0, "the tools are found");

        foreach (var tool in tools)
        {
            Check.True(tool.ReadOnly, $"{tool.Name} says it only reads");
        }
    }

    [Test("A misnamed argument is answered with the one that is missing and the ones there are")]
    public void MisnamedArgument()
    {
        var problem = Problem("""{ "filter": "smoke" }""") ?? "";

        Check.Contains("`expression` is required", problem, "the missing argument is named");
        Check.Contains("`filter` is not an argument", problem, "and so is the wrong one");
        Check.Contains("`projectPath` (optional)", problem, "and the answer lists what the tool takes");
    }

    [Test("A call without any arguments names the required one")]
    public void NoArguments() =>
        Check.Contains("`expression` is required", ToolArguments.Problem("tool", Schema, null) ?? "", "nothing was given");

    [Test("A value of the wrong type is named")]
    public void WrongType()
    {
        Check.Contains("`expression` cannot be a number", Problem("""{ "expression": 1 }""") ?? "", "a number is not a string");
        Check.Contains("`expression` cannot be null", Problem("""{ "expression": null }""") ?? "", "a required one has no null");
    }

    [Test("Arguments the tool can be invoked with are let through")]
    public void GoodArguments()
    {
        Check.True(Problem("""{ "expression": "smoke" }""") is null, "an optional argument may be left out");
        Check.True(Problem("""{ "expression": "smoke", "projectPath": null }""") is null, "or be null");
        Check.True(Problem("""{ "expression": "smoke", "extra": 1 }""") is null, "an extra one does no harm");
    }

    private static string? Problem(string arguments) =>
        ToolArguments.Problem("tool", Schema, JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments));
}

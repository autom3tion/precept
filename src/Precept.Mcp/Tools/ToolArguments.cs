namespace Precept.Mcp.Tools;

/// <summary>Says what is wrong with a call's arguments, before the tool is invoked.</summary>
/// <remarks>
/// The SDK hides the message of an exception it did not expect, and a missing argument is one: the
/// caller reads only "An error occurred invoking", which does not tell an agent what to correct.
/// </remarks>
internal static class ToolArguments
{
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Check(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        (context, cancellationToken) =>
        {
            if (context.MatchedPrimitive is McpServerTool { ProtocolTool: var tool } &&
                Problem(tool.Name, tool.InputSchema, context.Params?.Arguments) is { } problem)
            {
                return ValueTask.FromResult(new CallToolResult
                {
                    IsError = true,
                    Content = [new TextContentBlock { Text = problem }],
                });
            }

            return next(context, cancellationToken);
        };

    /// <summary>What to correct, or null when the tool can be invoked.</summary>
    public static string? Problem(string tool, JsonElement schema, IDictionary<string, JsonElement>? arguments)
    {
        var given = arguments ?? new Dictionary<string, JsonElement>();
        var known = schema.TryGetProperty("properties", out var properties)
            ? properties.EnumerateObject().ToArray()
            : [];
        var required = schema.TryGetProperty("required", out var names)
            ? names.EnumerateArray().Select(name => name.GetString()!).ToArray()
            : [];

        var problems = required
            .Where(name => !given.ContainsKey(name))
            .Select(name => $"`{name}` is required and was not given.")
            .Concat(known
                .Where(property => given.TryGetValue(property.Name, out var value) && !Accepts(property.Value, value))
                .Select(property => $"`{property.Name}` cannot be {Describe(given[property.Name])}."))
            .ToList();

        if (problems.Count == 0)
        {
            return null;
        }

        // Only beside another problem: some clients add arguments of their own, and those do no harm.
        problems.AddRange(given.Keys
            .Where(name => known.All(property => property.Name != name))
            .Select(name => $"`{name}` is not an argument of this tool."));

        var accepted = known.Select(property =>
            $"`{property.Name}` ({(required.Contains(property.Name) ? "required" : "optional")})");

        return $"{tool} was not run. {string.Join(' ', problems)} It takes {string.Join(", ", accepted)}.";
    }

    // Every argument is a string so far. A type this does not know is left for the SDK to bind.
    private static bool Accepts(JsonElement property, JsonElement value)
    {
        if (!property.TryGetProperty("type", out var type))
        {
            return true;
        }

        string?[] types = type.ValueKind == JsonValueKind.Array
            ? [.. type.EnumerateArray().Select(item => item.GetString())]
            : [type.GetString()];

        return value.ValueKind switch
        {
            JsonValueKind.String => true,
            JsonValueKind.Null => types.Contains("null"),
            _ => types.Any(name => name is not ("string" or "null")),
        };
    }

    private static string Describe(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => "null",
        JsonValueKind.Number => "a number",
        JsonValueKind.True or JsonValueKind.False => "a boolean",
        JsonValueKind.Array => "an array",
        _ => "an object",
    };
}

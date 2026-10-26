using Precept.Tooling.Projects;

namespace Precept.Tests;

/// <summary>
/// Covers the project-reading types shared between the two tools, now that they live in
/// <c>Precept.Tooling</c> rather than inside the MCP server.
/// </summary>
[TestSuite("Tooling")]
[TestCategory("unit")]
public class ToolingTests
{
    [Test("A project's built app and target frameworks come from MSBuild")]
    public async Task TargetPathAndFrameworks()
    {
        using var project = new McpProject()
            .Property("TargetPath", "/src/Consumer/bin/Debug/net10.0/Consumer.dll")
            .Property("TargetFrameworks", "net10.0;net9.0");

        var context = await project.LoadAsync();

        Check.Equal("/src/Consumer/bin/Debug/net10.0/Consumer.dll", context.TargetPath, "the app to run");
        Check.Equal("net10.0,net9.0", string.Join(",", context.TargetFrameworks), "every framework, in order");
    }
}

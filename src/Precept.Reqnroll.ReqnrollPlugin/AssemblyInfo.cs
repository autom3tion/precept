// The framework's own suite covers how the Reqnroll section is written onto Reqnroll's
// configuration; nothing a consumer writes needs to reach that.
[assembly: InternalsVisibleTo("Precept.Tests")]

// The MCP server matches steps with the configuration a run would have.
[assembly: InternalsVisibleTo("Precept.Mcp")]

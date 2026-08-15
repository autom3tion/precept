using System.Runtime.CompilerServices;

// The MCP server explains this module to an agent, and answers "which set does this type read?" by
// running the real naming convention rather than carrying a second description of it that could
// drift.
[assembly: InternalsVisibleTo("Precept.Mcp")]

using System.Runtime.CompilerServices;

// The runner drives the internals of PreceptTestContext — entering the ambient scope and recording
// the outcome — without those becoming part of the public API that test authors see.
[assembly: InternalsVisibleTo("Precept.TestPlatform")]
[assembly: InternalsVisibleTo("Precept.Tests")]

// The dashboard tool compiles against the same protocol records as the runner, so the two cannot
// drift apart; the protocol is not part of the API a test author sees.
[assembly: InternalsVisibleTo("Precept.Dashboard")]

// The MCP server says which variables a file holds, and has to read it exactly as the runner will.
[assembly: InternalsVisibleTo("Precept.Mcp")]

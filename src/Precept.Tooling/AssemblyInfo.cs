using System.Runtime.CompilerServices;

// Everything here is internal: the two tools are its only consumers, and the framework's own suite tests it.
[assembly: InternalsVisibleTo("Precept.Mcp")]
[assembly: InternalsVisibleTo("Precept.Dashboard")]
[assembly: InternalsVisibleTo("Precept.Tests")]

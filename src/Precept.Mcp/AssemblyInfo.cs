using System.Runtime.CompilerServices;

// The server's types are all internal — nothing consumes this assembly as a library, only the tool
// command does. The framework's own suite is the exception.
[assembly: InternalsVisibleTo("Precept.Tests")]

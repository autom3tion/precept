using System.Runtime.CompilerServices;

// The framework's own test suite drives the discoverer and executor directly, rather than only
// observing them through a full test run.
[assembly: InternalsVisibleTo("Precept.Tests")]

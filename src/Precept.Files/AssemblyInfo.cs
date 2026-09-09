using System.Runtime.CompilerServices;

// The suite drives path resolution and the row conversions directly, without the test author's
// entry points becoming responsible for every edge of them.
[assembly: InternalsVisibleTo("Precept.Tests")]

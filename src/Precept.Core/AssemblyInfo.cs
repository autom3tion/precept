using System.Runtime.CompilerServices;

// The runner drives the internals of PreceptTestContext — entering the ambient scope and recording
// the outcome — without those becoming part of the public API that test authors see.
[assembly: InternalsVisibleTo("Precept.TestPlatform")]
[assembly: InternalsVisibleTo("Precept.Tests")]

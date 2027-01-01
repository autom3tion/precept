// The builder is a tool nothing references, so its types are internal. The framework's own suite is
// the exception: it checks what the site publishes for coding agents.
[assembly: InternalsVisibleTo("Precept.Tests")]

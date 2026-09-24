namespace Precept.Dashboard.Projects;

public sealed record SourceBlock(int StartLine, IReadOnlyList<string> Lines, int? MarkLine);

public sealed record TestSource(
    string Language,
    string File,
    string AbsolutePath,
    int Line,
    SourceBlock Block,
    SourceBlock? Background,
    SourceBlock? Whole,
    int? ExampleRow,
    bool Approximate);

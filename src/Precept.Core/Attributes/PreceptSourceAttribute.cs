namespace Precept;

/// <summary>
/// Points a test at the source that declares it. The Reqnroll generator emits this with the
/// <c>.feature</c> file path and the scenario's line, so IDE test explorers navigate to the
/// Gherkin rather than to generated code.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class PreceptSourceAttribute : Attribute
{
    public PreceptSourceAttribute(string filePath, int line)
    {
        FilePath = filePath;
        Line = line;
    }

    /// <summary>Path to the declaring file, absolute or relative to the project directory.</summary>
    public string FilePath { get; }

    /// <summary>1-based line number of the declaration.</summary>
    public int Line { get; }
}

using System.ComponentModel;

namespace Precept.Generated;

/// <summary>
/// Points a test at the source that declares it. The Reqnroll generator emits this with the
/// <c>.feature</c> file path and the scenario's line, so IDE test explorers navigate to the
/// Gherkin rather than to generated code.
/// <para>
/// Generator plumbing rather than something to write by hand: it has to be public because the
/// generated code lives in the consumer's own assembly, but it sits in its own namespace and out
/// of IntelliSense so it does not compete with the attributes tests are actually written with.
/// </para>
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class TestSourceAttribute : Attribute
{
    public TestSourceAttribute(string filePath, int line)
    {
        FilePath = filePath;
        Line = line;
    }

    /// <summary>Path to the declaring file, absolute or relative to the project directory.</summary>
    public string FilePath { get; }

    /// <summary>1-based line number of the declaration.</summary>
    public int Line { get; }
}

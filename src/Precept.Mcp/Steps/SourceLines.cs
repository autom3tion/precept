using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Precept.Mcp.Steps;

/// <summary>A line of a source file.</summary>
internal sealed record SourceLine(string File, int Line);

/// <summary>Where each method of an assembly begins, out of its debug symbols.</summary>
internal static class SourceLines
{
    /// <summary>The lines by the method's metadata token. Empty when there are no portable symbols.</summary>
    public static IReadOnlyDictionary<int, SourceLine> Read(string assemblyPath)
    {
        var lines = new Dictionary<int, SourceLine>();

        try
        {
            using var assembly = new PEReader(File.OpenRead(assemblyPath));
            if (!assembly.TryOpenAssociatedPortablePdb(
                    assemblyPath,
                    path => File.Exists(path) ? File.OpenRead(path) : null,
                    out var provider,
                    out _))
            {
                return lines;
            }

            using (provider)
            {
                Read(provider!.GetMetadataReader(), lines);
            }
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
        {
            // Without symbols a definition is still named by its class and method.
        }

        return lines;
    }

    private static void Read(MetadataReader symbols, Dictionary<int, SourceLine> lines)
    {
        foreach (var handle in symbols.MethodDebugInformation)
        {
            var method = symbols.GetMethodDebugInformation(handle);
            var points = method.GetSequencePoints().Where(p => !p.IsHidden).ToArray();
            if (points.Length == 0)
            {
                continue;
            }

            // The body of an async method is in a state machine, which knows the method it came from.
            var definition = handle.ToDefinitionHandle();
            var kickoff = method.GetStateMachineKickoffMethod();
            var first = points[0];
            var document = first.Document.IsNil ? method.Document : first.Document;

            lines[MetadataTokens.GetToken(kickoff.IsNil ? definition : kickoff)] =
                new SourceLine(symbols.GetString(symbols.GetDocument(document).Name), first.StartLine);
        }
    }
}

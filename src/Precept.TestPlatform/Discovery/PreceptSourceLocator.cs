using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;

namespace Precept.TestPlatform.Discovery;

/// <summary>A place in a source file: an absolute path and a 1-based line.</summary>
internal readonly record struct PreceptSourceLocation(string? FilePath, int Line)
{
    public static PreceptSourceLocation None => default;

    public bool IsKnown => !string.IsNullOrEmpty(FilePath);
}

/// <summary>
/// Finds the file and line a test was written at, so IDE test explorers can navigate to it.
/// <para>
/// The lookup reads the assembly's portable PDB. That is what makes Gherkin navigation work:
/// Reqnroll's code-behind carries <c>#line</c> directives pointing back into the <c>.feature</c>
/// file, so the sequence points the compiler recorded for a scenario method name the feature file
/// and the <c>Scenario:</c> line — not the generated C#. Plain C# tests resolve to their own
/// source the same way, with no attributes needed.
/// </para>
/// </summary>
internal static class PreceptSourceLocator
{
    /// <summary>How far up from the test binary to look for a project-relative path.</summary>
    private const int ProbeDepth = 8;

    private static readonly ConcurrentDictionary<Assembly, MetadataReaderProvider?> Symbols = new();
    private static readonly ConcurrentDictionary<MethodInfo, PreceptSourceLocation> Locations = new();

    /// <summary>
    /// Resolves the source location of a method from debug symbols, or
    /// <see cref="PreceptSourceLocation.None"/> when the assembly ships without readable symbols.
    /// </summary>
    public static PreceptSourceLocation Locate(MethodInfo method)
    {
        ArgumentNullException.ThrowIfNull(method);
        return Locations.GetOrAdd(method, static m => ReadFirstSequencePoint(m));
    }

    /// <summary>
    /// Turns a path recorded in <see cref="PreceptSourceAttribute"/> into one an editor can open.
    /// The Reqnroll generator writes project-relative paths so that generated code stays free of
    /// machine-specific directories; this puts the directory back.
    /// </summary>
    /// <param name="declared">The path as written in the attribute, absolute or project-relative.</param>
    /// <param name="symbolPath">The absolute path debug symbols gave for the same method, if any.</param>
    public static string MakeNavigable(string declared, string? symbolPath)
    {
        if (string.IsNullOrEmpty(declared) || Path.IsPathRooted(declared))
        {
            return declared;
        }

        // Symbols already hold the absolute path of this very file in the common case: the
        // attribute says 'Features/Sign-in.feature' and the PDB says '/repo/Tests/Features/Sign-in.feature'.
        // A deterministic build rewrites those paths to a placeholder root, so the file has to be
        // there before the symbol path is believed.
        if (symbolPath is not null && EndsWithPath(symbolPath, declared) && File.Exists(symbolPath))
        {
            return symbolPath;
        }

        // Otherwise walk up from the test binary looking for the project directory the path is relative to.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < ProbeDepth && directory is not null; depth++, directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, declared);
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return declared;
    }

    /// <summary>True when both paths name the same file, allowing for separator and case differences.</summary>
    public static bool SameFile(string? left, string? right)
    {
        if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
        {
            return false;
        }

        return string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reads the first visible sequence point of a method's body. For an <c>async</c> or iterator
    /// method the body lives on the compiler-generated state machine, so follow that first.
    /// </summary>
    private static PreceptSourceLocation ReadFirstSequencePoint(MethodInfo method)
    {
        try
        {
            var body = StateMachineBody(method) ?? method;
            var provider = Symbols.GetOrAdd(body.Module.Assembly, static a => OpenSymbols(a));
            if (provider is null)
            {
                return PreceptSourceLocation.None;
            }

            var reader = provider.GetMetadataReader();
            var definition = MetadataTokens.MethodDefinitionHandle(body.MetadataToken);

            // A PDB from a different build of the assembly can be short of the row this token
            // needs; reading past the table would throw rather than simply miss.
            var row = MetadataTokens.GetRowNumber(definition);
            if (row < 1 || row > reader.MethodDebugInformation.Count)
            {
                return PreceptSourceLocation.None;
            }

            var debugInformation = reader.GetMethodDebugInformation(definition.ToDebugInformationHandle());

            foreach (var point in debugInformation.GetSequencePoints())
            {
                // Everything the generator wrapped in '#line hidden' — Reqnroll's scenario
                // bookkeeping, the compiler's state-machine dispatch — is skipped, which leaves
                // the first statement the author actually wrote.
                if (point.IsHidden)
                {
                    continue;
                }

                var path = reader.GetString(reader.GetDocument(point.Document).Name);
                return new PreceptSourceLocation(path, point.StartLine);
            }

            return PreceptSourceLocation.None;
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            // Navigation is a convenience: a missing, mismatched or unreadable PDB must never
            // stop discovery.
            return PreceptSourceLocation.None;
        }
    }

    private static MethodInfo? StateMachineBody(MethodInfo method) =>
        method.GetCustomAttribute<StateMachineAttribute>(inherit: false)?.StateMachineType
            ?.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    /// <summary>Opens the assembly's portable PDB, whether it sits beside the binary or inside it.</summary>
    private static MetadataReaderProvider? OpenSymbols(Assembly assembly)
    {
        string location;
        try
        {
            location = assembly.Location;
        }
        catch (NotSupportedException)
        {
            // Dynamic assemblies have no location, and nothing to navigate to.
            return null;
        }

        if (string.IsNullOrEmpty(location) || !File.Exists(location))
        {
            return null;
        }

        var sidecar = Path.ChangeExtension(location, ".pdb");
        if (File.Exists(sidecar))
        {
            try
            {
                return MetadataReaderProvider.FromPortablePdbImage(ImmutableArray.Create(File.ReadAllBytes(sidecar)));
            }
            catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
            {
                // A Windows PDB (DebugType=full) is not readable here; fall through to embedded symbols.
            }
        }

        try
        {
            using var stream = File.OpenRead(location);
            using var peReader = new PEReader(stream);

            foreach (var entry in peReader.ReadDebugDirectory())
            {
                if (entry.Type == DebugDirectoryEntryType.EmbeddedPortablePdb)
                {
                    // The data is decompressed into memory, so the returned provider outlives the reader.
                    return peReader.ReadEmbeddedPortablePdbDebugDirectoryData(entry);
                }
            }
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    private static bool EndsWithPath(string absolute, string relative)
    {
        var suffix = Normalize(relative);
        var full = Normalize(absolute);

        if (!full.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Guard against 'Signin.feature' matching '.../MySignin.feature': the match has to start
        // on a directory boundary.
        var boundary = full.Length - suffix.Length;
        return boundary == 0 || full[boundary - 1] == '/';
    }

    private static string Normalize(string path)
    {
        var normalized = path.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        return normalized;
    }
}

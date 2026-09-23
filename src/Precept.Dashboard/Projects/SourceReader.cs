using System.Text.RegularExpressions;

namespace Precept.Dashboard.Projects;

internal sealed record SourceBlock(int StartLine, IReadOnlyList<string> Lines, int? MarkLine);

internal sealed record TestSource(
    string Language,
    string File,
    string AbsolutePath,
    int Line,
    SourceBlock Block,
    SourceBlock? Background,
    SourceBlock? Whole,
    int? ExampleRow,
    bool Approximate);

internal sealed record SourceResult(TestSource? Source, string? Problem);

/// <summary>
/// Cuts a test's scenario or method out of its source file, for the page to show. The page names a test,
/// never a path, and the path comes from the listing; it is still checked to lie inside the project, links
/// included, because a listing is whatever the project's own build printed.
/// </summary>
internal static class SourceReader
{
    public const long MaxBytes = 1024 * 1024;
    public const int MaxMethodLines = 400;
    public const int FallbackRadius = 20;

    private const string NotInProject = "The source isn't in this project.";
    private const string TooBig = "The file is too big to show.";

    // A link chain longer than this is treated as a loop; the OS gives up at a similar depth.
    private const int MaxLinkHops = 40;

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    public static SourceResult Read(string projectFolder, ListedTestView? test)
    {
        if (test is not { File: { } file, Line: { } line })
        {
            return new(null, "No source location for this test.");
        }

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectFolder));
        var full = Path.GetFullPath(Path.Combine(root, file));
        if (!IsInside(full, root))
        {
            return new(null, NotInProject);
        }

        var extension = Path.GetExtension(full).ToLowerInvariant();
        if (extension is not (".feature" or ".cs"))
        {
            return new(null, "Only .feature and .cs files are shown.");
        }

        var missing = $"The source isn't at {file}:{line} any more. Refresh the project.";
        if (!File.Exists(full))
        {
            return new(null, missing);
        }

        string realFile;
        string realRoot;
        try
        {
            // Resolving only the file's own link misses a linked folder on the way to it, and GetFullPath
            // resolves no links at all, so both ends are walked a component at a time. The root is resolved
            // too: on macOS the temp folder itself sits behind /var -> /private/var.
            if (RealPath(full) is not { } resolvedFile || RealPath(root) is not { } resolvedRoot)
            {
                return new(null, NotInProject);
            }

            (realFile, realRoot) = (resolvedFile, resolvedRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new(null, missing);
        }

        if (!IsInside(realFile, realRoot))
        {
            return new(null, NotInProject);
        }

        // The name checked above may be a link; what is shown is its target, so a Tests.cs pointing at
        // .env or at a multi-gigabyte log inside the project must be judged by the target.
        if (Path.GetExtension(realFile).ToLowerInvariant() is not (".feature" or ".cs"))
        {
            return new(null, "Only .feature and .cs files are shown.");
        }

        string text;
        try
        {
            if (new FileInfo(realFile) is not { Exists: true } target)
            {
                return new(null, missing);
            }

            if (target.Length > MaxBytes)
            {
                return new(null, TooBig);
            }

            // The length can change between the check and the read, so the read itself is bounded too.
            if (ReadAtMost(realFile) is not { } read)
            {
                return new(null, TooBig);
            }

            text = read;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(null, missing);
        }

        var lines = text.ReplaceLineEndings("\n").Split('\n');
        if (line < 1 || line > lines.Length)
        {
            return new(null, missing);
        }

        return new(extension == ".feature" ? Gherkin(file, full, line, lines) : CSharp(file, full, line, lines, test.Id), null);
    }

    /// <summary>The file's text, or null when it holds more than <see cref="MaxBytes"/> bytes.</summary>
    private static string? ReadAtMost(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[MaxBytes + 1];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = stream.Read(buffer, total, buffer.Length - total)) > 0)
        {
            total += read;
        }

        if (total > MaxBytes)
        {
            return null;
        }

        using var reader = new StreamReader(new MemoryStream(buffer, 0, total), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static bool IsInside(string path, string root) =>
        path.StartsWith(root + Path.DirectorySeparatorChar, PathComparison);

    /// <summary>The path with every link along it followed, or null for a loop or an unreadable link.</summary>
    private static string? RealPath(string path)
    {
        var hops = 0;
        return Resolve(path, ref hops);
    }

    private static string? Resolve(string path, ref int hops)
    {
        var full = Path.GetFullPath(path);
        var current = Path.GetPathRoot(full)!;
        var parts = full[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            FileSystemInfo entry = new FileInfo(current);
            if (entry.LinkTarget is not { } target)
            {
                continue;
            }

            if (++hops > MaxLinkHops)
            {
                return null;
            }

            // A relative target is relative to the link's folder, which is already real at this point;
            // the target may itself run through links, so it is walked again.
            var next = Resolve(Path.Combine(Path.GetDirectoryName(current)!, target), ref hops);
            if (next is null)
            {
                return null;
            }

            current = next;
        }

        return Path.TrimEndingDirectorySeparator(current);
    }

    private static TestSource Gherkin(string file, string full, int line, string[] lines)
    {
        var whole = new SourceBlock(1, lines, null);
        var index = line - 1;

        var header = -1;
        for (var i = index; i >= 0; i--)
        {
            var trimmed = lines[i].Trim();
            if (IsScenarioHeader(trimmed))
            {
                header = i;
                break;
            }

            if (IsHeader(trimmed))
            {
                break;
            }
        }

        var background = BackgroundBlock(lines);
        if (header < 0)
        {
            return new("gherkin", file, full, line, whole with { MarkLine = line }, background, whole with { MarkLine = line }, null, false);
        }

        var start = header;
        while (start > 0 && lines[start - 1].Trim() is var above && (above.Length == 0 || above.StartsWith('@')))
        {
            start--;
        }

        while (start < header && lines[start].Trim().Length == 0)
        {
            start++;
        }

        var end = EndOfSection(lines, header);
        var block = new SourceBlock(start + 1, lines[start..(end + 1)], line);
        return new("gherkin", file, full, line, block, background, whole with { MarkLine = start + 1 }, ExampleRow(lines, header, end, index), false);
    }

    private static bool IsScenarioHeader(string trimmed) =>
        trimmed.StartsWith("Scenario:", StringComparison.Ordinal)
        || trimmed.StartsWith("Scenario Outline:", StringComparison.Ordinal)
        || trimmed.StartsWith("Scenario Template:", StringComparison.Ordinal)
        || trimmed.StartsWith("Example:", StringComparison.Ordinal);

    private static bool IsHeader(string trimmed) =>
        IsScenarioHeader(trimmed)
        || trimmed.StartsWith("Background:", StringComparison.Ordinal)
        || trimmed.StartsWith("Rule:", StringComparison.Ordinal)
        || trimmed.StartsWith("Feature:", StringComparison.Ordinal);

    /// <summary>The last line of the section whose header is at <paramref name="header"/>, trailing blanks trimmed.</summary>
    private static int EndOfSection(string[] lines, int header)
    {
        var end = lines.Length - 1;
        for (var i = header + 1; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (IsHeader(trimmed) || (trimmed.StartsWith('@') && TagsLeadToHeader(lines, i)))
            {
                end = i - 1;
                break;
            }
        }

        while (end > header && lines[end].Trim().Length == 0)
        {
            end--;
        }

        return end;
    }

    // Gherkin allows tags on an Examples table, and those belong to the outline above them; only tags
    // that sit on the next scenario or rule end the section.
    private static bool TagsLeadToHeader(string[] lines, int from)
    {
        for (var i = from; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('@'))
            {
                continue;
            }

            return IsHeader(trimmed);
        }

        return true;
    }

    private static SourceBlock? BackgroundBlock(string[] lines)
    {
        var header = Array.FindIndex(lines, l => l.Trim().StartsWith("Background:", StringComparison.Ordinal));
        if (header < 0)
        {
            return null;
        }

        var end = EndOfSection(lines, header);
        return new SourceBlock(header + 1, lines[header..(end + 1)], null);
    }

    /// <summary>Which data row of an Examples table <paramref name="index"/> is on, counting from 0 after the header row.</summary>
    private static int? ExampleRow(string[] lines, int header, int end, int index)
    {
        if (index <= header || index > end || !lines[index].Trim().StartsWith('|'))
        {
            return null;
        }

        var rows = 0;
        for (var i = index; i > header; i--)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.StartsWith('|'))
            {
                rows++;
            }
            else if (trimmed.StartsWith("Examples:", StringComparison.Ordinal) || trimmed.StartsWith("Scenarios:", StringComparison.Ordinal))
            {
                return rows >= 2 ? rows - 2 : null;
            }
            else if (trimmed.Length > 0 && !trimmed.StartsWith('#'))
            {
                return null;
            }
        }

        return null;
    }

    private static TestSource CSharp(string file, string full, int line, string[] lines, string testId)
    {
        var index = line - 1;
        var declaration = Declaration(lines, index, MethodName(testId));

        var start = declaration;
        while (start > 0 && lines[start - 1].Trim() is var above
            && (above.Length == 0 || above.StartsWith('[') || above.StartsWith("//", StringComparison.Ordinal)))
        {
            start--;
        }

        while (start < declaration && lines[start].Trim().Length == 0)
        {
            start++;
        }

        if (MethodEnd(lines, declaration) is { } end)
        {
            return new("csharp", file, full, line, new SourceBlock(start + 1, lines[start..(end + 1)], line), null, null, null, false);
        }

        var from = Math.Max(0, index - FallbackRadius);
        var to = Math.Min(lines.Length - 1, index + FallbackRadius);
        return new("csharp", file, full, line, new SourceBlock(from + 1, lines[from..(to + 1)], line), null, null, null, true);
    }

    // Arguments come after the name and can hold dots of their own, so they are cut off first.
    private static string MethodName(string testId)
    {
        var paren = testId.IndexOf('(', StringComparison.Ordinal);
        var name = paren >= 0 ? testId[..paren] : testId;
        return name[(name.LastIndexOf('.') + 1)..];
    }

    /// <summary>
    /// The PDB's first sequence point is the method's <c>{</c> or its first statement, so the declaration
    /// is found by name a little way above it.
    /// </summary>
    private static int Declaration(string[] lines, int index, string name)
    {
        if (name.Length == 0)
        {
            return index;
        }

        var pattern = new Regex($@"\b{Regex.Escape(name)}\s*[<(]", RegexOptions.CultureInvariant);
        for (var i = index; i >= 0 && i >= index - 50; i--)
        {
            if (pattern.IsMatch(lines[i]))
            {
                return i;
            }
        }

        return index;
    }

    /// <summary>
    /// The line the method ends on, counting braces outside strings, characters and comments, or null when
    /// they have not closed within <see cref="MaxMethodLines"/> lines.
    /// </summary>
    private static int? MethodEnd(string[] lines, int declaration)
    {
        var depth = 0;
        var opened = false;
        var arrow = false;
        var inString = false;
        var inChar = false;
        var inVerbatim = false;
        var raw = 0;
        var inBlockComment = false;

        var last = Math.Min(lines.Length - 1, declaration + MaxMethodLines - 1);
        for (var l = declaration; l <= last; l++)
        {
            var text = lines[l];
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                var next = i + 1 < text.Length ? text[i + 1] : '\0';

                if (inBlockComment)
                {
                    if (c == '*' && next == '/')
                    {
                        inBlockComment = false;
                        i++;
                    }

                    continue;
                }

                if (raw > 0)
                {
                    if (c == '"')
                    {
                        // A run too short to close the string is skipped whole; counting it again from each
                        // of its quotes made a long run quadratic.
                        var run = Quotes(text, i);
                        if (run >= raw)
                        {
                            raw = 0;
                        }

                        i += run - 1;
                    }

                    continue;
                }

                if (inVerbatim)
                {
                    if (c == '"')
                    {
                        if (next == '"')
                        {
                            i++;
                        }
                        else
                        {
                            inVerbatim = false;
                        }
                    }

                    continue;
                }

                if (inString || inChar)
                {
                    if (c == '\\')
                    {
                        i++;
                    }
                    else if (inString && c == '"')
                    {
                        inString = false;
                    }
                    else if (inChar && c == '\'')
                    {
                        inChar = false;
                    }

                    continue;
                }

                if (c == '/' && next == '/')
                {
                    break;
                }

                if (c == '/' && next == '*')
                {
                    inBlockComment = true;
                    i++;
                    continue;
                }

                switch (c)
                {
                    case '"':
                        var quotes = Quotes(text, i);
                        if (quotes >= 3)
                        {
                            raw = quotes;
                        }
                        else if (quotes == 2)
                        {
                            // An empty string, not the start of one.
                        }
                        else
                        {
                            inVerbatim = i > 0 && (text[i - 1] == '@' || (text[i - 1] == '$' && i > 1 && text[i - 2] == '@'));
                            inString = !inVerbatim;
                        }

                        i += quotes - 1;
                        break;
                    case '\'':
                        inChar = true;
                        break;
                    case '=' when next == '>' && depth == 0 && !opened:
                        arrow = true;
                        i++;
                        break;
                    case ';' when depth == 0 && (arrow || !opened):
                        // An expression body ends at its semicolon, even when a lambda or an initializer
                        // inside it opened and closed braces on the way.
                        return l;
                    case '{':
                        depth++;
                        opened = true;
                        break;
                    case '}':
                        depth--;
                        if (opened && depth == 0 && !arrow)
                        {
                            return l;
                        }

                        break;
                }
            }

            // A regular string or character literal cannot span lines; one left open was a misread.
            inString = false;
            inChar = false;
        }

        return null;
    }

    private static int Quotes(string text, int at)
    {
        var count = 0;
        while (at + count < text.Length && text[at + count] == '"')
        {
            count++;
        }

        return count;
    }
}

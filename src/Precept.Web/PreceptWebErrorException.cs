namespace Precept.Web;

/// <summary>
/// The failure of a test whose page reported errors that <see cref="PreceptWebSettings.FailOnConsoleErrors"/>
/// or <see cref="PreceptWebSettings.FailOnPageErrors"/> said not to tolerate.
/// </summary>
/// <remarks>
/// A type of its own rather than a general-purpose exception, because this is the one failure in a
/// web suite that no line of the test asked for: the report has to say what happened without a stack
/// trace pointing anywhere useful, and the exception's name is the first half of saying it.
/// </remarks>
public sealed class PreceptWebErrorException : Exception
{
    private const int Listed = 5;

    internal PreceptWebErrorException(string verb, string noun, string where, IEnumerable<string> errors)
        : base(Describe(verb, noun, where, [.. errors])) =>
        Errors = [.. errors];

    /// <summary>The errors, oldest first — all of them, however many the message listed.</summary>
    public IReadOnlyList<string> Errors { get; }

    /// <remarks>
    /// Only the first few are listed. A page that is broken enough to produce a hundred errors
    /// produces them as one thing going wrong repeatedly, and a failure message long enough to scroll
    /// is one nobody reads to the end of.
    /// </remarks>
    private static string Describe(string verb, string noun, string where, IReadOnlyList<string> errors)
    {
        var heading = errors.Count == 1
            ? $"The page {verb} one {noun} {where}:"
            : $"The page {verb} {errors.Count} {noun}s {where}:";

        var listed = errors.Take(Listed).Select(error => $"  - {error}");
        var remainder = errors.Count > Listed ? [$"  … and {errors.Count - Listed} more."] : Array.Empty<string>();

        return string.Join(Environment.NewLine, new[] { heading }.Concat(listed).Concat(remainder));
    }
}

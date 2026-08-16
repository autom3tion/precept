using Precept.Web;

namespace Precept.Tests;

/// <summary>
/// Covers <see cref="PreceptWebSettings.ParseArgs"/>, the split that turns one configured command
/// line into the arguments Playwright launches the browser with.
/// </summary>
/// <remarks>
/// The setting is a string rather than a JSON array because <c>IConfiguration</c> keys an array by
/// index and merges it element by element — an overlay listing one flag replaces the first and keeps
/// the rest, and <c>PRECEPT_WEB__ARGS__0</c> from a pipeline overwrites whichever flag the file had
/// first, silently. That trade buys a split to get wrong instead, which is what these cover: a flag
/// carrying a space is the case that decides whether quoting was worth having, and an unterminated
/// quote is the one that must not reach a browser as a mangled flag list.
/// </remarks>
[TestSuite("Web settings")]
[TestCategory("unit")]
public class WebSettingsTests
{
    [Test("Nothing configured is no arguments, not one empty one")]
    public void EmptyIsEmpty()
    {
        Check.Equal(0, Parse(null).Count, "unset");
        Check.Equal(0, Parse("").Count, "empty");
        Check.Equal(0, Parse("   ").Count, "whitespace only, which a hand-edited file ends up with");
    }

    [Test("Flags are split on whitespace")]
    public void SplitsOnWhitespace()
    {
        var args = Parse("--disable-dev-shm-usage --lang=de-DE");

        Check.Equal(2, args.Count, "two flags");
        Check.Equal("--disable-dev-shm-usage", args[0], "the first");
        Check.Equal("--lang=de-DE", args[1], "the second");
    }

    [Test("Runs of whitespace do not produce empty arguments")]
    public void CollapsesWhitespace()
    {
        var args = Parse("  --a\t\t--b\n--c  ");

        Check.Equal(3, args.Count, "tabs and newlines separate like spaces, and the edges are trimmed");
        Check.Equal("--a", args[0], "the first survives a leading run");
        Check.Equal("--c", args[2], "and the last a trailing one");
    }

    [Test("A quoted value keeps its spaces and loses its quotes")]
    public void QuotesGroup()
    {
        // The case the whole quoting rule exists for: a user agent is one argument containing
        // spaces, and splitting it would hand the browser four flags it has never heard of.
        var args = Parse("--user-agent='Mozilla/5.0 (X11; Linux)' --lang=de");

        Check.Equal(2, args.Count, "the quoted value is one argument");
        Check.Equal("--user-agent=Mozilla/5.0 (X11; Linux)", args[0], "with the quotes stripped");
        Check.Equal("--lang=de", args[1], "and the flag after it unaffected");
    }

    [Test("Both quote characters group")]
    public void EitherQuoteCharacter()
    {
        Check.Equal("--a=b c", Parse("""--a="b c" """)[0], "double quotes, as a command line would use");
        Check.Equal("--a=b c", Parse("--a='b c'")[0], "single quotes, which survive JSON unescaped");
    }

    [Test("A quote inside an argument groups from where it opens")]
    public void QuoteMidArgument()
    {
        var args = Parse("--proxy-server='http://a b' --c");

        Check.Equal(2, args.Count, "the quote opens mid-argument and closes before the separator");
        Check.Equal("--proxy-server=http://a b", args[0], "and the flag keeps the part before it");
    }

    [Test("A backslash is a path separator, not an escape")]
    public void BackslashIsLiteral()
    {
        // Windows is the platform most likely to need a path in a flag, so escaping here would cost
        // more than the literal quotes it would buy.
        var args = Parse("""--disk-cache-dir=C:\cache\browser""");

        Check.Equal(1, args.Count, "one flag");
        Check.Equal("""--disk-cache-dir=C:\cache\browser""", args[0], "passed through untouched");
    }

    [Test("A quoted empty string is an argument")]
    public void QuotedEmptyIsAnArgument()
    {
        var args = Parse("--a= --b=''");

        Check.Equal(2, args.Count, "the second flag's empty value is deliberate, not whitespace");
        Check.Equal("--b=", args[1], "and arrives as a flag with an empty value");
    }

    [Test("An unterminated quote is reported against the settings key")]
    public void UnterminatedQuoteThrows()
    {
        var error = Check.Throws<InvalidOperationException>(
            () => Parse("--user-agent='Mozilla/5.0"),
            "a browser must not be launched with a flag list this ambiguous");

        Check.Contains("Web:Args", error.Message, "the key names where the fix goes");
        Check.Contains("precept.json", error.Message, "and the file it is in");
    }

    private static IReadOnlyList<string> Parse(string? args) =>
        new PreceptWebSettings { Args = args }.ParseArgs();
}

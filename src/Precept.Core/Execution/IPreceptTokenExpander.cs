namespace Precept;

/// <summary>
/// Expands <c>{{token}}</c> placeholders in a value that did not come from a test data file — a
/// Gherkin step argument, say — so that a scenario can write <c>"Autotest_{{unique}}"</c> and mean it.
/// </summary>
/// <remarks>
/// <c>Precept.TestData</c> registers its store as this service, and <c>Precept.Reqnroll</c> runs
/// every string step argument, doc string and data table cell through it before a step definition
/// sees them, when <c>Reqnroll:ExpandTestDataTokens</c> is on. It lives in Core so that the two
/// packages need not know about each other: the Reqnroll integration looks the service up and
/// passes arguments through untouched when nothing has registered it.
/// </remarks>
public interface IPreceptTokenExpander
{
    /// <summary>
    /// Replaces every <c>{{token}}</c> in <paramref name="value"/>. A value with no braces is
    /// returned unchanged; <c>\{{</c> is a literal <c>{{</c>.
    /// </summary>
    string Expand(string value);
}

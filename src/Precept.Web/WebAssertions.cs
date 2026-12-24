using PlaywrightAssertions = Microsoft.Playwright.Assertions;

namespace Precept.Web;

/// <summary>
/// Web-first assertions: <c>await Assert.That(locator).ToBeVisibleAsync()</c>.
/// </summary>
/// <remarks>
/// <para>
/// The waiting is Playwright's, not Precept's. Each of these hands the assertion to
/// <c>Expect(locator)</c>, which retries the check against a live page until it holds or the
/// timeout passes — the reason a web-first assertion does not need a sleep before it. Precept only
/// supplies the sentence around it: the subject's name, <c>.Not</c>, <c>.Within</c>,
/// <c>.Because</c>, and collection into an <c>Assert.MultipleAsync</c> block. A failure arrives as
/// a <see cref="PreceptAssertionException"/> carrying Playwright's own call log, so the runner
/// reports it as an assertion rather than a crash.
/// </para>
/// <para>
/// The wait defaults to <see cref="PreceptWebSettings.AssertionTimeoutMilliseconds"/> and is
/// overridden per assertion with <c>.Within(…)</c>. Precept never retries on top of it: the engine
/// evaluates a locator assertion once and lets Playwright do the polling.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// var page = await Browser.PageAsync();
///
/// await Assert.That(page).ToHaveTitleAsync(new Regex("Checkout"));
/// await Assert.That(page.GetByRole(AriaRole.Alert)).Not.ToBeVisibleAsync();
/// await Assert.That(page.GetByTestId("total"))
///             .Within(TimeSpan.FromSeconds(10))
///             .Because("the basket recalculates after the promo code")
///             .ToHaveTextAsync("£42.00");
/// </code>
/// </example>
public static class WebAssertions
{
    private static readonly PreceptWebSettings Fallback = new();

    /// <summary>Expects the element to be present in the DOM and visible.</summary>
    public static Task ToBeVisibleAsync(this Subject<ILocator> subject) =>
        subject.Expect("be visible", (expect, timeout) => expect.ToBeVisibleAsync(new() { Timeout = timeout }));

    /// <summary>Expects the element to be absent from the DOM, or present but not visible.</summary>
    public static Task ToBeHiddenAsync(this Subject<ILocator> subject) =>
        subject.Expect("be hidden", (expect, timeout) => expect.ToBeHiddenAsync(new() { Timeout = timeout }));

    /// <summary>Expects the element to be present in the DOM, visible or not.</summary>
    public static Task ToBeAttachedAsync(this Subject<ILocator> subject) =>
        subject.Expect("be attached to the DOM", (expect, timeout) => expect.ToBeAttachedAsync(new() { Timeout = timeout }));

    /// <summary>Expects the element to be enabled.</summary>
    public static Task ToBeEnabledAsync(this Subject<ILocator> subject) =>
        subject.Expect("be enabled", (expect, timeout) => expect.ToBeEnabledAsync(new() { Timeout = timeout }));

    /// <summary>Expects the element to be disabled.</summary>
    public static Task ToBeDisabledAsync(this Subject<ILocator> subject) =>
        subject.Expect("be disabled", (expect, timeout) => expect.ToBeDisabledAsync(new() { Timeout = timeout }));

    /// <summary>Expects the element to be editable.</summary>
    public static Task ToBeEditableAsync(this Subject<ILocator> subject) =>
        subject.Expect("be editable", (expect, timeout) => expect.ToBeEditableAsync(new() { Timeout = timeout }));

    /// <summary>Expects the checkbox or radio to be checked.</summary>
    public static Task ToBeCheckedAsync(this Subject<ILocator> subject) =>
        subject.Expect("be checked", (expect, timeout) => expect.ToBeCheckedAsync(new() { Timeout = timeout }));

    /// <summary>Expects the element to have keyboard focus.</summary>
    public static Task ToBeFocusedAsync(this Subject<ILocator> subject) =>
        subject.Expect("be focused", (expect, timeout) => expect.ToBeFocusedAsync(new() { Timeout = timeout }));

    /// <summary>Expects the element to have no text and no child elements.</summary>
    public static Task ToBeEmptyAsync(this Subject<ILocator> subject) =>
        subject.Expect("be empty", (expect, timeout) => expect.ToBeEmptyAsync(new() { Timeout = timeout }));

    /// <summary>Expects the element to be scrolled into the viewport.</summary>
    public static Task ToBeInViewportAsync(this Subject<ILocator> subject) =>
        subject.Expect("be in the viewport", (expect, timeout) => expect.ToBeInViewportAsync(new() { Timeout = timeout }));

    /// <summary>Expects the element's text to equal <paramref name="expected"/>, ignoring surrounding whitespace.</summary>
    public static Task ToHaveTextAsync(this Subject<ILocator> subject, string expected) =>
        subject.Expect(
            $"have the text \"{expected}\"",
            (expect, timeout) => expect.ToHaveTextAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the element's text to match <paramref name="expected"/>.</summary>
    public static Task ToHaveTextAsync(this Subject<ILocator> subject, Regex expected) =>
        subject.Expect(
            $"have text matching {expected}",
            (expect, timeout) => expect.ToHaveTextAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the element's text to contain <paramref name="expected"/>.</summary>
    public static Task ToContainTextAsync(this Subject<ILocator> subject, string expected) =>
        subject.Expect(
            $"contain the text \"{expected}\"",
            (expect, timeout) => expect.ToContainTextAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the element's text to contain a match for <paramref name="expected"/>.</summary>
    public static Task ToContainTextAsync(this Subject<ILocator> subject, Regex expected) =>
        subject.Expect(
            $"contain text matching {expected}",
            (expect, timeout) => expect.ToContainTextAsync(expected, new() { Timeout = timeout }));

    /// <summary>
    /// Expects the locator to resolve to one element per entry of <paramref name="expected"/>, with
    /// those texts in that order.
    /// </summary>
    /// <remarks>
    /// The count is part of the assertion: a list that grew an item fails here rather than passing
    /// on the items that still match.
    /// </remarks>
    /// <example>
    /// <code>
    /// await Assert.That(page.GetByRole(AriaRole.Listitem)).ToHaveTextAsync("Espresso", "Cortado");
    /// </code>
    /// </example>
    public static Task ToHaveTextAsync(this Subject<ILocator> subject, params string[] expected) =>
        subject.Expect(
            $"have the texts {Quote(expected)}",
            (expect, timeout) => expect.ToHaveTextAsync(expected, new() { Timeout = timeout }));

    /// <summary>
    /// Expects the locator to resolve to one element per entry of <paramref name="expected"/>, each
    /// containing its entry.
    /// </summary>
    /// <inheritdoc cref="ToHaveTextAsync(Subject{ILocator},string[])" path="/remarks"/>
    public static Task ToContainTextAsync(this Subject<ILocator> subject, params string[] expected) =>
        subject.Expect(
            $"contain the texts {Quote(expected)}",
            (expect, timeout) => expect.ToContainTextAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the input's value to equal <paramref name="expected"/>.</summary>
    public static Task ToHaveValueAsync(this Subject<ILocator> subject, string expected) =>
        subject.Expect(
            $"have the value \"{expected}\"",
            (expect, timeout) => expect.ToHaveValueAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the input's value to match <paramref name="expected"/>.</summary>
    public static Task ToHaveValueAsync(this Subject<ILocator> subject, Regex expected) =>
        subject.Expect(
            $"have a value matching {expected}",
            (expect, timeout) => expect.ToHaveValueAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the attribute <paramref name="name"/> to have the value <paramref name="expected"/>.</summary>
    public static Task ToHaveAttributeAsync(this Subject<ILocator> subject, string name, string expected) =>
        subject.Expect(
            $"have the attribute {name}=\"{expected}\"",
            (expect, timeout) => expect.ToHaveAttributeAsync(name, expected, new() { Timeout = timeout }));

    /// <summary>Expects the element's <c>class</c> attribute to be exactly <paramref name="expected"/>.</summary>
    public static Task ToHaveClassAsync(this Subject<ILocator> subject, string expected) =>
        subject.Expect(
            $"have the class \"{expected}\"",
            (expect, timeout) => expect.ToHaveClassAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the element's <c>class</c> attribute to include <paramref name="expected"/>.</summary>
    public static Task ToContainClassAsync(this Subject<ILocator> subject, string expected) =>
        subject.Expect(
            $"contain the class \"{expected}\"",
            (expect, timeout) => expect.ToContainClassAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the element's <c>id</c> to be <paramref name="expected"/>.</summary>
    public static Task ToHaveIdAsync(this Subject<ILocator> subject, string expected) =>
        subject.Expect(
            $"have the id \"{expected}\"",
            (expect, timeout) => expect.ToHaveIdAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the computed CSS property <paramref name="name"/> to be <paramref name="expected"/>.</summary>
    public static Task ToHaveCssAsync(this Subject<ILocator> subject, string name, string expected) =>
        subject.Expect(
            $"have the CSS property {name}: {expected}",
            (expect, timeout) => expect.ToHaveCSSAsync(name, expected, new() { Timeout = timeout }));

    /// <summary>Expects the locator to resolve to <paramref name="expected"/> elements.</summary>
    public static Task ToHaveCountAsync(this Subject<ILocator> subject, int expected) =>
        subject.Expect(
            $"resolve to {expected} element{(expected == 1 ? string.Empty : "s")}",
            (expect, timeout) => expect.ToHaveCountAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the element's accessible name to be <paramref name="expected"/>.</summary>
    public static Task ToHaveAccessibleNameAsync(this Subject<ILocator> subject, string expected) =>
        subject.Expect(
            $"have the accessible name \"{expected}\"",
            (expect, timeout) => expect.ToHaveAccessibleNameAsync(expected, new() { Timeout = timeout }));

    /// <summary>
    /// Expects the multi-select to have exactly the options <paramref name="expected"/> selected, in
    /// that order.
    /// </summary>
    public static Task ToHaveValuesAsync(this Subject<ILocator> subject, params string[] expected) =>
        subject.Expect(
            $"have the values {Quote(expected)}",
            (expect, timeout) => expect.ToHaveValuesAsync(expected, new() { Timeout = timeout }));

    /// <summary>
    /// Expects the element's JavaScript property <paramref name="name"/> to equal
    /// <paramref name="expected"/>.
    /// </summary>
    /// <remarks>
    /// The live property rather than the attribute it was rendered from — <c>checked</c> after a
    /// click, <c>validity.valid</c>, a value a component wrote back onto the element. The two part
    /// company as soon as anything on the page touches the DOM.
    /// </remarks>
    public static Task ToHaveJsPropertyAsync(this Subject<ILocator> subject, string name, object expected) =>
        subject.Expect(
            $"have the JavaScript property {name} equal to {expected}",
            (expect, timeout) => expect.ToHaveJSPropertyAsync(name, expected, new() { Timeout = timeout }));

    /// <summary>Expects the element's ARIA role to be <paramref name="expected"/>.</summary>
    /// <remarks>
    /// The role the browser computes, implicit or explicit, which is what a screen reader announces
    /// and what <c>GetByRole</c> queries by.
    /// </remarks>
    public static Task ToHaveRoleAsync(this Subject<ILocator> subject, AriaRole expected) =>
        subject.Expect(
            $"have the role {expected.ToString().ToLowerInvariant()}",
            (expect, timeout) => expect.ToHaveRoleAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the element's accessible name to match <paramref name="expected"/>.</summary>
    public static Task ToHaveAccessibleNameAsync(this Subject<ILocator> subject, Regex expected) =>
        subject.Expect(
            $"have an accessible name matching {expected}",
            (expect, timeout) => expect.ToHaveAccessibleNameAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the element's accessible description to be <paramref name="expected"/>.</summary>
    public static Task ToHaveAccessibleDescriptionAsync(this Subject<ILocator> subject, string expected) =>
        subject.Expect(
            $"have the accessible description \"{expected}\"",
            (expect, timeout) => expect.ToHaveAccessibleDescriptionAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the element's accessible description to match <paramref name="expected"/>.</summary>
    public static Task ToHaveAccessibleDescriptionAsync(this Subject<ILocator> subject, Regex expected) =>
        subject.Expect(
            $"have an accessible description matching {expected}",
            (expect, timeout) => expect.ToHaveAccessibleDescriptionAsync(expected, new() { Timeout = timeout }));

    /// <summary>
    /// Expects the element's accessible error message — what a screen reader reads out when the
    /// field is invalid — to be <paramref name="expected"/>.
    /// </summary>
    public static Task ToHaveAccessibleErrorMessageAsync(this Subject<ILocator> subject, string expected) =>
        subject.Expect(
            $"have the accessible error message \"{expected}\"",
            (expect, timeout) => expect.ToHaveAccessibleErrorMessageAsync(expected, new() { Timeout = timeout }));

    /// <inheritdoc cref="ToHaveAccessibleErrorMessageAsync(Subject{ILocator},string)"/>
    public static Task ToHaveAccessibleErrorMessageAsync(this Subject<ILocator> subject, Regex expected) =>
        subject.Expect(
            $"have an accessible error message matching {expected}",
            (expect, timeout) => expect.ToHaveAccessibleErrorMessageAsync(expected, new() { Timeout = timeout }));

    /// <summary>
    /// Expects the element's accessibility tree to match <paramref name="expected"/>, Playwright's
    /// YAML aria snapshot.
    /// </summary>
    /// <remarks>
    /// One assertion over a whole region's roles and names, rather than a locator per element. It
    /// describes what the page means rather than how it is built, so a markup change that keeps the
    /// structure keeps the snapshot — and a change that does not is exactly what this is for.
    /// </remarks>
    /// <example>
    /// <code>
    /// await Assert.That(page.GetByRole(AriaRole.Navigation)).ToMatchAriaSnapshotAsync("""
    ///     - list:
    ///       - listitem:
    ///         - link "Orders"
    ///     """);
    /// </code>
    /// </example>
    public static Task ToMatchAriaSnapshotAsync(this Subject<ILocator> subject, string expected) =>
        subject.Expect(
            "match the aria snapshot",
            (expect, timeout) => expect.ToMatchAriaSnapshotAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the page's URL to equal <paramref name="expected"/>.</summary>
    public static Task ToHaveUrlAsync(this Subject<IPage> subject, string expected) =>
        subject.Expect(
            $"be at \"{expected}\"",
            (expect, timeout) => expect.ToHaveURLAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the page's URL to match <paramref name="expected"/>.</summary>
    public static Task ToHaveUrlAsync(this Subject<IPage> subject, Regex expected) =>
        subject.Expect(
            $"be at a URL matching {expected}",
            (expect, timeout) => expect.ToHaveURLAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the page's title to equal <paramref name="expected"/>.</summary>
    public static Task ToHaveTitleAsync(this Subject<IPage> subject, string expected) =>
        subject.Expect(
            $"have the title \"{expected}\"",
            (expect, timeout) => expect.ToHaveTitleAsync(expected, new() { Timeout = timeout }));

    /// <summary>Expects the page's title to match <paramref name="expected"/>.</summary>
    public static Task ToHaveTitleAsync(this Subject<IPage> subject, Regex expected) =>
        subject.Expect(
            $"have a title matching {expected}",
            (expect, timeout) => expect.ToHaveTitleAsync(expected, new() { Timeout = timeout }));

    /// <inheritdoc cref="ToMatchAriaSnapshotAsync(Subject{ILocator},string)"/>
    public static Task ToMatchAriaSnapshotAsync(this Subject<IPage> subject, string expected) =>
        subject.Expect(
            "match the aria snapshot",
            (expect, timeout) => expect.ToMatchAriaSnapshotAsync(expected, new() { Timeout = timeout }));

    /// <summary>
    /// Runs any Playwright locator assertion under Precept's, for the ones not mirrored here and
    /// for anything Playwright adds later.
    /// </summary>
    /// <param name="subject">The locator under assertion.</param>
    /// <param name="description">Completes "Expected {subject} to …".</param>
    /// <param name="assert">
    /// The Playwright assertion. <c>.Not</c> has already been applied to the
    /// <see cref="ILocatorAssertions"/> handed in; the timeout has not, so set it in the options if
    /// the default does not suit.
    /// </param>
    /// <example>
    /// <code>
    /// await Assert.That(page.Locator("main")).ToSatisfyAsync(
    ///     "match the aria snapshot",
    ///     expect =&gt; expect.ToMatchAriaSnapshotAsync(snapshot));
    /// </code>
    /// </example>
    public static Task ToSatisfyAsync(
        this Subject<ILocator> subject,
        string description,
        Func<ILocatorAssertions, Task> assert)
    {
        ArgumentNullException.ThrowIfNull(assert);

        return subject.Expect(description, (expect, _) => assert(expect));
    }

    /// <inheritdoc cref="ToSatisfyAsync(Subject{ILocator},string,Func{ILocatorAssertions,Task})"/>
    public static Task ToSatisfyAsync(
        this Subject<IPage> subject,
        string description,
        Func<IPageAssertions, Task> assert)
    {
        ArgumentNullException.ThrowIfNull(assert);

        return subject.Expect(description, (expect, _) => assert(expect));
    }

    /// <summary>Renders a set of expected strings the way the failure message quotes a single one.</summary>
    private static string Quote(IEnumerable<string> values) =>
        string.Join(", ", values.Select(value => $"\"{value}\""));

    private static Task Expect(
        this Subject<ILocator> subject,
        string description,
        Func<ILocatorAssertions, float, Task> assert)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(new Expectation<ILocator>(description, async (locator, context) =>
        {
            var expect = PlaywrightAssertions.Expect(locator);
            return await RunAsync(() => assert(context.IsNegated ? expect.Not : expect, Timeout(context)))
                .ConfigureAwait(false);
        }));
    }

    private static Task Expect(
        this Subject<IPage> subject,
        string description,
        Func<IPageAssertions, float, Task> assert)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(new Expectation<IPage>(description, async (page, context) =>
        {
            var expect = PlaywrightAssertions.Expect(page);
            return await RunAsync(() => assert(context.IsNegated ? expect.Not : expect, Timeout(context)))
                .ConfigureAwait(false);
        }));
    }

    private static async Task<AssertionOutcome> RunAsync(Func<Task> assert)
    {
        try
        {
            await assert().ConfigureAwait(false);
            return AssertionOutcome.Satisfied;
        }
        catch (PlaywrightAssertionException ex)
        {
            // Playwright's message carries the actual value and the call log — every retry it made,
            // and what the page looked like each time. That is the most useful part of a web
            // failure, so it is kept underneath Precept's sentence.
            //
            // Only the assertion type, which Playwright throws from 1.65 on for an expectation
            // that was not met (a closed page and a bad selector included). Any other
            // PlaywrightException is the browser failing rather than the page being wrong, and
            // reads as an error, not as "Expected ... but found <a crash>".
            return Failure(ex.Message);
        }
    }

    /// <summary>
    /// The timeout the caller asked for, or the module's assertion default. Deliberately not
    /// <see cref="PreceptWebSettings.TimeoutMilliseconds"/>: that one is how long an action waits
    /// for an element, which is usually far longer than a check should hang around for.
    /// </summary>
    private static float Timeout(AssertionContext context) =>
        (float)(context.Timeout?.TotalMilliseconds ?? Settings.AssertionTimeoutMilliseconds);

    private static PreceptWebSettings Settings =>
        PreceptTestContext.Current?.Services.GetService(typeof(PreceptWebSettings)) as PreceptWebSettings ?? Fallback;

    /// <summary>
    /// Turns Playwright's failure text into Precept's shape: the actual value on the message line,
    /// the call log below it.
    /// </summary>
    /// <remarks>
    /// Two lines are treated specially. Playwright opens with its own restatement of the
    /// expectation, "Expect(locator).ToHaveTextAsync(expected) failed", which Precept has already
    /// said in the terms of the test, and it reports what it found on a line of its own: "Received:",
    /// or "Received string:" for a substring. Before 1.66 those were "Locator expected to have text"
    /// and "But was:" or "Actual value:". All are matched, because a project can pin its own
    /// Playwright; anything else is left alone, so a message Playwright rewords loses the inline
    /// value and nothing else. <c>WebAssertionMessageTests</c> asks a real browser, to notice that.
    /// </remarks>
    internal static AssertionOutcome Failure(string message)
    {
        var lines = message.Split(["\r\n", "\n"], StringSplitOptions.None);
        var detail = new List<string>(lines.Length);
        string? actual = null;

        foreach (var line in lines)
        {
            if (actual is null && Value(line) is { } value)
            {
                actual = value;
                continue;
            }

            // Only leading blank and echo lines go; one in the middle is part of the call log.
            if (detail.Count == 0 && (line.Length == 0 || IsEcho(line)))
            {
                continue;
            }

            detail.Add(line);
        }

        return AssertionOutcome.Failed(actual, detail.Count == 0 ? message : string.Join(Environment.NewLine, detail));

        static bool IsEcho(string line) =>
            line.Contains(" expected ", StringComparison.Ordinal) ||
            (line.StartsWith("Expect(", StringComparison.Ordinal) && line.EndsWith(" failed", StringComparison.Ordinal));

        static string? Value(string line)
        {
            foreach (var prefix in (ReadOnlySpan<string>)["But was:", "Actual value:"])
            {
                if (line.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return line[prefix.Length..].Trim();
                }
            }

            foreach (var prefix in (ReadOnlySpan<string>)["Received:", "Received string:"])
            {
                if (line.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return Quoted(line[prefix.Length..].Trim());
                }
            }

            return null;
        }

        // In the single quotes the older wordings have, so a report reads the same with either.
        static string? Quoted(string value)
        {
            if (!value.StartsWith('"'))
            {
                return value.Length == 0 ? null : $"'{value}'";
            }

            // A quote that is not closed here goes on over the next lines, which stay together below.
            return value.Length > 1 && value.EndsWith('"') ? $"'{value[1..^1]}'" : null;
        }
    }
}

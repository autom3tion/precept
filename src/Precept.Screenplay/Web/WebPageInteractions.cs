using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Precept.Web;

namespace Precept.Screenplay.Web;

/// <summary>Waits for an element to reach a state.</summary>
/// <remarks>
/// <para>
/// Needed far less often than it looks. Playwright waits for an element before acting on it and a
/// web-first assertion waits for the state it asserts, so a step that waits before clicking is
/// usually waiting twice. What is left is the case where nothing is being acted on or asserted —
/// waiting for a spinner to go before reading a value the page is still rewriting.
/// </para>
/// <para>
/// There is no wait for a fixed length of time, deliberately. A sleep long enough to be reliable is
/// longer than the suite can afford across a thousand steps, and
/// <c>Assert.Eventually(() =&gt; actor.AsksForAsync(…), "…")</c> covers what it was reached for.
/// </para>
/// </remarks>
public sealed class Wait : IInteraction
{
    private readonly Target _target;
    private readonly WaitForSelectorState _state;
    private readonly LocatorWaitForOptions? _options;

    private Wait(Target target, WaitForSelectorState state, LocatorWaitForOptions? options)
    {
        _target = target;
        _state = state;
        _options = options;
    }

    /// <summary>What the actor is doing.</summary>
    public string Description => $"waits for {_target.Name} to be {State().ToString().ToLowerInvariant()}";

    /// <summary>Waits until <paramref name="target"/> is visible.</summary>
    /// <param name="target">What to wait for.</param>
    public static Wait For(Target target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new Wait(target, WaitForSelectorState.Visible, null);
    }

    /// <summary>Waits until the page's URL matches <paramref name="url"/>.</summary>
    /// <param name="url">A URL, or a glob pattern such as <c>**/orders/*</c>.</param>
    public static TheUrl ForTheUrl(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        return new TheUrl(url, null, null);
    }

    /// <summary>Waits until the page's URL matches <paramref name="url"/>.</summary>
    /// <param name="url">The pattern it has to match.</param>
    public static TheUrl ForTheUrl(Regex url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return new TheUrl(null, url, null);
    }

    /// <summary>Waits until the page reaches a load state.</summary>
    /// <param name="state">Which one — <see cref="LoadState.NetworkIdle"/> for a page that keeps
    /// fetching after it has rendered.</param>
    public static TheLoadState ForTheLoadState(LoadState state) => new(state, null);

    /// <summary>Waits for a state other than visible.</summary>
    /// <param name="state">What to wait for — hidden, attached, detached.</param>
    public Wait ToBe(WaitForSelectorState state) => new(_target, state, _options);

    /// <summary>The same wait, carried out with Playwright's own options.</summary>
    /// <param name="options">Anything <see cref="ILocator.WaitForAsync"/> accepts. A state set here
    /// wins over <see cref="ToBe"/>.</param>
    public Wait With(LocatorWaitForOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Wait(_target, _state, new LocatorWaitForOptions(options));
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        var options = _options is null ? new LocatorWaitForOptions() : new LocatorWaitForOptions(_options);
        options.State = State();

        await element.WaitForAsync(options).ConfigureAwait(false);
    }

    /// <summary>The state actually waited for: what the options say, else what <see cref="ToBe"/> said.</summary>
    private WaitForSelectorState State() => _options?.State ?? _state;

    /// <summary>A wait for the address bar rather than for an element.</summary>
    public sealed class TheUrl : IInteraction
    {
        private readonly string? _glob;
        private readonly Regex? _pattern;
        private readonly PageWaitForURLOptions? _options;

        internal TheUrl(string? glob, Regex? pattern, PageWaitForURLOptions? options)
        {
            _glob = glob;
            _pattern = pattern;
            _options = options;
        }

        /// <summary>What the actor is doing.</summary>
        public string Description => $"waits for the URL to match {_glob ?? _pattern!.ToString()}";

        /// <summary>The same wait, carried out with Playwright's own options.</summary>
        /// <param name="options">Anything <see cref="IPage.WaitForURLAsync(string, PageWaitForURLOptions)"/> accepts.</param>
        public TheUrl With(PageWaitForURLOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            return new TheUrl(_glob, _pattern, new PageWaitForURLOptions(options));
        }

        /// <inheritdoc />
        public async Task PerformAsAsync(Actor actor)
        {
            ArgumentNullException.ThrowIfNull(actor);

            var page = await actor.Using<BrowseTheWeb>().PageAsync(actor).ConfigureAwait(false);

            if (_glob is not null)
            {
                await page.WaitForURLAsync(_glob, _options).ConfigureAwait(false);
            }
            else
            {
                await page.WaitForURLAsync(_pattern!, _options).ConfigureAwait(false);
            }
        }
    }

    /// <summary>A wait for the page as a whole rather than for an element.</summary>
    public sealed class TheLoadState : IInteraction
    {
        private readonly LoadState _state;
        private readonly PageWaitForLoadStateOptions? _options;

        internal TheLoadState(LoadState state, PageWaitForLoadStateOptions? options)
        {
            _state = state;
            _options = options;
        }

        /// <summary>What the actor is doing.</summary>
        public string Description => $"waits for the page to reach {_state.ToString().ToLowerInvariant()}";

        /// <summary>The same wait, carried out with Playwright's own options.</summary>
        /// <param name="options">Anything <see cref="IPage.WaitForLoadStateAsync"/> accepts.</param>
        public TheLoadState With(PageWaitForLoadStateOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            return new TheLoadState(_state, new PageWaitForLoadStateOptions(options));
        }

        /// <inheritdoc />
        public async Task PerformAsAsync(Actor actor)
        {
            ArgumentNullException.ThrowIfNull(actor);

            var page = await actor.Using<BrowseTheWeb>().PageAsync(actor).ConfigureAwait(false);
            await page.WaitForLoadStateAsync(_state, _options).ConfigureAwait(false);
        }
    }
}

/// <summary>Takes a screenshot and attaches it to the running test.</summary>
/// <remarks>
/// The same attachment a <see cref="BrowserSession.CaptureScreenshotAsync"/> makes, so the file
/// lands beside the test's other artifacts and reaches every reporter. An actor's screenshots carry
/// their session's name, which is what stops two actors in one scenario overwriting each other's.
/// </remarks>
public sealed class TakeScreenshot : IInteraction
{
    private readonly string _fileName;

    private TakeScreenshot(string fileName) => _fileName = fileName;

    /// <summary>A screenshot of the whole page.</summary>
    public static TakeScreenshot OfThePage { get; } = new("screenshot.png");

    /// <summary>What the actor is doing.</summary>
    public string Description => "takes a screenshot";

    /// <summary>A screenshot of one element.</summary>
    /// <param name="target">What to photograph.</param>
    public static OfAnElement Of(Target target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new OfAnElement(target, $"{target.Name}.png");
    }

    /// <summary>The same screenshot, filed under a name of your own.</summary>
    /// <param name="fileName">What to call it. Named after the step or the scenario, normally.</param>
    public TakeScreenshot Named(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        return new TakeScreenshot(fileName);
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var session = await actor.Using<BrowseTheWeb>().SessionAsync(actor).ConfigureAwait(false);
        await session.CaptureScreenshotAsync(_fileName).ConfigureAwait(false);
    }

    /// <summary>A screenshot of one element rather than of the page.</summary>
    public sealed class OfAnElement : IInteraction
    {
        private readonly Target _target;
        private readonly string _fileName;

        internal OfAnElement(Target target, string fileName)
        {
            _target = target;
            _fileName = fileName;
        }

        /// <summary>What the actor is doing.</summary>
        public string Description => $"takes a screenshot of {_target.Name}";

        /// <summary>The same screenshot, filed under a name of your own.</summary>
        /// <param name="fileName">What to call it.</param>
        public OfAnElement Named(string fileName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            return new OfAnElement(_target, fileName);
        }

        /// <inheritdoc />
        public async Task PerformAsAsync(Actor actor)
        {
            ArgumentNullException.ThrowIfNull(actor);

            var test = PreceptTestContext.Current
                ?? throw new InvalidOperationException(
                    "There is no test running, so a screenshot has nowhere to be attached.");

            var element = await _target.ForAsync(actor).ConfigureAwait(false);
            var image = await element.ScreenshotAsync().ConfigureAwait(false);

            await test.AttachAsync(_fileName, image, "Screenshot").ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Anything Playwright can do that this module has not named. The escape hatch, and the reason the
/// list of interactions above does not have to be exhaustive.
/// </summary>
/// <remarks>
/// The description is not optional, because the log line is the whole difference between a step and
/// a lambda: write it in the third person and without the actor's name, the way every other
/// interaction does — "drags the slider to the middle", not "drag slider".
/// </remarks>
/// <example>
/// <code>
/// await alice.AttemptsToAsync(
///     Do.OnThePage("dismisses the cookie banner", page => page.EvaluateAsync("localStorage.setItem('cookies', 'ok')")),
///     Do.On(Player.Timeline, "scrubs to the middle", timeline => timeline.HoverAsync(new() { Position = new() { X = 120, Y = 4 } })));
/// </code>
/// </example>
public sealed class Do : IInteraction
{
    private readonly Func<Actor, Task> _action;

    private Do(string description, Func<Actor, Task> action)
    {
        Description = description;
        _action = action;
    }

    /// <summary>What the actor is doing.</summary>
    public string Description { get; }

    /// <summary>Something with the actor's page.</summary>
    /// <param name="description">What the log says the actor is doing.</param>
    /// <param name="action">What to do with the page they are on.</param>
    public static Do OnThePage(string description, Func<IPage, Task> action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(action);

        return new Do(description, async actor =>
            await action(await actor.Using<BrowseTheWeb>().PageAsync(actor).ConfigureAwait(false)).ConfigureAwait(false));
    }

    /// <summary>Something with one element, resolved against the actor's page as any target is.</summary>
    /// <param name="target">What to do it to.</param>
    /// <param name="description">What the log says the actor is doing.</param>
    /// <param name="action">What to do with the element.</param>
    public static Do On(Target target, string description, Func<ILocator, Task> action)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(action);

        return new Do(description, async actor =>
            await action(await target.ForAsync(actor).ConfigureAwait(false)).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return _action(actor);
    }
}

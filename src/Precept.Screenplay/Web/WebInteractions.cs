using Microsoft.Playwright;
using Precept.Web;

namespace Precept.Screenplay.Web;

/// <summary>Goes to a page, or moves through the browser's history.</summary>
/// <remarks>
/// <para>
/// Like every interaction in this module, an instance is immutable and carries no page of its own —
/// the actor performing it supplies that. One is therefore safe to build once and keep: a suite
/// that repeats a step can hoist it into a field, <c>static readonly IInteraction OpenSignIn =
/// Navigate.To("/login");</c>, and share it across tests, actors and retries.
/// </para>
/// <para>
/// <see cref="With(PageGotoOptions)"/> is the shape every interaction here uses to reach the
/// knobs Playwright has and Precept does not restate: the call takes Playwright's own options
/// object, copies it, and returns a new interaction. Precept declares one interaction per Playwright
/// method and nothing more — a right-click is <c>Click.On(…).With(new() { Button = MouseButton.Right })</c>
/// rather than an interaction of its own, and anything with no method behind it at all is
/// <see cref="Do"/>.
/// </para>
/// </remarks>
public sealed class Navigate : IInteraction
{
    private readonly string _url;
    private readonly PageGotoOptions? _options;

    private Navigate(string url, PageGotoOptions? options)
    {
        _url = url;
        _options = options;
    }

    /// <summary>What the actor is doing.</summary>
    public string Description => $"opens {_url}";

    /// <summary>Goes back one entry in the browser's history.</summary>
    public static Backwards Back { get; } = new(null);

    /// <summary>Goes forward one entry in the browser's history.</summary>
    public static Forwards Forward { get; } = new(null);

    /// <summary>Navigates to <paramref name="url"/>, resolving a relative path against
    /// <see cref="PreceptWebSettings.BaseUrl"/>.</summary>
    /// <param name="url">Where to go.</param>
    public static Navigate To(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        return new Navigate(url, null);
    }

    /// <summary>The same navigation, carried out with Playwright's own options.</summary>
    /// <param name="options">Anything <see cref="IPage.GotoAsync"/> accepts — a wait-until state, a
    /// timeout, a referer.</param>
    public Navigate With(PageGotoOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Navigate(_url, new PageGotoOptions(options));
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var page = await actor.Using<BrowseTheWeb>().PageAsync(actor).ConfigureAwait(false);
        await page.GotoAsync(_url, _options).ConfigureAwait(false);
    }

    /// <summary>A step back through the browser's history. Reached as <see cref="Navigate.Back"/>.</summary>
    /// <remarks>
    /// A type of its own rather than a mode of <see cref="Navigate"/>, because going back takes
    /// Playwright's <see cref="PageGoBackOptions"/> and going to a URL takes
    /// <see cref="PageGotoOptions"/> — one class carrying both would have to refuse one of them at
    /// run time.
    /// </remarks>
    public sealed class Backwards : IInteraction
    {
        private readonly PageGoBackOptions? _options;

        internal Backwards(PageGoBackOptions? options) => _options = options;

        /// <summary>What the actor is doing.</summary>
        public string Description => "goes back";

        /// <summary>The same step, carried out with Playwright's own options.</summary>
        /// <param name="options">Anything <see cref="IPage.GoBackAsync"/> accepts.</param>
        public Backwards With(PageGoBackOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            return new Backwards(new PageGoBackOptions(options));
        }

        /// <inheritdoc />
        public async Task PerformAsAsync(Actor actor)
        {
            ArgumentNullException.ThrowIfNull(actor);

            var page = await actor.Using<BrowseTheWeb>().PageAsync(actor).ConfigureAwait(false);
            await page.GoBackAsync(_options).ConfigureAwait(false);
        }
    }

    /// <summary>A step forward through the browser's history. Reached as <see cref="Navigate.Forward"/>.</summary>
    public sealed class Forwards : IInteraction
    {
        private readonly PageGoForwardOptions? _options;

        internal Forwards(PageGoForwardOptions? options) => _options = options;

        /// <summary>What the actor is doing.</summary>
        public string Description => "goes forward";

        /// <summary>The same step, carried out with Playwright's own options.</summary>
        /// <param name="options">Anything <see cref="IPage.GoForwardAsync"/> accepts.</param>
        public Forwards With(PageGoForwardOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            return new Forwards(new PageGoForwardOptions(options));
        }

        /// <inheritdoc />
        public async Task PerformAsAsync(Actor actor)
        {
            ArgumentNullException.ThrowIfNull(actor);

            var page = await actor.Using<BrowseTheWeb>().PageAsync(actor).ConfigureAwait(false);
            await page.GoForwardAsync(_options).ConfigureAwait(false);
        }
    }
}

/// <summary>Reloads the page the actor is on.</summary>
/// <remarks>
/// Taking no parameters, there is nothing to distinguish one instance from another, so the type
/// exposes the single one there is ever a reason to have. This is the shape any parameterless
/// interaction should take.
/// </remarks>
public sealed class Reload : IInteraction
{
    private readonly PageReloadOptions? _options;

    private Reload(PageReloadOptions? options) => _options = options;

    /// <summary>The interaction. There is only ever this one.</summary>
    public static Reload ThePage { get; } = new(null);

    /// <summary>What the actor is doing.</summary>
    public string Description => "reloads the page";

    /// <summary>The same reload, carried out with Playwright's own options.</summary>
    /// <param name="options">Anything <see cref="IPage.ReloadAsync"/> accepts.</param>
    public Reload With(PageReloadOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Reload(new PageReloadOptions(options));
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var page = await actor.Using<BrowseTheWeb>().PageAsync(actor).ConfigureAwait(false);
        await page.ReloadAsync(_options).ConfigureAwait(false);
    }
}

/// <summary>Clicks an element.</summary>
public sealed class Click : IInteraction
{
    private readonly Target _target;
    private readonly LocatorClickOptions? _options;

    private Click(Target target, LocatorClickOptions? options)
    {
        _target = target;
        _options = options;
    }

    /// <summary>What the actor is doing.</summary>
    public string Description => $"clicks {_target.Name}";

    /// <summary>Clicks <paramref name="target"/>.</summary>
    /// <param name="target">What to click.</param>
    public static Click On(Target target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new Click(target, null);
    }

    /// <summary>The same click, carried out with Playwright's own options.</summary>
    /// <param name="options">Anything <see cref="ILocator.ClickAsync"/> accepts — a modifier key, a
    /// mouse button, a position within the element, <c>Force</c>.</param>
    /// <example>
    /// <code>
    /// Click.On(Board.Card).With(new() { Button = MouseButton.Right });
    /// Click.On(Board.Card).With(new() { Modifiers = [KeyboardModifier.Shift] });
    /// </code>
    /// </example>
    public Click With(LocatorClickOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Click(_target, new LocatorClickOptions(options));
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        await element.ClickAsync(_options).ConfigureAwait(false);
    }
}

/// <summary>Double-clicks an element.</summary>
/// <remarks>
/// Its own interaction rather than a <see cref="Click"/> with a click count, because Playwright's
/// double click is its own method: it dispatches <c>dblclick</c>, which two clicks do not.
/// </remarks>
public sealed class DoubleClick : IInteraction
{
    private readonly Target _target;
    private readonly LocatorDblClickOptions? _options;

    private DoubleClick(Target target, LocatorDblClickOptions? options)
    {
        _target = target;
        _options = options;
    }

    /// <summary>What the actor is doing.</summary>
    public string Description => $"double-clicks {_target.Name}";

    /// <summary>Double-clicks <paramref name="target"/>.</summary>
    /// <param name="target">What to double-click.</param>
    public static DoubleClick On(Target target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new DoubleClick(target, null);
    }

    /// <summary>The same double click, carried out with Playwright's own options.</summary>
    /// <param name="options">Anything <see cref="ILocator.DblClickAsync"/> accepts.</param>
    public DoubleClick With(LocatorDblClickOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new DoubleClick(_target, new LocatorDblClickOptions(options));
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        await element.DblClickAsync(_options).ConfigureAwait(false);
    }
}

/// <summary>Moves the pointer over an element, without clicking it.</summary>
public sealed class Hover : IInteraction
{
    private readonly Target _target;
    private readonly LocatorHoverOptions? _options;

    private Hover(Target target, LocatorHoverOptions? options)
    {
        _target = target;
        _options = options;
    }

    /// <summary>What the actor is doing.</summary>
    public string Description => $"hovers over {_target.Name}";

    /// <summary>Hovers over <paramref name="target"/>.</summary>
    /// <param name="target">What to hover over.</param>
    public static Hover Over(Target target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new Hover(target, null);
    }

    /// <summary>The same hover, carried out with Playwright's own options.</summary>
    /// <param name="options">Anything <see cref="ILocator.HoverAsync"/> accepts.</param>
    public Hover With(LocatorHoverOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Hover(_target, new LocatorHoverOptions(options));
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        await element.HoverAsync(_options).ConfigureAwait(false);
    }
}

/// <summary>Drags one element onto another.</summary>
public sealed class Drag : IInteraction
{
    private readonly Target _source;
    private readonly Target _destination;
    private readonly LocatorDragToOptions? _options;

    private Drag(Target source, Target destination, LocatorDragToOptions? options)
    {
        _source = source;
        _destination = destination;
        _options = options;
    }

    /// <summary>What the actor is doing.</summary>
    public string Description => $"drags {_source.Name} onto {_destination.Name}";

    /// <summary>The element to drag. Finish the sentence with <see cref="Dragged.Onto"/>.</summary>
    /// <param name="source">What to drag.</param>
    public static Dragged The(Target source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new Dragged(source);
    }

    /// <summary>The same drag, carried out with Playwright's own options.</summary>
    /// <param name="options">Anything <see cref="ILocator.DragToAsync"/> accepts — the point on each
    /// element the gesture starts and ends at, <c>Force</c>.</param>
    public Drag With(LocatorDragToOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Drag(_source, _destination, new LocatorDragToOptions(options));
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        // Both ends are resolved against the same page in one go: Playwright drags one locator to
        // another, and two locators from two pages have nothing to drag between them.
        var page = await actor.Using<BrowseTheWeb>().PageAsync(actor).ConfigureAwait(false);
        await _source.On(page).DragToAsync(_destination.On(page), _options).ConfigureAwait(false);
    }

    /// <summary>An element on its way somewhere.</summary>
    /// <param name="Source">What is being dragged.</param>
    /// <remarks>
    /// An intermediate step rather than an interaction: an element with nowhere to be dropped cannot
    /// be performed, and this is what stops one being built.
    /// </remarks>
    public readonly record struct Dragged(Target Source)
    {
        /// <summary>Drops it on <paramref name="destination"/>.</summary>
        /// <param name="destination">Where it lands.</param>
        public Drag Onto(Target destination)
        {
            ArgumentNullException.ThrowIfNull(destination);
            return new Drag(Source, destination, null);
        }
    }
}

/// <summary>Scrolls an element into view.</summary>
/// <remarks>
/// Rarely needed: Playwright scrolls to an element before acting on it, and a web-first assertion
/// waits for one. Reach for this where the page itself reacts to being scrolled — a list that loads
/// its next page, an animation that starts when its section comes into view.
/// </remarks>
public sealed class Scroll : IInteraction
{
    private readonly Target _target;
    private readonly LocatorScrollIntoViewIfNeededOptions? _options;

    private Scroll(Target target, LocatorScrollIntoViewIfNeededOptions? options)
    {
        _target = target;
        _options = options;
    }

    /// <summary>What the actor is doing.</summary>
    public string Description => $"scrolls to {_target.Name}";

    /// <summary>Scrolls until <paramref name="target"/> is in view.</summary>
    /// <param name="target">What to bring into view.</param>
    public static Scroll To(Target target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new Scroll(target, null);
    }

    /// <summary>The same scroll, carried out with Playwright's own options.</summary>
    /// <param name="options">Anything <see cref="ILocator.ScrollIntoViewIfNeededAsync"/> accepts.</param>
    public Scroll With(LocatorScrollIntoViewIfNeededOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Scroll(_target, new LocatorScrollIntoViewIfNeededOptions(options));
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        await element.ScrollIntoViewIfNeededAsync(_options).ConfigureAwait(false);
    }
}

/// <summary>Types into an element, replacing whatever is in it.</summary>
public sealed class Enter : IInteraction
{
    private readonly Typed _text;
    private readonly Target _target;
    private readonly LocatorFillOptions? _options;

    private Enter(Typed text, Target target, LocatorFillOptions? options)
    {
        _text = text;
        _target = target;
        _options = options;
    }

    /// <summary>What the actor is doing.</summary>
    public string Description => $"enters '{_text.Logged}' into {_target.Name}";

    /// <summary>The text to type. Finish the sentence with <see cref="Typed.Into"/>.</summary>
    /// <param name="text">What to type.</param>
    public static Typed The(string text) => new(text, text);

    /// <summary>
    /// Text that is masked in the log — a password, a card number, a token. It reaches the page
    /// unchanged; only the line written to the report is replaced.
    /// </summary>
    /// <param name="text">What to type.</param>
    /// <remarks>
    /// Worth reaching for by default on a credential: a test's log is published as MTP standard
    /// output and forwarded to every reporter, so a password typed with <see cref="The"/> ends up in
    /// the TRX file and in ReportPortal.
    /// </remarks>
    public static Typed TheSecret(string text) => new(text, "••••••");

    /// <summary>The same typing, carried out with Playwright's own options.</summary>
    /// <param name="options">Anything <see cref="ILocator.FillAsync"/> accepts.</param>
    public Enter With(LocatorFillOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Enter(_text, _target, new LocatorFillOptions(options));
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        await element.FillAsync(_text.Text, _options).ConfigureAwait(false);
    }

    /// <summary>Text on its way into an element.</summary>
    /// <param name="Text">What is typed.</param>
    /// <param name="Logged">What the log says was typed.</param>
    /// <remarks>
    /// An intermediate step rather than an interaction: text with nowhere to go cannot be performed,
    /// and this is what stops one being built.
    /// </remarks>
    public readonly record struct Typed(string Text, string Logged)
    {
        /// <summary>Types it into <paramref name="target"/>, replacing what is there.</summary>
        /// <param name="target">Where to type it.</param>
        public Enter Into(Target target)
        {
            ArgumentNullException.ThrowIfNull(target);
            return new Enter(this, target, null);
        }

        /// <summary>
        /// Types it into <paramref name="target"/> one key at a time, leaving what is there.
        /// </summary>
        /// <param name="target">Where to type it.</param>
        /// <remarks>
        /// Playwright's <see cref="ILocator.PressSequentiallyAsync"/>: each character is a real key
        /// press, which is what an autocomplete listening for <c>keydown</c> needs and what
        /// <see cref="Into"/> — one <c>fill</c>, one <c>input</c> event — does not give it. Slower,
        /// and it appends rather than replaces, so pair it with <see cref="Clear"/> where the box
        /// might not be empty.
        /// </remarks>
        public KeyByKey KeyByKeyInto(Target target)
        {
            ArgumentNullException.ThrowIfNull(target);
            return new KeyByKey(this, target, null);
        }
    }

    /// <summary>Typing that arrives one key press at a time.</summary>
    public sealed class KeyByKey : IInteraction
    {
        private readonly Typed _text;
        private readonly Target _target;
        private readonly LocatorPressSequentiallyOptions? _options;

        internal KeyByKey(Typed text, Target target, LocatorPressSequentiallyOptions? options)
        {
            _text = text;
            _target = target;
            _options = options;
        }

        /// <summary>What the actor is doing.</summary>
        public string Description => $"types '{_text.Logged}' into {_target.Name}, key by key";

        /// <summary>The same typing, carried out with Playwright's own options.</summary>
        /// <param name="options">Anything <see cref="ILocator.PressSequentiallyAsync"/> accepts — a
        /// delay between key presses, for a page that debounces.</param>
        public KeyByKey With(LocatorPressSequentiallyOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            return new KeyByKey(_text, _target, new LocatorPressSequentiallyOptions(options));
        }

        /// <inheritdoc />
        public async Task PerformAsAsync(Actor actor)
        {
            ArgumentNullException.ThrowIfNull(actor);

            var element = await _target.ForAsync(actor).ConfigureAwait(false);
            await element.PressSequentiallyAsync(_text.Text, _options).ConfigureAwait(false);
        }
    }
}

/// <summary>Empties an input.</summary>
public sealed class Clear : IInteraction
{
    private readonly Target _target;
    private readonly LocatorClearOptions? _options;

    private Clear(Target target, LocatorClearOptions? options)
    {
        _target = target;
        _options = options;
    }

    /// <summary>What the actor is doing.</summary>
    public string Description => $"clears {_target.Name}";

    /// <summary>Empties <paramref name="target"/>.</summary>
    /// <param name="target">What to empty.</param>
    public static Clear The(Target target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new Clear(target, null);
    }

    /// <summary>The same clearing, carried out with Playwright's own options.</summary>
    /// <param name="options">Anything <see cref="ILocator.ClearAsync"/> accepts.</param>
    public Clear With(LocatorClearOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Clear(_target, new LocatorClearOptions(options));
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        await element.ClearAsync(_options).ConfigureAwait(false);
    }
}

/// <summary>Presses a key.</summary>
/// <remarks>
/// The key is Playwright's own name for it — <c>Enter</c>, <c>Escape</c>, <c>Tab</c>,
/// <c>ArrowDown</c>, or a combination such as <c>Control+A</c>.
/// </remarks>
/// <example>
/// <code>
/// Press.The("Escape");                     // wherever the focus is
/// Press.The("Enter").On(Search.Box);       // on a particular element
/// </code>
/// </example>
public sealed class Press : IInteraction
{
    private readonly string _key;
    private readonly float? _delay;

    private Press(string key, float? delay)
    {
        _key = key;
        _delay = delay;
    }

    /// <summary>What the actor is doing.</summary>
    public string Description => $"presses {_key}";

    /// <summary>Presses <paramref name="key"/> wherever the focus is.</summary>
    /// <param name="key">Playwright's name for the key, or a combination.</param>
    public static Press The(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return new Press(key, null);
    }

    /// <summary>Presses the key on a particular element, focusing it first.</summary>
    /// <param name="target">What to press it on.</param>
    public OnTarget On(Target target)
    {
        ArgumentNullException.ThrowIfNull(target);

        // The keyboard's only knob is the delay, and the locator has it too, so choosing a target
        // after setting one carries it rather than dropping it silently.
        return new OnTarget(_key, target, _delay is null ? null : new LocatorPressOptions { Delay = _delay });
    }

    /// <summary>The same key press, carried out with Playwright's own options.</summary>
    /// <param name="options">Anything <see cref="IKeyboard.PressAsync"/> accepts.</param>
    public Press With(KeyboardPressOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Press(_key, options.Delay);
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var page = await actor.Using<BrowseTheWeb>().PageAsync(actor).ConfigureAwait(false);
        await page.Keyboard.PressAsync(_key, _delay is null ? null : new KeyboardPressOptions { Delay = _delay })
            .ConfigureAwait(false);
    }

    /// <summary>A key press aimed at one element. Reached through <see cref="Press.On"/>.</summary>
    public sealed class OnTarget : IInteraction
    {
        private readonly string _key;
        private readonly Target _target;
        private readonly LocatorPressOptions? _options;

        internal OnTarget(string key, Target target, LocatorPressOptions? options)
        {
            _key = key;
            _target = target;
            _options = options;
        }

        /// <summary>What the actor is doing.</summary>
        public string Description => $"presses {_key} on {_target.Name}";

        /// <summary>The same key press, carried out with Playwright's own options.</summary>
        /// <param name="options">Anything <see cref="ILocator.PressAsync"/> accepts.</param>
        public OnTarget With(LocatorPressOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            return new OnTarget(_key, _target, new LocatorPressOptions(options));
        }

        /// <inheritdoc />
        public async Task PerformAsAsync(Actor actor)
        {
            ArgumentNullException.ThrowIfNull(actor);

            var element = await _target.ForAsync(actor).ConfigureAwait(false);
            await element.PressAsync(_key, _options).ConfigureAwait(false);
        }
    }
}

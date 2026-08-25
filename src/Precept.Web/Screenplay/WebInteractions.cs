using Microsoft.Playwright;

namespace Precept.Web.Screenplay;

/// <summary>Goes to a page.</summary>
/// <remarks>
/// Like every interaction in this module, an instance is immutable and carries no page of its own —
/// the actor performing it supplies that. One is therefore safe to build once and keep: a suite
/// that repeats a step can hoist it into a field, <c>static readonly IInteraction OpenSignIn =
/// Navigate.To("/login");</c>, and share it across tests, actors and retries.
/// </remarks>
public sealed class Navigate : IInteraction
{
    private readonly string _url;

    private Navigate(string url) => _url = url;

    /// <summary>What the actor is doing.</summary>
    public string Description => $"opens {_url}";

    /// <summary>Navigates to <paramref name="url"/>, resolving a relative path against
    /// <see cref="PreceptWebSettings.BaseUrl"/>.</summary>
    /// <param name="url">Where to go.</param>
    public static Navigate To(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        return new Navigate(url);
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var page = await actor.Using<BrowseTheWeb>().PageAsync(actor).ConfigureAwait(false);
        await page.GotoAsync(_url).ConfigureAwait(false);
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
    private Reload()
    {
    }

    /// <summary>The interaction. There is only ever this one.</summary>
    public static Reload ThePage { get; } = new();

    /// <summary>What the actor is doing.</summary>
    public string Description => "reloads the page";

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var page = await actor.Using<BrowseTheWeb>().PageAsync(actor).ConfigureAwait(false);
        await page.ReloadAsync().ConfigureAwait(false);
    }
}

/// <summary>Clicks an element.</summary>
public sealed class Click : IInteraction
{
    private readonly Target _target;

    private Click(Target target) => _target = target;

    /// <summary>What the actor is doing.</summary>
    public string Description => $"clicks {_target.Name}";

    /// <summary>Clicks <paramref name="target"/>.</summary>
    /// <param name="target">What to click.</param>
    public static Click On(Target target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new Click(target);
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        await element.ClickAsync().ConfigureAwait(false);
    }
}

/// <summary>Types into an element, replacing whatever is in it.</summary>
public sealed class Enter : IInteraction
{
    private readonly Typed _text;
    private readonly Target _target;

    private Enter(Typed text, Target target)
    {
        _text = text;
        _target = target;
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

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        await element.FillAsync(_text.Text).ConfigureAwait(false);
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
        /// <summary>Types it into <paramref name="target"/>.</summary>
        /// <param name="target">Where to type it.</param>
        public Enter Into(Target target)
        {
            ArgumentNullException.ThrowIfNull(target);
            return new Enter(this, target);
        }
    }
}

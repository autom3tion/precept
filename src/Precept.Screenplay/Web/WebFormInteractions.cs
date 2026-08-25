using Microsoft.Playwright;
using Precept.Web;

namespace Precept.Screenplay.Web;

/// <summary>Chooses one or more options in a <c>&lt;select&gt;</c>.</summary>
/// <remarks>
/// An option is named by its label — what the person sees — or by its value, which is what the
/// markup says. Where neither is what you have, <see cref="The(SelectOptionValue[])"/> takes
/// Playwright's own descriptor, which also matches by index.
/// </remarks>
/// <example>
/// <code>
/// Select.TheOption("Blue").In(Preferences.Colour);
/// Select.TheValue("gb").In(Checkout.Country);
/// Select.TheOptions("Red", "Blue").In(Preferences.Colours);   // a multi-select
/// Select.The(new SelectOptionValue { Index = 2 }).In(Preferences.Colour);
/// </code>
/// </example>
public sealed class Select : IInteraction
{
    private readonly Chosen _chosen;
    private readonly Target _target;
    private readonly LocatorSelectOptionOptions? _options;

    private Select(Chosen chosen, Target target, LocatorSelectOptionOptions? options)
    {
        _chosen = chosen;
        _target = target;
        _options = options;
    }

    /// <summary>What the actor is doing.</summary>
    public string Description => $"selects {_chosen.Described} in {_target.Name}";

    /// <summary>The option with this label. Finish the sentence with <see cref="Chosen.In"/>.</summary>
    /// <param name="label">The label the person reading the page sees.</param>
    public static Chosen TheOption(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        return new Chosen([new SelectOptionValue { Label = label }]);
    }

    /// <summary>Several options, by label, for a multi-select.</summary>
    /// <param name="labels">The labels to choose.</param>
    public static Chosen TheOptions(params string[] labels)
    {
        ArgumentNullException.ThrowIfNull(labels);
        return new Chosen([.. labels.Select(label => new SelectOptionValue { Label = label })]);
    }

    /// <summary>The option with this value.</summary>
    /// <param name="value">The <c>value</c> attribute of the option.</param>
    public static Chosen TheValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new Chosen([new SelectOptionValue { Value = value }]);
    }

    /// <summary>Several options, by value, for a multi-select.</summary>
    /// <param name="values">The values to choose.</param>
    public static Chosen TheValues(params string[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new Chosen([.. values.Select(value => new SelectOptionValue { Value = value })]);
    }

    /// <summary>Options described the way Playwright describes them — by label, value or index.</summary>
    /// <param name="options">What to choose.</param>
    public static Chosen The(params SelectOptionValue[] options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Chosen(options);
    }

    /// <summary>The same choice, carried out with Playwright's own options.</summary>
    /// <param name="options">Anything <see cref="ILocator.SelectOptionAsync(IEnumerable{SelectOptionValue}, LocatorSelectOptionOptions)"/> accepts.</param>
    public Select With(LocatorSelectOptionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Select(_chosen, _target, new LocatorSelectOptionOptions(options));
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        await element.SelectOptionAsync(_chosen.Values, _options).ConfigureAwait(false);
    }

    /// <summary>Options on their way into a list.</summary>
    /// <param name="Values">What is being chosen.</param>
    /// <remarks>
    /// An intermediate step rather than an interaction: options with no list to be chosen in cannot
    /// be performed, and this is what stops one being built.
    /// </remarks>
    public readonly record struct Chosen(IReadOnlyList<SelectOptionValue> Values)
    {
        /// <summary>Chooses them in <paramref name="target"/>.</summary>
        /// <param name="target">The list to choose in.</param>
        public Select In(Target target)
        {
            ArgumentNullException.ThrowIfNull(target);
            return new Select(this, target, null);
        }

        /// <summary>How the log names what was chosen.</summary>
        internal string Described => string.Join(
            ", ",
            Values.Select(value => value.Label ?? value.Value ?? $"option {value.Index}"));
    }
}

/// <summary>Ticks a checkbox or a radio button, leaving one that is already ticked alone.</summary>
public sealed class Check : IInteraction
{
    private readonly Target _target;
    private readonly LocatorCheckOptions? _options;

    private Check(Target target, LocatorCheckOptions? options)
    {
        _target = target;
        _options = options;
    }

    /// <summary>What the actor is doing.</summary>
    public string Description => $"checks {_target.Name}";

    /// <summary>Ticks <paramref name="target"/>.</summary>
    /// <param name="target">What to tick.</param>
    public static Check The(Target target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new Check(target, null);
    }

    /// <summary>The same tick, carried out with Playwright's own options.</summary>
    /// <param name="options">Anything <see cref="ILocator.CheckAsync"/> accepts.</param>
    public Check With(LocatorCheckOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Check(_target, new LocatorCheckOptions(options));
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        await element.CheckAsync(_options).ConfigureAwait(false);
    }
}

/// <summary>Unticks a checkbox, leaving one that is already unticked alone.</summary>
public sealed class Uncheck : IInteraction
{
    private readonly Target _target;
    private readonly LocatorUncheckOptions? _options;

    private Uncheck(Target target, LocatorUncheckOptions? options)
    {
        _target = target;
        _options = options;
    }

    /// <summary>What the actor is doing.</summary>
    public string Description => $"unchecks {_target.Name}";

    /// <summary>Unticks <paramref name="target"/>.</summary>
    /// <param name="target">What to untick.</param>
    public static Uncheck The(Target target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new Uncheck(target, null);
    }

    /// <summary>The same untick, carried out with Playwright's own options.</summary>
    /// <param name="options">Anything <see cref="ILocator.UncheckAsync"/> accepts.</param>
    public Uncheck With(LocatorUncheckOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Uncheck(_target, new LocatorUncheckOptions(options));
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        await element.UncheckAsync(_options).ConfigureAwait(false);
    }
}

/// <summary>Gives a file input its files.</summary>
/// <remarks>
/// This sets the input's files directly, which is Playwright's way and needs no file chooser to be
/// opened — so it works on a hidden input, which most styled upload controls have. A page that opens
/// a chooser instead, or a drag-and-drop dropzone with no input behind it, is a
/// <see cref="Do.OnThePage"/> away.
/// </remarks>
public sealed class Upload : IInteraction
{
    private readonly IReadOnlyList<string> _paths;
    private readonly Target _target;
    private readonly LocatorSetInputFilesOptions? _options;

    private Upload(IReadOnlyList<string> paths, Target target, LocatorSetInputFilesOptions? options)
    {
        _paths = paths;
        _target = target;
        _options = options;
    }

    /// <summary>What the actor is doing.</summary>
    public string Description => _paths.Count == 0
        ? $"removes the files from {_target.Name}"
        : $"uploads {string.Join(", ", _paths.Select(Path.GetFileName))} to {_target.Name}";

    /// <summary>One file. Finish the sentence with <see cref="Chosen.To"/>.</summary>
    /// <param name="path">Its path, absolute or relative to the working directory.</param>
    public static Chosen The(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new Chosen([path]);
    }

    /// <summary>Several files, for an input that takes more than one.</summary>
    /// <param name="paths">Their paths.</param>
    public static Chosen These(params string[] paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new Chosen(paths);
    }

    /// <summary>No files, which is how an input that has some is emptied.</summary>
    public static Chosen Nothing { get; } = new([]);

    /// <summary>The same upload, carried out with Playwright's own options.</summary>
    /// <param name="options">Anything <see cref="ILocator.SetInputFilesAsync(IEnumerable{string}, LocatorSetInputFilesOptions)"/> accepts.</param>
    public Upload With(LocatorSetInputFilesOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Upload(_paths, _target, new LocatorSetInputFilesOptions(options));
    }

    /// <inheritdoc />
    public async Task PerformAsAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        await element.SetInputFilesAsync(_paths, _options).ConfigureAwait(false);
    }

    /// <summary>Files on their way into an input.</summary>
    /// <param name="Paths">What is being uploaded.</param>
    /// <remarks>
    /// An intermediate step rather than an interaction: files with no input to go into cannot be
    /// performed, and this is what stops one being built.
    /// </remarks>
    public readonly record struct Chosen(IReadOnlyList<string> Paths)
    {
        /// <summary>Gives them to <paramref name="target"/>.</summary>
        /// <param name="target">The file input.</param>
        public Upload To(Target target)
        {
            ArgumentNullException.ThrowIfNull(target);
            return new Upload(Paths, target, null);
        }
    }
}

using System.Collections.Concurrent;

namespace Precept.Screenplay;

/// <summary>
/// Someone the test acts as. An actor holds the abilities they were granted, performs tasks with
/// them, and answers questions about what they can see.
/// </summary>
/// <remarks>
/// <para>
/// Actors belong to the test that asked for them — and to the attempt, since a retry runs in a new
/// <see cref="PreceptTestContext"/> and therefore starts with a new cast. That is deliberate: an
/// actor carrying a page from the attempt that failed is the staleness the web module's page context
/// exists to avoid, one level up.
/// </para>
/// <para>
/// Two actors are two independent sets of abilities, so a scenario can drive two signed-in users at
/// the same moment — <c>await Task.WhenAll(alice.AttemptsToAsync(…), bob.AttemptsToAsync(…))</c>.
/// Every logged line is prefixed with the actor's name, which is what keeps that readable.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// var alice = Actor.Named("alice").WhoCanBrowseTheWeb();
///
/// await alice.AttemptsToAsync(new SignIn("ada@example.com", "correct horse"));
/// await Assert.That(alice.Sees(Dashboard.Greeting)).ToHaveTextAsync("Hello, Ada");
///
/// // Two users at once, each with their own cookies and their own page.
/// await Task.WhenAll(alice.AttemptsToAsync(Share.TheDocument), bob.AttemptsToAsync(Reload.ThePage));
/// </code>
/// </example>
public sealed class Actor
{
    private const string CastKey = "precept.screenplay.cast";

    private const string CurrentKey = "precept.screenplay.current";

    private readonly ConcurrentDictionary<Type, IAbility> _abilities = [];

    private int _depth;

    private Actor(string name) => Name = name;

    /// <summary>What this actor is called. Used in the log, and by an ability that identifies a
    /// resource by it — a browser session, a signed-in identity.</summary>
    public string Name { get; }

    /// <summary>
    /// The actor of this name for the running test, created on first use. Asking twice in one test
    /// gives the same actor, with the abilities already granted — so a hook can equip them and a
    /// step can simply use them.
    /// </summary>
    /// <param name="name">The actor's name. Compared case-insensitively and trimmed.</param>
    /// <exception cref="InvalidOperationException">Called outside a test.</exception>
    public static Actor Named(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        // An actor's lifetime is a test's lifetime. Outside one there is nowhere to file them that
        // does not outlive the run that created them, so this refuses rather than handing back an
        // actor whose abilities silently leak into the next test.
        var test = PreceptTestContext.Current
            ?? throw new InvalidOperationException(
                $"There is no test running, so there is no cast to take '{name}' from. Actors live " +
                "for the length of one test; a run-level hook that needs a browser should use " +
                "BrowserFactory.NewSessionAsync() instead.");

        var cast = test.Get<ConcurrentDictionary<string, Actor>>(CastKey);

        if (cast is null)
        {
            cast = new ConcurrentDictionary<string, Actor>(StringComparer.OrdinalIgnoreCase);
            test.Set(CastKey, cast);
        }

        var actor = cast.GetOrAdd(name.Trim(), static key => new Actor(key));

        // Bringing an actor on is also what makes them the one a later step means by "the user".
        test.Set(CurrentKey, actor);

        return actor;
    }

    /// <summary>
    /// The actor the test is currently acting as: whoever was last brought on by
    /// <see cref="Named"/>. This is what a step that says "the user" rather than a name is asking
    /// for.
    /// </summary>
    /// <exception cref="InvalidOperationException">No actor has been brought on in this test.</exception>
    /// <remarks>
    /// <para>
    /// A Gherkin scenario normally names the person once and then stops mentioning them —
    /// <c>Given the "ada" user is signed in</c>, then <c>When the user opens the catalogue</c>. The
    /// step that names them puts them here, and the steps after it read them back, so a binding for
    /// "the user" needs no state of its own and no parameter it would have nothing to fill from.
    /// </para>
    /// <para>
    /// It is whoever was named <em>last</em>, which is the same thing the scenario's reader
    /// assumes. Where two actors act at the same moment — <c>Task.WhenAll</c> over two of them —
    /// there is no last one to speak of, so name them in those steps and keep this for the
    /// single-subject scenarios it is for.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// [Given("the {string} user is signed in")]
    /// public Task SignedIn(string who) =>
    ///     Actor.Named(who).WhoCanBrowseTheWeb().AttemptsToAsync(new SignIn(Users.For(who)));
    ///
    /// [When("the user opens the catalogue")]
    /// public Task OpensTheCatalogue() => Actor.Current.AttemptsToAsync(new OpenTheCatalogue());
    /// </code>
    /// </example>
    public static Actor Current => PreceptTestContext.Current?.Get<Actor>(CurrentKey) ?? throw Nobody();

    /// <summary>The actors this test has brought on, in no particular order.</summary>
    public static IReadOnlyCollection<Actor> Cast =>
        PreceptTestContext.Current?.Get<ConcurrentDictionary<string, Actor>>(CastKey) is { } cast
            ? [.. cast.Values]
            : [];

    /// <summary>Grants an ability. Granting one the actor already has replaces it.</summary>
    /// <param name="abilities">What they can now do.</param>
    /// <returns>The same actor, so that granting and using read as one sentence.</returns>
    public Actor WhoCan(params IAbility[] abilities)
    {
        ArgumentNullException.ThrowIfNull(abilities);

        foreach (var ability in abilities)
        {
            ArgumentNullException.ThrowIfNull(ability);
            _abilities[ability.GetType()] = ability;
        }

        return this;
    }

    /// <summary>Whether the actor has been granted an ability of this kind.</summary>
    /// <typeparam name="TAbility">The ability's type, or an interface it implements.</typeparam>
    public bool Can<TAbility>() where TAbility : IAbility => _abilities.Values.OfType<TAbility>().Any();

    /// <summary>
    /// The ability an interaction needs in order to do anything. This is the seam between a task
    /// written as intent and the module that carries it out.
    /// </summary>
    /// <typeparam name="TAbility">The ability's type, or an interface it implements.</typeparam>
    /// <exception cref="InvalidOperationException">The actor was never granted one.</exception>
    public TAbility Using<TAbility>() where TAbility : IAbility =>
        _abilities.Values.OfType<TAbility>().FirstOrDefault()
        ?? throw new InvalidOperationException(Ungranted<TAbility>());

    /// <summary>Performs each of <paramref name="interactions"/> in order, stopping at the first
    /// that throws.</summary>
    /// <param name="interactions">What to do.</param>
    /// <remarks>
    /// Every step is written to the test's log before it runs, indented under the task that
    /// contains it — so a failure's log ends on the line that failed rather than the line before it.
    /// </remarks>
    public async Task AttemptsToAsync(params IInteraction[] interactions)
    {
        ArgumentNullException.ThrowIfNull(interactions);

        foreach (var interaction in interactions)
        {
            ArgumentNullException.ThrowIfNull(interaction);

            PreceptTestContext.Current?.Log(
                $"{new string(' ', _depth * 2)}{Name} {interaction.Description}");

            _depth++;

            try
            {
                await interaction.PerformAsAsync(this).ConfigureAwait(false);
            }
            finally
            {
                _depth--;
            }
        }
    }

    /// <summary>Reads a question's answer once.</summary>
    /// <typeparam name="T">What the answer is.</typeparam>
    /// <param name="question">What to ask.</param>
    /// <remarks>
    /// A question is asserted about through the assertion engine's own entry points, so that a
    /// screenplay assertion reads like every other one — <c>await Assert.That(await
    /// alice.AsksForAsync(TheTotal)).ToBeEqualAsync("£42.00")</c> for an answer that is already
    /// settled, and <c>await Assert.Eventually(() =&gt; alice.AsksForAsync(TheTotal), "the order
    /// total").ToBeEqualAsync("£42.00")</c> for one the application is still working towards.
    /// There is no <c>actor.Sees(question)</c> returning a subject: it would put the assertion on
    /// the end of the value rather than at the front of the sentence.
    /// </remarks>
    public Task<T> AsksForAsync<T>(IQuestion<T> question)
    {
        ArgumentNullException.ThrowIfNull(question);
        return question.AnsweredByAsync(this);
    }

    /// <remarks>
    /// The two cases read differently on purpose: a step that runs outside a test is a run-level
    /// hook, where naming an actor would not have helped either.
    /// </remarks>
    private static InvalidOperationException Nobody() => new(
        "No actor has been brought on in this test, so a step that says 'the user' has nobody to " +
        "be. Name one first — Actor.Named(\"ada\") — in the step that introduces them, in a " +
        "Reqnroll [BeforeScenario] hook, or in a [BeforeTest] hook." +
        (PreceptTestContext.Current is null
            ? " There is no test running here at all, which is usually a run-level hook: those have no cast."
            : string.Empty));

    /// <remarks>
    /// The abilities the actor does have are listed, because the usual cause is a hook that equipped
    /// a different actor — the name in the message and the name in the hook rarely match by
    /// accident.
    /// </remarks>
    private string Ungranted<TAbility>()
    {
        var granted = _abilities.Values.Select(ability => ability.GetType().Name).Order().ToArray();

        return $"'{Name}' cannot {typeof(TAbility).Name}. Grant it first — " +
               $"Actor.Named(\"{Name}\").WhoCan(…) — from a [BeforeTest] hook, a Reqnroll " +
               "[BeforeScenario] hook, or the step that first needs it. " +
               (granted.Length == 0
                   ? "This actor has no abilities at all."
                   : $"This actor can: {string.Join(", ", granted)}.");
    }
}

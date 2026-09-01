using Microsoft.Extensions.DependencyInjection;
using Precept.Screenplay;

namespace Precept.Tests;

/// <summary>
/// Covers the screenplay core: who an actor is, how long they last, what happens when they are
/// asked to do something they have no ability for, and what a performed task leaves in the log.
/// </summary>
/// <remarks>
/// None of this needs a module. An actor's only contact with the outside world is an
/// <see cref="IAbility"/>, so the rules here are asserted against an ability that records what it
/// was asked to do — which is also the shape a module's own screenplay tests take, minus the
/// browser.
/// </remarks>
[TestSuite("Screenplay")]
[TestCategory("unit")]
public class ScreenplayTests
{
    [Test("An actor asked for twice in one test is the same actor")]
    public void ActorsAreCachedForTheTest()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var first = Actor.Named("alice").WhoCan(new Recording());

            Check.True(ReferenceEquals(first, Actor.Named("alice")), "the same name is the same actor");
            Check.True(first.Can<Recording>(), "so a hook can equip them and a step can use them");
            Check.True(ReferenceEquals(first, Actor.Named("Alice")), "however it is capitalised");
            Check.True(ReferenceEquals(first, Actor.Named("  alice  ")), "and whatever a Gherkin table put around it");
        }
    }

    [Test("Two names are two actors, and the test knows who is on")]
    public void ActorsAreSeparate()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var alice = Actor.Named("alice").WhoCan(new Recording());
            var bob = Actor.Named("bob");

            Check.False(ReferenceEquals(alice, bob), "two names are two people");
            Check.False(bob.Can<Recording>(), "an ability is granted to one of them, not to the cast");
            Check.Equal(2, Actor.Cast.Count, "both are on");
        }
    }

    [Test("An actor does not outlive the test that brought them on")]
    public void ActorsDoNotLeakBetweenTests()
    {
        Actor first;

        var (_, scope) = EnterTest("test-1");

        using (scope)
        {
            first = Actor.Named("alice").WhoCan(new Recording());
        }

        // A retry is a new context too, which is the case that matters: an actor carried into the
        // second attempt would still be holding the page the first one failed on.
        var (_, next) = EnterTest("test-2");

        using (next)
        {
            var second = Actor.Named("alice");

            Check.False(ReferenceEquals(first, second), "the next test starts with an empty cast");
            Check.False(second.Can<Recording>(), "and with no abilities carried over");
        }
    }

    [Test("The actor a step means by \"the user\" is whoever was last brought on")]
    public void TheCurrentActorIsWhoeverWasNamedLast()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            // This is what a Gherkin scenario does: it names the person once, in the Given, and
            // every step after it says "the user". Naming is what puts them on.
            var alice = Actor.Named("alice");

            Check.True(ReferenceEquals(alice, Actor.Current), "the one the scenario just introduced");

            var bob = Actor.Named("bob");

            Check.True(ReferenceEquals(bob, Actor.Current), "and a scenario that changes subject changes who that is");
            Check.True(ReferenceEquals(alice, Actor.Named("alice")), "naming them again brings the first one back");
            Check.True(ReferenceEquals(alice, Actor.Current), "without making a second alice to be current");
        }
    }

    [Test("A step that says \"the user\" before anyone is on is told to name one")]
    public void TheCurrentActorHasToHaveBeenNamed()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var error = Check.Throws<InvalidOperationException>(
                () => _ = Actor.Current,
                "a step acting as nobody should not quietly invent somebody");

            Check.Contains("Actor.Named", error.Message, "what to do about it");
            Check.Contains("BeforeScenario", error.Message, "and where a scenario usually does it");
            Check.False(
                error.Message.Contains("no test running", StringComparison.Ordinal),
                "there is a test here — that half of the message is for a run-level hook");
        }

        var outside = Check.Throws<InvalidOperationException>(
            () => _ = Actor.Current,
            "and outside a test there was never a cast to be current in");

        Check.Contains("no test running", outside.Message, "which is a different mistake and says so");
    }

    [Test("The current actor does not outlive the test either")]
    public void TheCurrentActorDoesNotLeakBetweenTests()
    {
        var (_, scope) = EnterTest("test-1");

        using (scope)
        {
            Actor.Named("alice");
        }

        var (_, next) = EnterTest("test-2");

        using (next)
        {
            // The cast is filed on the test context, and so is this — a retry that inherited the
            // previous attempt's subject would act as somebody the scenario had not introduced yet.
            Check.Throws<InvalidOperationException>(
                () => _ = Actor.Current,
                "the next test starts with nobody on");
        }
    }

    [Test("Asking for an actor outside a test says so rather than inventing one")]
    public void ActorsNeedATest()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
        }

        var error = Check.Throws<InvalidOperationException>(
            () => Actor.Named("alice"),
            "an actor filed anywhere else would outlive the run that created them");

        Check.Contains("alice", error.Message, "the name asked for");
        Check.Contains("BrowserFactory.NewSessionAsync", error.Message, "and what a run-level hook should use instead");
    }

    [Test("An ability is found by its own type or by an interface it implements")]
    public void AbilitiesAreFoundByEitherType()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var recording = new Recording();
            var alice = Actor.Named("alice").WhoCan(recording);

            Check.True(ReferenceEquals(recording, alice.Using<Recording>()), "by the concrete type");
            Check.True(ReferenceEquals(recording, alice.Using<IRecord>()), "and by what it implements");
            Check.True(alice.Can<IRecord>(), "which Can agrees with");
        }
    }

    [Test("Granting an ability twice replaces it")]
    public void AbilitiesAreReplaced()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var second = new Recording();
            var alice = Actor.Named("alice").WhoCan(new Recording()).WhoCan(second);

            Check.True(ReferenceEquals(second, alice.Using<Recording>()), "the later grant wins");
        }
    }

    [Test("An ability the actor was never granted names the actor and what they can do")]
    public void UngrantedAbilitiesExplainThemselves()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var bare = Actor.Named("bob");

            var bareError = Check.Throws<InvalidOperationException>(
                () => bare.Using<Recording>(),
                "the usual cause is a hook that equipped somebody else");

            Check.Contains("bob", bareError.Message, "who could not do it");
            Check.Contains("Recording", bareError.Message, "what they could not do");
            Check.Contains("no abilities at all", bareError.Message, "and that this actor was never equipped");

            var equipped = Actor.Named("alice").WhoCan(new Recording());

            var equippedError = Check.Throws<InvalidOperationException>(
                () => equipped.Using<Unavailable>(),
                "an actor with the wrong ability is the other half of the same mistake");

            Check.Contains("Recording", equippedError.Message, "what they can do is listed, so the mismatch is visible");
        }
    }

    [Test("Steps are performed in the order they were given")]
    public async Task StepsRunInOrder()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var recording = new Recording();
            var alice = Actor.Named("alice").WhoCan(recording);

            await alice.AttemptsToAsync(new Step("first"), new Step("second"), new Step("third"));

            Check.Equal("first,second,third", string.Join(',', recording.Steps), "in order");
        }
    }

    [Test("A step that throws stops the ones after it")]
    public async Task AFailingStepStopsTheRest()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var recording = new Recording();
            var alice = Actor.Named("alice").WhoCan(recording);

            await Check.ThrowsAsync<InvalidOperationException>(
                () => alice.AttemptsToAsync(new Step("first"), new Boom(), new Step("third")),
                "a task is a sequence, not a best effort");

            Check.Equal("first", string.Join(',', recording.Steps), "nothing after the failure ran");
        }
    }

    [Test("Every step is logged under the name of whoever performed it")]
    public async Task StepsAreLogged()
    {
        var (context, scope) = EnterTest();

        using (scope)
        {
            var alice = Actor.Named("alice").WhoCan(new Recording());
            var bob = Actor.Named("bob").WhoCan(new Recording());

            await alice.AttemptsToAsync(new Step("first"));
            await bob.AttemptsToAsync(new Step("second"));

            var log = context.Messages.ToArray();

            Check.Equal("alice does first", log[0], "the name is what tells two actors apart in one log");
            Check.Equal("bob does second", log[1], "which is what makes concurrent actors readable");
        }
    }

    [Test("A step is logged before it runs, so a failed run ends on the step that failed")]
    public async Task StepsAreLoggedBeforeTheyRun()
    {
        var (context, scope) = EnterTest();

        using (scope)
        {
            var alice = Actor.Named("alice").WhoCan(new Recording());

            await Check.ThrowsAsync<InvalidOperationException>(
                () => alice.AttemptsToAsync(new Boom()),
                "the step throws");

            Check.Equal(1, context.Messages.Count, "the failing step is in the log");
            Check.Contains("does something impossible", context.Messages.First(), "and it is the last line");
        }
    }

    [Test("A task's own steps are indented under it")]
    public async Task NestedStepsAreIndented()
    {
        var (context, scope) = EnterTest();

        using (scope)
        {
            var alice = Actor.Named("alice").WhoCan(new Recording());

            await alice.AttemptsToAsync(new Composite("signs in", new Step("first"), new Step("second")));

            var log = context.Messages.ToArray();

            Check.Equal("alice signs in", log[0], "the task");
            Check.Equal("  alice does first", log[1], "and what it is made of, underneath it");
            Check.Equal("  alice does second", log[2], "throughout");
        }
    }

    [Test("Indentation is unwound when a nested step throws")]
    public async Task IndentationSurvivesAFailure()
    {
        var (context, scope) = EnterTest();

        using (scope)
        {
            var alice = Actor.Named("alice").WhoCan(new Recording());

            await Check.ThrowsAsync<InvalidOperationException>(
                () => alice.AttemptsToAsync(new Composite("signs in", new Boom())),
                "the nested step throws");

            await alice.AttemptsToAsync(new Step("after"));

            var log = context.Messages.ToArray();

            Check.Equal("alice does after", log[^1], "a later step is back at the left margin");
        }
    }

    [Test("A question is answered by the actor asking it")]
    public async Task QuestionsAreAnswered()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var recording = new Recording();
            var alice = Actor.Named("alice").WhoCan(recording);

            Check.Equal("£42.00", await alice.AsksForAsync(new TheTotal()), "the answer");
            Check.Equal("asked", string.Join(',', recording.Steps), "read through the actor's own ability");
        }
    }

    /// <summary>Enters an ambient test context, the way the runner does around every attempt.</summary>
    private static (PreceptTestContext Context, IDisposable Scope) EnterTest(string testId = "test-1")
    {
        var context = new PreceptTestContext(
            testId,
            "A test",
            "Precept.Tests.ScreenplayTests",
            "Scenario",
            [],
            new ServiceCollection().BuildServiceProvider(),
            CancellationToken.None);

        return (context, PreceptTestContext.Enter(context));
    }

    private interface IRecord : IAbility
    {
        List<string> Steps { get; }
    }

    private sealed class Recording : IRecord
    {
        public List<string> Steps { get; } = [];
    }

    private sealed class Unavailable : IAbility;

    private sealed class Step(string what) : IInteraction
    {
        public string Description => $"does {what}";

        public Task PerformAsAsync(Actor actor)
        {
            actor.Using<IRecord>().Steps.Add(what);
            return Task.CompletedTask;
        }
    }

    private sealed class Composite(string what, params IInteraction[] steps) : IInteraction
    {
        public string Description => what;

        public Task PerformAsAsync(Actor actor) => actor.AttemptsToAsync(steps);
    }

    private sealed class Boom : IInteraction
    {
        public string Description => "does something impossible";

        public Task PerformAsAsync(Actor actor) => throw new InvalidOperationException("no");
    }

    private sealed class TheTotal : IQuestion<string>
    {
        public string Description => "the order total";

        public Task<string> AnsweredByAsync(Actor actor)
        {
            actor.Using<IRecord>().Steps.Add("asked");
            return Task.FromResult("£42.00");
        }
    }
}

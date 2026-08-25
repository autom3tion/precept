using Microsoft.Extensions.DependencyInjection;
using Precept.Web;
using Precept.Web.Screenplay;

namespace Precept.Tests;

/// <summary>
/// Covers the browser ability and the interactions built on it: which session an actor drives, what
/// each step says it is doing, and what happens when an actor is asked about a page they have not
/// opened.
/// </summary>
/// <remarks>
/// None of this launches a browser. An interaction's description and a target's name are properties
/// of an immutable object, and the session an actor drives is decided before anything is opened —
/// which is the half of the module that can be asserted on an agent with no Playwright install, and
/// the half a failure message is made of.
/// </remarks>
[TestSuite("Screenplay: web")]
[TestCategory("unit")]
public class ScreenplayWebTests
{
    private static readonly Target Email = Target.The("the email box", "#email");

    private static readonly Target Submit = Target.The("the sign-in button", "#submit");

    [Test("An actor drives the browser session named after them")]
    public void ActorsDriveTheirOwnSession()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var alice = Actor.Named("alice");

            // This is the whole of what makes two actors two signed-in users: the sessions already
            // isolate cookies and storage by name, so the cast needs no mechanism of its own.
            Check.Equal("alice", BrowseTheWeb.InTheirOwnSession().SessionName(alice), "their own name");
            Check.Equal("admin", BrowseTheWeb.In("admin").SessionName(alice), "unless one was named for them");
            Check.Equal(string.Empty, BrowseTheWeb.In("").SessionName(alice), "and empty is the test's default session");
        }
    }

    [Test("Browsing the web is an ability an actor is granted")]
    public void ActorsAreEquippedToBrowse()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var bare = Actor.Named("bob");
            var alice = Actor.Named("alice").WhoCanBrowseTheWeb();

            Check.True(alice.Can<BrowseTheWeb>(), "equipped");
            Check.False(bare.Can<BrowseTheWeb>(), "and not granted to the cast at large");
        }
    }

    [Test("An actor with no page open is told how to open one")]
    public void SeeingNeedsAnOpenPage()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var alice = Actor.Named("alice").WhoCanBrowseTheWeb();

            Check.True(alice.Using<BrowseTheWeb>().OpenPage(alice) is null, "nothing has been opened");

            var error = Check.Throws<InvalidOperationException>(
                () => alice.Sees(Email),
                "an assertion about a page nobody opened should not read as an element that is missing");

            Check.Contains("alice", error.Message, "who was looking");
            Check.Contains("Navigate.To", error.Message, "and the step that would have opened it");
        }
    }

    [Test("An interaction says what it is doing, in the actor's voice")]
    public void InteractionsDescribeThemselves()
    {
        Check.Equal("opens /login", Navigate.To("/login").Description, "navigation");
        Check.Equal("clicks the sign-in button", Click.On(Submit).Description, "a click");
        Check.Equal("reloads the page", Reload.ThePage.Description, "a reload");

        Check.Equal(
            "enters 'ada@example.com' into the email box",
            Enter.The("ada@example.com").Into(Email).Description,
            "typing, named by the target rather than by its selector");
    }

    [Test("A secret is masked in the log but typed unchanged")]
    public void SecretsAreMaskedInTheLog()
    {
        // A test's log is published as standard output and forwarded to every reporter, so a
        // password typed with Enter.The would be in the TRX file and in ReportPortal.
        var secret = Enter.TheSecret("hunter2").Into(Email);

        Check.False(secret.Description.Contains("hunter2", StringComparison.Ordinal), "the value is not in the log line");
        Check.Contains("••••••", secret.Description, "something stands in for it");
        Check.Contains("the email box", secret.Description, "and the line still says where it went");
    }

    [Test("A question says what is being asked")]
    public void QuestionsDescribeThemselves()
    {
        Check.Equal("text of the email box", Text.Of(Email).Description, "text");
        Check.Equal("value of the email box", Value.Of(Email).Description, "and the value of an input");
    }

    [Test("A parameterless interaction is a single shared instance")]
    public void ParameterlessInteractionsAreSingletons()
    {
        Check.True(ReferenceEquals(Reload.ThePage, Reload.ThePage), "there is nothing to tell two of them apart");
    }

    [Test("An interaction holds no page, so one can be built once and shared")]
    public void InteractionsAreReusable()
    {
        // The practical form of the same property: a suite hoists a step into a static field and
        // every actor, test and retry attempt performs it against their own page.
        var click = Click.On(Submit);

        Check.Equal(click.Description, Click.On(Submit).Description, "two of them are interchangeable");
        Check.Equal("the sign-in button", Submit.Name, "and the target names the element, not the selector");
    }

    private static (PreceptTestContext Context, IDisposable Scope) EnterTest()
    {
        var context = new PreceptTestContext(
            "test-1",
            "A test",
            "Precept.Tests.ScreenplayWebTests",
            "Scenario",
            [],
            new ServiceCollection().BuildServiceProvider(),
            CancellationToken.None);

        return (context, PreceptTestContext.Enter(context));
    }
}

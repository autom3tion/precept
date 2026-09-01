using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Precept.Screenplay;
using Precept.Screenplay.Web;
using Precept.Web;
using WebCheck = Precept.Screenplay.Web.Check;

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

    private static readonly Target Terms = Target.The("the terms box", "#terms");

    private static readonly Target Colour = Target.The("the colour list", "#colour");

    private static readonly Target Avatar = Target.The("the avatar box", "#avatar");

    private static readonly Target Items = Target.The("the menu items", "nav li");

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
        Check.Equal("goes back", Navigate.Back.Description, "and through the history");
        Check.Equal("goes forward", Navigate.Forward.Description, "in both directions");
        Check.Equal("clicks the sign-in button", Click.On(Submit).Description, "a click");
        Check.Equal("double-clicks the sign-in button", DoubleClick.On(Submit).Description, "and a double click");
        Check.Equal("hovers over the sign-in button", Hover.Over(Submit).Description, "a hover");
        Check.Equal("reloads the page", Reload.ThePage.Description, "a reload");
        Check.Equal("clears the email box", Clear.The(Email).Description, "emptying an input");
        Check.Equal("scrolls to the sign-in button", Scroll.To(Submit).Description, "a scroll");
        Check.Equal("presses Enter", Press.The("Enter").Description, "a key press with no target");
        Check.Equal("presses Enter on the email box", Press.The("Enter").On(Email).Description, "and one with");
        Check.Equal("takes a screenshot", TakeScreenshot.OfThePage.Description, "a screenshot");
        Check.Equal(
            "takes a screenshot of the sign-in button",
            TakeScreenshot.Of(Submit).Description,
            "and one of a single element");

        Check.Equal(
            "enters 'ada@example.com' into the email box",
            Enter.The("ada@example.com").Into(Email).Description,
            "typing, named by the target rather than by its selector");

        Check.Equal(
            "types 'ada' into the email box, key by key",
            Enter.The("ada").KeyByKeyInto(Email).Description,
            "and typing that arrives one key at a time says so, because it is the slow one");
    }

    [Test("A form interaction names what it is choosing, not the markup behind it")]
    public void FormInteractionsDescribeThemselves()
    {
        Check.Equal("checks the terms box", WebCheck.The(Terms).Description, "ticking");
        Check.Equal("unchecks the terms box", Uncheck.The(Terms).Description, "and unticking");

        Check.Equal(
            "selects Blue in the colour list",
            Select.TheOption("Blue").In(Colour).Description,
            "an option by its label");

        Check.Equal(
            "selects gb in the colour list",
            Select.TheValue("gb").In(Colour).Description,
            "one by its value, which is what the markup says");

        Check.Equal(
            "selects Red, Blue in the colour list",
            Select.TheOptions("Red", "Blue").In(Colour).Description,
            "and several at once");

        Check.Equal(
            "selects option 2 in the colour list",
            Select.The(new SelectOptionValue { Index = 2 }).In(Colour).Description,
            "Playwright's own descriptor still reads as something, even with nothing to name it by");
    }

    [Test("An upload is logged by file name, not by path")]
    public void UploadsDescribeThemselves()
    {
        // The path is the agent's temp directory half the time, and a log line the width of a
        // terminal is worth more than a path nobody reads.
        Check.Equal(
            "uploads passport.png to the avatar box",
            Upload.The(Path.Combine("fixtures", "images", "passport.png")).To(Avatar).Description,
            "one file");

        Check.Equal(
            "uploads a.png, b.png to the avatar box",
            Upload.These("a.png", "b.png").To(Avatar).Description,
            "several");

        Check.Equal(
            "removes the files from the avatar box",
            Upload.Nothing.To(Avatar).Description,
            "and none, which is how an input that has some is emptied");
    }

    [Test("A wait says which state it is waiting for")]
    public void WaitsDescribeTheirState()
    {
        Check.Equal("waits for the sign-in button to be visible", Wait.For(Submit).Description, "visible by default");

        Check.Equal(
            "waits for the sign-in button to be hidden",
            Wait.For(Submit).ToBe(WaitForSelectorState.Hidden).Description,
            "or whatever was asked for");

        Check.Equal(
            "waits for the URL to match **/orders/*",
            Wait.ForTheUrl("**/orders/*").Description,
            "the address bar");

        Check.Equal(
            "waits for the page to reach networkidle",
            Wait.ForTheLoadState(LoadState.NetworkIdle).Description,
            "and the page as a whole");
    }

    [Test("Playwright's own options are taken as they are, and taking them makes a new interaction")]
    public void OptionsAreCarriedWithoutBeingRestated()
    {
        // The point of .With: the module names one interaction per Playwright method and lets
        // Playwright keep its own vocabulary for the knobs, so a right-click needs nothing new.
        var click = Click.On(Submit);
        var right = click.With(new LocatorClickOptions { Button = MouseButton.Right });

        Check.False(ReferenceEquals(click, right), "an interaction is immutable, so .With hands back another one");
        Check.Equal(click.Description, right.Description, "and the log line still names the element, not the options");

        var slowly = Enter.The("ada").KeyByKeyInto(Email).With(new LocatorPressSequentiallyOptions { Delay = 50 });

        Check.Equal("types 'ada' into the email box, key by key", slowly.Description, "the same holds key by key");
    }

    [Test("A state set in Playwright's options wins over the one the wait was built with")]
    public void OptionsWinOverTheWaitsOwnState()
    {
        // Both say the same thing, so one of them has to be the answer. The options are the more
        // specific of the two, and they are also what is handed to Playwright.
        var wait = Wait.For(Submit)
            .ToBe(WaitForSelectorState.Hidden)
            .With(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });

        Check.Equal("waits for the sign-in button to be detached", wait.Description, "and the log says which won");
    }

    [Test("The escape hatch is an interaction like any other, and has to say what it does")]
    public void AnythingElseIsStillDescribed()
    {
        var scroll = Do.OnThePage("scrolls to the footer", page => page.Mouse.WheelAsync(0, 2000));
        var nudge = Do.On(Submit, "nudges the sign-in button", element => element.HoverAsync());

        Check.Equal("scrolls to the footer", scroll.Description, "a page-level step");
        Check.Equal("nudges the sign-in button", nudge.Description, "and an element-level one");

        // Without this the log has a hole in it exactly where the unusual step is, which is the one
        // a reader most needs named.
        Check.Throws<ArgumentException>(
            () => Do.OnThePage(" ", _ => Task.CompletedTask),
            "a step with nothing to say about itself is not a step");

        Check.Throws<ArgumentException>(
            () => Ask.OnThePage(string.Empty, page => page.TitleAsync()),
            "and neither is a question");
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
        Check.Equal("the texts of the menu items", Texts.Of(Items).Description, "many elements at once");
        Check.Equal("how many the menu items there are", Count.Of(Items).Description, "how many there are");
        Check.Equal("whether the email box is visible", Visibility.Of(Email).Description, "whether one is visible");
        Check.Equal("the href of the email box", HtmlAttribute.Called("href").Of(Email).Description, "an attribute");
        Check.Equal("the page's URL", Url.OfThePage.Description, "where the actor is");
        Check.Equal("the page's title", Title.OfThePage.Description, "and what the page calls itself");

        Check.Equal(
            "the total's colour",
            Ask.About(Email, "the total's colour", element => element.GetAttributeAsync("style")).Description,
            "a question of the suite's own is described by whoever asks it");
    }

    [Test("A parameterless interaction is a single shared instance")]
    public void ParameterlessInteractionsAreSingletons()
    {
        Check.True(ReferenceEquals(Reload.ThePage, Reload.ThePage), "there is nothing to tell two of them apart");
        Check.True(ReferenceEquals(Navigate.Back, Navigate.Back), "the same for a step through the history");
        Check.True(ReferenceEquals(Url.OfThePage, Url.OfThePage), "and for a question that takes no target");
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

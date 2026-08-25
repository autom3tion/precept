using Precept.Web.Screenplay;

namespace Precept.Sample.Tests.Screenplay;

/// <summary>
/// The sign-in page as targets — the screenplay counterpart of <see cref="Pages.SignInPage"/>.
/// </summary>
/// <remarks>
/// A target holds a recipe for finding an element, not an element, so these are resolved against
/// whichever actor is looking and are safe to share across tests, actors and retry attempts. That is
/// why they are static: unlike a page object there is nothing here to register or to scope.
/// </remarks>
public static class SignInScreen
{
    public static readonly Target Heading = Target.The("the heading", "#heading");

    public static readonly Target Username = Target.The("the username box", "#username");

    public static readonly Target Password = Target.The("the password box", "#password");

    public static readonly Target Submit = Target.The("the sign-in button", "#submit");

    public static readonly Target Role = Target.The("the role list", "#role");

    public static readonly Target Remember = Target.The("the remember-me box", "#remember");

    public static readonly Target Result = Target.The("the result", "#result");

    public static readonly Target Preferences = Target.The("the preferences", "#preferences");
}

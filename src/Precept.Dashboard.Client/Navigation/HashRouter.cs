using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Precept.Dashboard.Client.Browser;

namespace Precept.Dashboard.Client.Navigation;

/// <summary>
/// Follows the address's hash and says when it names a different view. Links in the page are plain
/// <c>href="#/projects"</c> anchors; this is what turns them into a <see cref="Route"/>.
/// </summary>
/// <remarks>
/// Blazor's <see cref="NavigationManager"/> reports a hash change as a location change whether a link,
/// Back or <see cref="Go"/> made it, so there is one source to follow. Changing the hash goes through
/// the browser, because <c>NavigateTo</c> does not act on a change to the hash alone.
/// </remarks>
internal sealed class HashRouter(NavigationManager navigation, BrowserPage browser)
{
    public event Action? Changed;

    public Route Current { get; private set; } = Route.LiveList;

    public void Start()
    {
        navigation.LocationChanged += OnLocationChanged;
        Current = Route.Parse(new Uri(navigation.Uri).Fragment);

        // An old Grid link: rewritten in place, so Back does not return to an address that only redirects.
        if (new Uri(navigation.Uri).Fragment == "#" + Route.LegacyGrid)
        {
            Replace(Current);
        }
    }

    public void Go(Route route) => browser.GoToHash(route.ToFragment());

    /// <summary>Changes the address without a history entry, and without a <see cref="Changed"/>: the page is already there.</summary>
    public void Replace(Route route) => browser.ReplaceHash(route.ToFragment());

    private void OnLocationChanged(object? sender, LocationChangedEventArgs e)
    {
        var route = Route.Parse(new Uri(e.Location).Fragment);
        if (route == Current)
        {
            return;
        }

        Current = route;
        Changed?.Invoke();
    }
}

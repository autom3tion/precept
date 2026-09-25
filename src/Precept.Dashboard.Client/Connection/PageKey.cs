using Microsoft.AspNetCore.Components;
using Precept.Dashboard.Client.Browser;

namespace Precept.Dashboard.Client.Connection;

/// <summary>
/// The key <c>precept-dashboard</c> put in the link it opened. Taken out of the address at once, so it
/// is not left on screen or in history, and kept in localStorage.
/// </summary>
/// <remarks>
/// Never a cookie: cookies ignore the port, so one would be sent to every other service on 127.0.0.1.
/// localStorage is scoped to the origin, port included.
/// </remarks>
internal sealed class PageKey(NavigationManager navigation, BrowserPage browser, IPageStorage storage)
{
    /// <summary>The name the dashboard's page has always used, so a key stored by an earlier version still opens it.</summary>
    public const string StorageName = "precept-dashboard-key";

    private const string QueryName = "key";

    /// <summary>A key arrived from another tab while this one had none it could use.</summary>
    public event Action? Arrived;

    public string? Current { get; private set; }

    /// <summary>Reads the key from the address if it is there, else from storage.</summary>
    public void Take()
    {
        browser.Stored += OnStored;

        var uri = new Uri(navigation.Uri);
        var (fromAddress, rest) = SplitKey(uri.Query);
        if (fromAddress is not null)
        {
            var clean = uri.GetLeftPart(UriPartial.Path) + rest + uri.Fragment;
            navigation.NavigateTo(clean, replace: true);
            if (fromAddress.Length > 0)
            {
                // Without storage (a private window that refuses it) the key still works for this tab.
                storage.Write(StorageName, fromAddress);
                Current = fromAddress;
                return;
            }
        }

        Current = storage.Read(StorageName);
    }

    /// <summary>What storage holds now: another tab may have stored a newer key since this one read it.</summary>
    public string? Stored() => storage.Read(StorageName);

    public void Use(string key) => Current = key;

    /// <summary>Forgets the key the dashboard refused, unless another tab has already replaced it.</summary>
    public void ForgetRefused()
    {
        if (storage.Read(StorageName) == Current)
        {
            storage.Remove(StorageName);
        }

        Current = null;
    }

    private void OnStored(string name, string value)
    {
        if (name != StorageName || Current is not null)
        {
            return;
        }

        Current = value;
        Arrived?.Invoke();
    }

    // The query without "key", and the key's value: null when there was no key, empty when it was blank.
    private static (string? Key, string Remaining) SplitKey(string query)
    {
        string? key = null;
        var kept = new List<string>();
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = part.Split('=', 2)[0];
            if (Uri.UnescapeDataString(name) == QueryName)
            {
                key = part.Length > name.Length ? Uri.UnescapeDataString(part[(name.Length + 1)..]) : "";
            }
            else
            {
                kept.Add(part);
            }
        }

        return (key, kept.Count > 0 ? "?" + string.Join('&', kept) : "");
    }
}

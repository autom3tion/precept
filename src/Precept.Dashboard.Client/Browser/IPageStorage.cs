namespace Precept.Dashboard.Client.Browser;

/// <summary>
/// The browser's localStorage, as the page's classes see it: an interface, so the ones that remember
/// something can be tested with a dictionary instead of a browser.
/// </summary>
internal interface IPageStorage
{
    /// <summary>Null when nothing is stored, or when the browser refuses storage (a private window).</summary>
    string? Read(string name);

    /// <summary>Does nothing when the browser refuses storage: the page still works for this tab.</summary>
    void Write(string name, string value);

    void Remove(string name);
}

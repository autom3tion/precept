using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Precept.Dashboard.Client.Browser;

/// <summary>
/// The page's one door to browser APIs .NET cannot reach: storage, visibility, the theme, frames and
/// following a log. Everything behind it is <c>wwwroot/js/page.js</c>.
/// </summary>
/// <remarks>
/// In WebAssembly the calls are synchronous (<see cref="IJSInProcessObjectReference"/>): .NET and the
/// page share one thread, so nothing is gained by awaiting a call that returns at once.
/// </remarks>
internal sealed class BrowserPage(IJSRuntime js) : IPageStorage, IAsyncDisposable
{
    private IJSInProcessObjectReference? _module;
    private DotNetObjectReference<BrowserPage>? _self;

    /// <summary>The tab was hidden (false) or shown again (true).</summary>
    public event Action<bool>? VisibilityChanged;

    /// <summary>Another tab stored a value: its name and the value.</summary>
    public event Action<string, string>? Stored;

    /// <summary>The OS switched between light and dark while the page was open.</summary>
    public event Action? ThemeChanged;

    private IJSInProcessObjectReference Module =>
        _module ?? throw new InvalidOperationException("BrowserPage.InitializeAsync has not run yet.");

    public async Task InitializeAsync()
    {
        _module = await js.InvokeAsync<IJSInProcessObjectReference>("import", "./js/page.js");
        _self = DotNetObjectReference.Create(this);
        _module.InvokeVoid("listen", _self);
    }

    public bool IsVisible => Module.Invoke<bool>("isVisible");

    public string? Read(string name) => Module.Invoke<string?>("storageGet", name);

    public void Write(string name, string value) => Module.InvokeVoid("storageSet", name, value);

    public void Remove(string name) => Module.InvokeVoid("storageRemove", name);

    public void ToggleTheme() => Module.InvokeVoid("toggleTheme");

    public bool IsDark => Module.Invoke<bool>("isDark");

    public void GoToHash(string fragment) => Module.InvokeVoid("goToHash", fragment);

    public void ReplaceHash(string fragment) => Module.InvokeVoid("replaceHash", fragment);

    /// <summary>False when the browser refused: the caller says so, rather than claiming it copied.</summary>
    public ValueTask<bool> CopyAsync(string text) => Module.InvokeAsync<bool>("copyText", text);

    /// <summary>
    /// Marks the page offline or online. The class goes on <c>body</c>, outside the part of the page
    /// Blazor draws, and app.css disables every command button under it.
    /// </summary>
    public void SetOffline(bool offline) => Module.InvokeVoid("setOffline", offline);

    /// <summary>Shows a JPEG on every <c>img[data-frame=key]</c>, now and when one is added later.</summary>
    public void ShowFrame(string key, byte[] jpeg) => Module.InvokeVoid("showFrame", key, jpeg);

    public void ForgetFrame(string key) => Module.InvokeVoid("forgetFrame", key);

    public bool HasFrame(string key) => Module.Invoke<bool>("hasFrame", key);

    public void Follow(ElementReference log) => Module.InvokeVoid("follow", log);

    public ValueTask<FetchedUrl> FetchArtifactUrlAsync(string key, string run, string path) =>
        Module.InvokeAsync<FetchedUrl>("fetchArtifactUrl", key, run, path);

    public ValueTask<FetchedText> FetchArtifactTextAsync(string key, string run, string path, int limit) =>
        Module.InvokeAsync<FetchedText>("fetchArtifactText", key, run, path, limit);

    public void RevokeUrl(string url) => Module.InvokeVoid("revokeUrl", url);

    /// <summary>Opens an empty tab now, inside the click; 0 when the browser blocked it.</summary>
    public int OpenPendingTab() => Module.Invoke<int>("openPendingTab");

    public void SendPendingTab(int tab, string url) => Module.InvokeVoid("sendPendingTab", tab, url);

    public void ClosePendingTab(int tab) => Module.InvokeVoid("closePendingTab", tab);

    /// <summary>Takes focus into a dialog and keeps Tab inside it; Esc calls the dialog's <c>Close</c>.</summary>
    public void OpenDialog<T>(ElementReference box, DotNetObjectReference<T> dialog)
        where T : class => Module.InvokeVoid("openDialog", box, dialog);

    /// <summary>Hands focus back to whatever opened the dialog.</summary>
    public void CloseDialog(ElementReference box) => Module.InvokeVoid("closeDialog", box);

    /// <summary>Puts focus on a tile's button, for when the dialog that opened from it closes.</summary>
    public void FocusTile(string id) => Module.InvokeVoid("focusTile", id);

    /// <summary>The input "/" moves the cursor to.</summary>
    public void SetSearch(ElementReference input) => Module.InvokeVoid("setSearch", input);

    /// <summary>Starts reporting which Grid tiles are near the screen; dispose the result to stop.</summary>
    public ScriptHandle ObserveTiles<T>(ElementReference root, DotNetObjectReference<T> grid)
        where T : class => new(Module.Invoke<IJSInProcessObjectReference>("observeTiles", root, grid));

    /// <summary>Carries an element's animation on from <paramref name="elapsed"/> in, for one drawn part-way through it.</summary>
    public void StartAnimationAt(ElementReference element, TimeSpan elapsed) => Module.InvokeVoid("startAnimationAt", element, elapsed.TotalMilliseconds);

    /// <summary>Makes a handle resize the project page's suite list; the owner's <c>Resized</c> hears the new width.</summary>
    public void ResizeSide<T>(ElementReference handle, int width, DotNetObjectReference<T> owner)
        where T : class => Module.InvokeVoid("resizeSide", handle, width, owner);

    /// <summary>Makes a handle resize the project page's detail panel; the owner's <c>Resized</c> hears the new width.</summary>
    public void ResizePanel<T>(ElementReference handle, int width, DotNetObjectReference<T> owner)
        where T : class => Module.InvokeVoid("resizePanel", handle, width, owner);

    public void TestRows<T>(ElementReference list, DotNetObjectReference<T> owner)
        where T : class => Module.InvokeVoid("testRows", list, owner);

    public void ShowSection(ElementReference container, string key) => Module.InvokeVoid("showSection", container, key);

    public void OpenAtEnd(ElementReference details, ElementReference log) => Module.InvokeVoid("openAtEnd", details, log);

    public void ShowElement(ElementReference element) => Module.InvokeVoid("showElement", element);

    public void OpenDetails(ElementReference details, ElementReference log) => Module.InvokeVoid("openDetails", details, log);

    /// <summary>Calls the owner's <c>Escaped</c> on Esc, outside dialogs and fields; dispose the result to stop.</summary>
    public ScriptHandle OnEscape<T>(DotNetObjectReference<T> owner)
        where T : class => new(Module.Invoke<IJSInProcessObjectReference>("onEscape", owner));

    public void Combobox<T>(ElementReference input, DotNetObjectReference<T> owner)
        where T : class => Module.InvokeVoid("combobox", input, owner);

    [JSInvokable]
    public void OnVisibilityChanged(bool visible) => VisibilityChanged?.Invoke(visible);

    [JSInvokable]
    public void OnStored(string name, string value) => Stored?.Invoke(name, value);

    [JSInvokable]
    public void OnThemeChanged() => ThemeChanged?.Invoke();

    public async ValueTask DisposeAsync()
    {
        _self?.Dispose();
        if (_module is not null)
        {
            await _module.DisposeAsync();
        }
    }
}

/// <summary>Something the page script started and keeps running, such as an observer or a listener; disposing it stops it.</summary>
public sealed class ScriptHandle(IJSInProcessObjectReference observer) : IDisposable
{
    public void Dispose()
    {
        observer.InvokeVoid("stop");
        observer.Dispose();
    }
}

/// <summary>A file fetched into a <c>blob:</c> URL. <see cref="Status"/> is 0 when the dashboard could not be reached.</summary>
public sealed record FetchedUrl(int Status, string? Url);

/// <summary>The start of a text file, and how long the whole file is.</summary>
public sealed record FetchedText(int Status, string? Text, long Size);

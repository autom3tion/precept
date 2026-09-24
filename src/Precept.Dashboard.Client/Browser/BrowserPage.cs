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

    [JSInvokable]
    public void OnVisibilityChanged(bool visible) => VisibilityChanged?.Invoke(visible);

    [JSInvokable]
    public void OnStored(string name, string value) => Stored?.Invoke(name, value);

    public async ValueTask DisposeAsync()
    {
        _self?.Dispose();
        if (_module is not null)
        {
            await _module.DisposeAsync();
        }
    }
}

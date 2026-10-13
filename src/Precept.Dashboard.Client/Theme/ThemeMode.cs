using Precept.Dashboard.Client.Browser;
using Precept.Dashboard.Client.State;

namespace Precept.Dashboard.Client.Theme;

/// <summary>
/// Whether the page is showing dark. The browser decides — the stored choice, else the OS — and the
/// stylesheet reads that from <c>data-theme</c>. MudBlazor's theme cannot read a stylesheet, so this
/// tells it the same answer.
/// </summary>
internal sealed class ThemeMode(BrowserPage browser, RenderSchedule schedule)
{
    public bool IsDark { get; private set; }

    public void Start()
    {
        IsDark = browser.IsDark;
        browser.ThemeChanged += Read;
    }

    public void Toggle()
    {
        browser.ToggleTheme();
        Read();
    }

    private void Read()
    {
        IsDark = browser.IsDark;
        schedule.Request();
    }
}

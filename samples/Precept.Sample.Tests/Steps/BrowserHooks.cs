using Precept.Web;
using Reqnroll;

namespace Precept.Sample.Tests.Steps;

/// <summary>
/// Starts the browser for the scenarios that need one. Precept never opens a session by itself, so
/// this hook is what decides who pays for a browser — here, whatever carries <c>@web</c>. Everything
/// else in the suite runs without Playwright ever launching.
/// </summary>
[Binding]
public class BrowserHooks
{
    [BeforeScenario("@web")]
    public Task StartBrowser() => Browser.StartAsync();
}

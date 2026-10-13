# Dashboard on MudBlazor, plan 1: foundation and shell — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Put MudBlazor under the dashboard's page: the package, the relaxed style policy, the theme, a responsive shell (app bar, bottom navigation, settings menu) and animated transitions between views, with every existing view still working inside it.

**Architecture:** MudBlazor is added to `Precept.Dashboard.Client` only and served from the embedded client like every other asset. One `DashboardTheme` mirrors the colour tokens `app.css` already has, so the new shell and the old views look like one page while the views are moved in later plans. `App.razor` becomes a `MudLayout` whose routed view sits inside a `ViewTransition`; the direction of a transition is a plain function of the old and new `Route`.

**Tech Stack:** .NET 10, Blazor WebAssembly, MudBlazor 9.11.0, Precept's own test framework (`[TestSuite]`/`[Test]`, the `Check` helper).

**Spec:** `docs/superpowers/specs/2026-10-13-dashboard-mudblazor-design.md` (sections 4.1–4.5 and step 1 of section 13).

## Where this plan sits

The spec's section 13 has six steps. Each is a plan of its own, written when the one before it has landed, because each builds on components the previous one actually produced:

| Plan | Spec step | Delivers |
|---|---|---|
| **1. This document** | 1 | Package, policy, theme, shell, transitions. |
| 2 | 2 | Shared pieces (`StatusStyle`, `StatusIcon`, `StatusFilter`, `EnvironmentColor`, `EnvironmentChip`, `RunButton`, `OutcomeBar`, `EmptyState`), toasts on `MudSnackbar`, the Projects list. |
| 3 | 3 | The test explorer. |
| 4 | 4 | The folder browser, server and page. |
| 5 | 5 | Runs, history, grid, artifacts. |
| 6 | 6 | Delete the old CSS, primitives and script. Documentation. |

Two things the spec lists under "theme" are deliberately in plan 2, not here: `StatusStyle` and `EnvironmentColor`. Nothing in the shell uses them, and their shape should be decided next to the components that do.

Notes for the later plans, found while writing this one:

- **Offline buttons.** `page.js` blocks clicks on `.btn:not(.keep-online)` while the dashboard is unreachable. A Mud button has no `.btn` class, so plan 2's `RunButton` must opt in to that rule. Every button this plan adds works offline, so nothing is needed here.
- **Opening a run** is selection state (`LiveSelection`), not a `Route`, so `ViewTransition` cannot see it. Plan 5 reuses this plan's `.view` CSS classes for it.

## Global Constraints

- MudBlazor version: `9.11.0`, in `Directory.Packages.props` only. Never a version in a `.csproj`.
- The policy string is exactly: `default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; img-src 'self' blob: data:; media-src 'self' blob:; connect-src 'self' ws://127.0.0.1:* ws://localhost:*; frame-ancestors 'none'`.
- Nothing is loaded from a CDN. No font is downloaded or bundled; the font is the system stack in `app.css`'s `--font`.
- No `MarkupString`, `innerHTML` or the like in the page's sources. `DashboardClientSecurityTests` must pass unchanged.
- No inline `style=` and no Mud `Style=` parameter in our own `.razor` files. Layout comes from Mud components, Mud utility classes and `app.css`.
- The state classes keep their APIs. `HashRouter` and `Route` are not changed.
- Breakpoint for the bottom navigation: below 600px (Mud's `sm`).
- Transition: 150 ms, off under `prefers-reduced-motion`.
- Tests use the `Check` helper in `tests/Precept.Tests/Assert.cs`, never Precept's own assertions.
- Comments explain why, not what. Match the surrounding files.
- MudBlazor component and parameter names below are written for 9.11.0. `TreatWarningsAsErrors` is on, so a name that differs in that version fails the build; use the name the compiler or the package's XML documentation gives, and change nothing else.

## Review Focus

1. **A dark-mode reader opens the page.** No light flash before .NET loads, and the Mud shell and the old views agree on light or dark in all three cases: a stored choice, no stored choice with a dark OS, and the OS preference changing while the page is open. Pinned by Task 2's by-hand check; `theme.js` is not touched.
2. **An old overlay under the new app bar.** The old dialogs and the narrow-screen detail sheet are `position: fixed` with `z-index` 40–45. A Mud app bar with its default `z-index` would paint over the top of them. Pinned by the `.app-bar { z-index: auto; }` rule and Task 2's by-hand check at 375px.
3. **Mud's stylesheet restyling the old views.** `app.css` has element selectors (`input, select`, `button`, `a`, `body`). It must be linked after MudBlazor's stylesheet so it keeps winning. Pinned by the link order in Task 1 and the by-hand check of both tabs in Task 2.
4. **A locked or reconnecting page.** Locked shows no tabs, no settings menu and no bottom navigation; the theme toggle still works. Reconnecting shows the banner and the tabs still navigate. Pinned by Task 2's by-hand check.
5. **Back, and fast tab switching.** Back from a project page plays the outward transition, and two route changes inside 150 ms still animate the second one and leave no transform behind. Pinned by Task 3's tests for the direction and its by-hand check.

---

### Task 1: MudBlazor, served under the relaxed policy

**Files:**
- Modify: `Directory.Packages.props`
- Modify: `src/Precept.Dashboard.Client/Precept.Dashboard.Client.csproj`
- Modify: `src/Precept.Dashboard.Client/_Imports.razor`
- Modify: `src/Precept.Dashboard.Client/Program.cs`
- Modify: `src/Precept.Dashboard.Client/wwwroot/index.html`
- Modify: `src/Precept.Dashboard/StaticAssets.cs:17-23`
- Modify: `.claude/CLAUDE.md` (the paragraph that starts "**The dashboard runs projects, so its page needs a key.**")
- Test: `tests/Precept.Tests/DashboardPageKeyTests.cs`
- Test: `tests/Precept.Tests/DashboardClientSecurityTests.cs`

**Interfaces:**
- Consumes: nothing.
- Produces: MudBlazor components usable in every `.razor` file of the client (`@using MudBlazor` in `_Imports.razor`, `AddMudServices()` registered). The page loads `_content/MudBlazor/MudBlazor.min.css` and `_content/MudBlazor/MudBlazor.min.js`.

- [ ] **Step 1: Record the size before the change**

```bash
dotnet build src/Precept.Dashboard/Precept.Dashboard.csproj -c Release -v q -nologo
ls -l src/Precept.Dashboard/bin/Release/net10.0/Precept.Dashboard.dll
```

The page is embedded in this assembly, so its size is the page's size. Write the number of bytes down; Step 10 compares against it.

- [ ] **Step 2: Write the failing policy test**

Add to `tests/Precept.Tests/DashboardPageKeyTests.cs`, after `PageAssetsArePublic`:

```csharp
    // Asserted whole, not by fragment: MudBlazor needs inline styles, and the day that was allowed is
    // the day a second relaxation could ride along unnoticed. script-src is the line that matters.
    [Test("The page's policy allows inline styles and no script but its own")]
    public async Task PagePolicyIsExact()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var http = new HttpClient();

        var response = await http.GetAsync(server.Address.PageUrl);

        Check.Equal(
            "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; img-src 'self' blob: data:; media-src 'self' blob:; connect-src 'self' ws://127.0.0.1:* ws://localhost:*; frame-ancestors 'none'",
            string.Join(";", response.Headers.GetValues("Content-Security-Policy")),
            "the page's policy, whole");
    }
```

- [ ] **Step 3: Write the failing inline-style test**

Add to `tests/Precept.Tests/DashboardClientSecurityTests.cs`, after `NoInlineCode`:

```csharp
    // The policy allows inline styles because MudBlazor writes them. Our own components do not get to:
    // a style in markup is layout nobody can find from the stylesheet. The pattern is case-insensitive,
    // so it catches a Mud component's Style parameter as well.
    [Test("No component of the page sets an inline style")]
    public void NoInlineStyleInComponents()
    {
        var found = new List<string>();
        foreach (var file in ClientSources().Where(f => f.EndsWith(".razor", StringComparison.Ordinal)))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (InlineStyle().IsMatch(lines[i]))
                {
                    found.Add($"{Path.GetFileName(file)}:{i + 1}");
                }
            }
        }

        Check.Equal(0, found.Count, string.Join(Environment.NewLine, found));
    }
```

- [ ] **Step 4: Run both tests**

```bash
dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardPageKeyTests/*"
dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardClientSecurityTests/*"
```

Expected: `PagePolicyIsExact` FAILS (the header has no `style-src`). `NoInlineStyleInComponents` PASSES already: the old policy forbade inline styles, so there are none. It is there to stay green.

- [ ] **Step 5: Add the package**

In `Directory.Packages.props`, next to `Microsoft.AspNetCore.Components.WebAssembly` (line 39):

```xml
    <PackageVersion Include="MudBlazor" Version="9.11.0" />
```

In `src/Precept.Dashboard.Client/Precept.Dashboard.Client.csproj`, in the `ItemGroup` that holds the existing `PackageReference`:

```xml
    <PackageReference Include="MudBlazor" />
```

- [ ] **Step 6: Register and import it**

In `src/Precept.Dashboard.Client/_Imports.razor`, add after `@using Microsoft.JSInterop`:

```razor
@using MudBlazor
```

In `src/Precept.Dashboard.Client/Program.cs`, add `using MudBlazor.Services;` with the other usings, and after the `HttpClient` registration:

```csharp
builder.Services.AddMudServices();
```

- [ ] **Step 7: Load its files from the page**

In `src/Precept.Dashboard.Client/wwwroot/index.html`, replace the `app.css` link with:

```html
  <!-- Before app.css: the page's own rules for body, links and inputs have to win over the library's. -->
  <link rel="stylesheet" href="_content/MudBlazor/MudBlazor.min.css">
  <link rel="stylesheet" href="css/app.css">
```

and replace the last script with:

```html
  <script src="_content/MudBlazor/MudBlazor.min.js"></script>
  <script src="_framework/blazor.webassembly.js"></script>
```

The existing `PageAssetsArePublic` test reads every `src` and `href` out of this file and fetches it, so it now proves the two MudBlazor files are embedded and served.

- [ ] **Step 8: Relax the policy for styles**

In `src/Precept.Dashboard/StaticAssets.cs`, replace the comment and the constant (lines 17–23) with:

```csharp
    // The page shows test output, which can contain anything. The policy is the second line of
    // defence behind Razor writing every value as text: no inline script, nothing from elsewhere.
    // 'wasm-unsafe-eval' is there because .NET runs as WebAssembly, and a policy without it stops the
    // runtime from compiling; it allows compiling WebAssembly and nothing else - no eval, no inline
    // script. Inline styles are allowed because MudBlazor cannot run without them: its theme is a
    // <style> element and its components set style attributes, which no nonce covers. A style can
    // only be injected by injecting markup, which is what the first line of defence prevents, and
    // script-src is no looser for it. A video artifact plays from a blob the page fetched, which
    // media-src has to name. A trace opens in a tab of its own, so the page frames nothing.
    private const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; img-src 'self' blob: data:; media-src 'self' blob:; connect-src 'self' ws://127.0.0.1:* ws://localhost:*; frame-ancestors 'none'";
```

- [ ] **Step 9: Say so in CLAUDE.md**

In `.claude/CLAUDE.md`, in the paragraph "**The dashboard runs projects, so its page needs a key.**", after the sentence that ends "…and `DashboardClientSecurityTests` fails on `MarkupString`, `innerHTML` and the like.", add:

```
The page's policy allows inline styles and nothing else inline: MudBlazor's theme is a `<style>` element and its components set `style` attributes, which no nonce covers, while `script-src` stays `'self' 'wasm-unsafe-eval'` — `DashboardPageKeyTests` asserts the whole string so a second relaxation cannot ride along, and the page's own components set no inline style at all.
```

- [ ] **Step 10: Build, run the suite, compare the size**

```bash
dotnet build Precept.slnx
dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardPageKeyTests/*"
dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardClientSecurityTests/*"
dotnet build src/Precept.Dashboard/Precept.Dashboard.csproj -c Release -v q -nologo
ls -l src/Precept.Dashboard/bin/Release/net10.0/Precept.Dashboard.dll
```

Expected: the build succeeds with no warnings. Every test in both suites passes, `PagePolicyIsExact` and `PageAssetsArePublic` among them. Write the new size down beside the old one; both go in the pull request.

If restore fails with `NU1605` (a downgrade) for `Microsoft.AspNetCore.Components` or `Microsoft.Extensions.Localization`, add a `PackageVersion` for the named package at the version the message asks for, under the `Transitive` item group in `Directory.Packages.props`, and build again.

- [ ] **Step 11: Check the page still loads**

```bash
dotnet run --project src/Precept.Dashboard -- --no-browser
```

Open the link it prints. Expected: the page looks as it did before, both tabs work, and the browser's console shows no error and no Content-Security-Policy report. Stop the dashboard with Ctrl+C.

- [ ] **Step 12: Commit**

```bash
git add Directory.Packages.props src/Precept.Dashboard.Client src/Precept.Dashboard/StaticAssets.cs tests/Precept.Tests/DashboardPageKeyTests.cs tests/Precept.Tests/DashboardClientSecurityTests.cs .claude/CLAUDE.md
git commit -m "feat: the dashboard's page loads MudBlazor, under a policy that allows inline styles only"
```

---

### Task 2: The theme and the shell

**Files:**
- Create: `src/Precept.Dashboard.Client/Theme/DashboardTheme.cs`
- Create: `src/Precept.Dashboard.Client/Theme/ThemeMode.cs`
- Create: `src/Precept.Dashboard.Client/Shell/AppBar.razor`
- Create: `src/Precept.Dashboard.Client/Shell/ViewTabs.razor`
- Create: `src/Precept.Dashboard.Client/Shell/SettingsMenu.razor`
- Create: `src/Precept.Dashboard.Client/Shell/ConnectionBanner.razor`
- Create: `src/Precept.Dashboard.Client/Shell/LockedNotice.razor`
- Delete: `src/Precept.Dashboard.Client/Components/TopBar.razor`
- Delete: `src/Precept.Dashboard.Client/Components/SettingsMenu.razor`
- Delete: `src/Precept.Dashboard.Client/Feedback/ConnectionBanner.razor`
- Delete: `src/Precept.Dashboard.Client/Components/LockedNotice.razor`
- Modify: `src/Precept.Dashboard.Client/App.razor`
- Modify: `src/Precept.Dashboard.Client/_Imports.razor`
- Modify: `src/Precept.Dashboard.Client/Program.cs`
- Modify: `src/Precept.Dashboard.Client/Browser/BrowserPage.cs`
- Modify: `src/Precept.Dashboard.Client/wwwroot/js/page.js:25-30,48-55`
- Modify: `src/Precept.Dashboard.Client/wwwroot/index.html`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css`

**Interfaces:**
- Consumes: MudBlazor from Task 1. Existing: `DashboardConnection.State`, `ConnectionState`, `HashRouter.Current`, `Route`, `PageTab`, `RunsState.Runs`, `Preferences.Editor`/`Editors`/`DefaultEditor`, `RunHistory.RetentionDays`/`Kept`/`RetentionChoices`/`SetRetention(int)`, `RenderSchedule.Request()`, `LiveComponent`.
- Produces:
  - `Precept.Dashboard.Client.Theme.DashboardTheme.Value` — the one `MudTheme`.
  - `Precept.Dashboard.Client.Theme.ThemeMode` — singleton; `bool IsDark { get; }`, `void Start()`, `void Toggle()`.
  - `BrowserPage.IsDark` (`bool`), `BrowserPage.ThemeChanged` (`event Action?`).
  - `App.razor` renders `<main>` for the routed view directly; Task 3 wraps it.
  - CSS classes `shell`, `app-bar`, `view-tabs`, `bottom-nav`, `boot`.

- [ ] **Step 1: Let .NET ask the browser which theme is showing**

In `src/Precept.Dashboard.Client/wwwroot/js/page.js`, replace `toggleTheme` with:

```js
// What is showing now: the reader's stored choice if there is one, else what the OS prefers. The
// stylesheet decides the same way, and MudBlazor's theme has to be told, since it cannot read CSS.
export function isDark() {
  const root = document.documentElement;
  return root.dataset.theme
    ? root.dataset.theme === "dark"
    : window.matchMedia("(prefers-color-scheme: dark)").matches;
}

export function toggleTheme() {
  const root = document.documentElement;
  root.dataset.theme = isDark() ? "light" : "dark";
  storageSet("precept-theme", root.dataset.theme);
}
```

In the same file, inside `listen(page)`, after the `storage` listener, add:

```js
  // With no stored choice the stylesheet follows the OS as it changes; the theme has to follow too.
  window.matchMedia("(prefers-color-scheme: dark)").addEventListener("change", () => page.invokeMethod("OnThemeChanged"));
```

In `src/Precept.Dashboard.Client/Browser/BrowserPage.cs`, add beside the other events:

```csharp
    /// <summary>The OS switched between light and dark while the page was open.</summary>
    public event Action? ThemeChanged;
```

beside `ToggleTheme`:

```csharp
    public bool IsDark => Module.Invoke<bool>("isDark");
```

and beside `OnStored`:

```csharp
    [JSInvokable]
    public void OnThemeChanged() => ThemeChanged?.Invoke();
```

- [ ] **Step 2: Write the theme**

Create `src/Precept.Dashboard.Client/Theme/DashboardTheme.cs`:

```csharp
using MudBlazor;

namespace Precept.Dashboard.Client.Theme;

/// <summary>
/// The page's one MudBlazor theme. Its colours are the tokens at the top of <c>app.css</c>, so a Mud
/// component and a hand-written row beside it are the same grey, the same accent and the same green.
/// </summary>
/// <remarks>
/// Written twice, here and in the stylesheet, because the stylesheet has to paint before .NET has
/// loaded and MudBlazor's palette is a .NET object. A colour changed in one is changed in the other.
/// </remarks>
internal static class DashboardTheme
{
    // The stack app.css calls --font. No web font: nothing is downloaded, and the page's policy
    // would refuse one from anywhere else.
    private static readonly string[] Font = ["-apple-system", "BlinkMacSystemFont", "Segoe UI", "Inter", "system-ui", "sans-serif"];

    public static MudTheme Value { get; } = new()
    {
        PaletteDark = new PaletteDark
        {
            Black = "#0b0c10",
            Background = "#101115",
            BackgroundGray = "#1b1d24",
            Surface = "#14151a",
            AppbarBackground = "#101115",
            AppbarText = "#e7e8ee",
            DrawerBackground = "#14151a",
            DrawerText = "#e7e8ee",
            Primary = "#7c8cff",
            PrimaryContrastText = "#0b0c10",
            TextPrimary = "#e7e8ee",
            TextSecondary = "#8b8e9c",
            ActionDefault = "#8b8e9c",
            LinesDefault = "#22242c",
            LinesInputs = "#2a2d36",
            Divider = "#22242c",
            TableLines = "#22242c",
            Success = "#4ade80",
            Error = "#f87171",
            Warning = "#f0c878",
        },
        PaletteLight = new PaletteLight
        {
            Background = "#f7f7f9",
            BackgroundGray = "#eef0f4",
            Surface = "#ffffff",
            AppbarBackground = "#f7f7f9",
            AppbarText = "#1c1d22",
            DrawerBackground = "#ffffff",
            DrawerText = "#1c1d22",
            Primary = "#4f5bd5",
            PrimaryContrastText = "#ffffff",
            TextPrimary = "#1c1d22",
            TextSecondary = "#5d6070",
            ActionDefault = "#5d6070",
            LinesDefault = "#e2e3e8",
            LinesInputs = "#d4d6de",
            Divider = "#e2e3e8",
            TableLines = "#e2e3e8",
            Success = "#15803d",
            Error = "#b91c1c",
            Warning = "#a16207",
        },
        Typography = new Typography
        {
            Default = new DefaultTypography { FontFamily = Font },
        },
        LayoutProperties = new LayoutProperties { DefaultBorderRadius = "7px" },
    };
}
```

- [ ] **Step 3: Write the theme's mode**

Create `src/Precept.Dashboard.Client/Theme/ThemeMode.cs`:

```csharp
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
```

In `src/Precept.Dashboard.Client/Program.cs`, add `using Precept.Dashboard.Client.Theme;`, register it after `RenderSchedule`:

```csharp
builder.Services.AddSingleton<ThemeMode>();
```

and start it right after `BrowserPage.InitializeAsync()`:

```csharp
services.GetRequiredService<ThemeMode>().Start();
```

- [ ] **Step 4: Import the new namespaces**

In `src/Precept.Dashboard.Client/_Imports.razor`, add in alphabetical place:

```razor
@using Precept.Dashboard.Client.Shell
@using Precept.Dashboard.Client.Theme
```

- [ ] **Step 5: Write the tabs, used by the app bar and the bottom navigation**

Create `src/Precept.Dashboard.Client/Shell/ViewTabs.razor`:

```razor
@* The two views, as links: the hash is the page's navigation, so a tab is an address, not a click handler. *@
<nav class="@Class" aria-label="Views">
    <MudButton Href="@Route.LiveList.ToFragment()" StartIcon="@Icons.Material.Outlined.PlayCircle"
               Color="@Tone(PageTab.Live)" Variant="@Fill(PageTab.Live)" DropShadow="false" aria-current="@Current(PageTab.Live)">
        Runs
        @if (RunningCount > 0)
        {
            <MudChip T="string" Size="Size.Small" Color="Color.Primary" Class="ml-2">@RunningCount</MudChip>
        }
    </MudButton>
    <MudButton Href="@Route.Projects.ToFragment()" StartIcon="@Icons.Material.Outlined.Folder"
               Color="@Tone(PageTab.Projects)" Variant="@Fill(PageTab.Projects)" DropShadow="false" aria-current="@Current(PageTab.Projects)">
        Projects
    </MudButton>
</nav>

@code {
    [Parameter, EditorRequired]
    public PageTab Tab { get; set; }

    /// <summary>Runs going now, shown on the Runs tab so a run is noticed from Projects.</summary>
    [Parameter]
    public int RunningCount { get; set; }

    [Parameter]
    public string? Class { get; set; }

    private Color Tone(PageTab tab) => tab == Tab ? Color.Primary : Color.Default;

    private Variant Fill(PageTab tab) => tab == Tab ? Variant.Outlined : Variant.Text;

    // Blazor leaves out an attribute whose value is null, which is what aria-current needs off the page.
    private string? Current(PageTab tab) => tab == Tab ? "page" : null;
}
```

- [ ] **Step 6: Write the settings menu**

Create `src/Precept.Dashboard.Client/Shell/SettingsMenu.razor`:

```razor
@inject Preferences Preferences
@inject RunHistory History

<MudMenu Icon="@Icons.Material.Outlined.Settings" AriaLabel="Settings" Dense="true"
         AnchorOrigin="Origin.BottomRight" TransformOrigin="Origin.TopRight">
    <div class="settings">
        @* Per browser, like the choice itself: the machine that clicks the link is the one whose editor opens. *@
        <MudSelect T="string" Label="Open tests in" Variant="Variant.Outlined" Margin="Margin.Dense"
                   Value="@Preferences.Editor" ValueChanged="@(id => Preferences.Editor = id ?? Preferences.DefaultEditor)">
            @foreach (var (id, label) in Preferences.Editors)
            {
                <MudSelectItem T="string" Value="@id">@label</MudSelectItem>
            }
        </MudSelect>
        @* The dashboard's, not this browser's: one store, however many pages are open on it. *@
        <MudSelect T="int" Label="Keep runs for" Variant="Variant.Outlined" Margin="Margin.Dense" Disabled="@(!History.Kept)"
                   Value="@History.RetentionDays" ValueChanged="@History.SetRetention">
            @foreach (var days in RunHistory.RetentionChoices)
            {
                <MudSelectItem T="int" Value="@days">@(days == 365 ? "1 year" : $"{days} days")</MudSelectItem>
            }
        </MudSelect>
    </div>
    <MudDivider />
    <MudMenuItem Href="@DocsUrl" Target="_blank" Icon="@Icons.Material.Outlined.OpenInNew">Dashboard documentation</MudMenuItem>
</MudMenu>

@code {
    private const string DocsUrl = "https://autom3tion.github.io/precept-docs/dashboard.html";
}
```

`RunHistory.RetentionDays` is an `int`, `RetentionChoices` an `IReadOnlyList<int>`, `SetRetention` takes one `int`, and `Preferences.Editors` is a list of `(string Id, string Label)`, which is what the markup above binds to.

- [ ] **Step 7: Write the app bar**

Create `src/Precept.Dashboard.Client/Shell/AppBar.razor`:

```razor
@inject ThemeMode Theme

<MudAppBar Fixed="false" Dense="true" Elevation="0" Class="app-bar">
    <span class="brand"><img src="/icon.svg" alt="" width="26" height="26" class="brand-icon">Precept</span>
    @if (State != ConnectionState.Locked)
    {
        @* On a phone the tabs are the bar at the bottom of the screen instead. *@
        <ViewTabs Tab="Tab" RunningCount="RunningCount" Class="view-tabs d-none d-sm-flex" />
        <MudSpacer />
        <MudChip T="string" Size="Size.Small" Variant="Variant.Outlined" Color="@(State == ConnectionState.Live ? Color.Success : Color.Default)"
                 Icon="@(State == ConnectionState.Live ? Icons.Material.Filled.Circle : null)">@ConnectionText</MudChip>
        <SettingsMenu />
    }
    else
    {
        <MudSpacer />
    }
    <MudIconButton Icon="@(Theme.IsDark ? Icons.Material.Outlined.DarkMode : Icons.Material.Outlined.LightMode)"
                   aria-label="Switch between light and dark" OnClick="Theme.Toggle" />
</MudAppBar>

@code {
    [Parameter]
    public ConnectionState State { get; set; }

    [Parameter]
    public PageTab Tab { get; set; }

    [Parameter]
    public int RunningCount { get; set; }

    private string ConnectionText => State switch
    {
        ConnectionState.Live => "live",
        ConnectionState.Reconnecting => "reconnecting…",
        _ => "connecting…",
    };
}
```

- [ ] **Step 8: Write the banner and the locked notice**

Create `src/Precept.Dashboard.Client/Shell/ConnectionBanner.razor`:

```razor
@* Says the page cannot reach the dashboard. A locked page says nothing here: it waits for a new link. *@
@if (Text is { } text)
{
    <MudAlert Severity="Severity.Warning" Dense="true" Square="true" NoIcon="true" role="status">
        <MudProgressCircular Size="Size.Small" Indeterminate="true" Class="mr-2" aria-hidden="true" />@text
    </MudAlert>
}

@code {
    [Parameter]
    public ConnectionState State { get; set; }

    private string? Text => State switch
    {
        ConnectionState.Connecting => "Connecting…",
        ConnectionState.Reconnecting => "Connection lost. Reconnecting…",
        _ => null,
    };
}
```

Create `src/Precept.Dashboard.Client/Shell/LockedNotice.razor`:

```razor
<main class="locked">
    <MudPaper Outlined="true" Class="locked-card" aria-label="Locked">
        <img src="/icon.svg" alt="" width="40" height="40" class="locked-icon">
        <MudText Typo="Typo.h6" Class="mb-2">Precept dashboard</MudText>
        <MudText Typo="Typo.body2" Color="Color.Secondary">Open the link <code>precept-dashboard</code> printed. It includes a key that only you can read.</MudText>
    </MudPaper>
</main>
```

Delete the four old files: `Components/TopBar.razor`, `Components/SettingsMenu.razor`, `Feedback/ConnectionBanner.razor` and `Components/LockedNotice.razor`.

- [ ] **Step 9: Make App.razor the layout**

Replace `src/Precept.Dashboard.Client/App.razor` with:

```razor
@inherits LiveComponent
@inject DashboardConnection Connection
@inject HashRouter Router
@inject RunsState Runs
@inject ThemeMode Theme

@{
    var route = Router.Current;
    var locked = Connection.State == ConnectionState.Locked;
    var running = Runs.Runs.Count(r => r.Session?.Status == SessionStatus.Running);
}

<MudThemeProvider Theme="DashboardTheme.Value" IsDarkMode="Theme.IsDark" />
<MudPopoverProvider />
<MudDialogProvider />
<MudSnackbarProvider />

<MudLayout Class="shell">
    <AppBar State="Connection.State" Tab="route.Tab" RunningCount="running" />
    <ConnectionBanner State="Connection.State" />
    @if (locked)
    {
        <LockedNotice />
    }
    else
    {
        <main>
            @switch (route)
            {
                case { Tab: PageTab.Projects }:
                    <ProjectsView />
                    break;
                default:
                    <LiveRuns Layout="route.Layout" />
                    break;
            }
        </main>
        <ViewTabs Tab="route.Tab" RunningCount="running" Class="bottom-nav d-flex d-sm-none" />
    }
</MudLayout>
<ToastHost />
```

- [ ] **Step 10: Replace the loading shell**

In `src/Precept.Dashboard.Client/wwwroot/index.html`, replace the contents of `<div id="root">` with:

```html
    <div class="boot">
      <span class="brand"><img src="/icon.svg" alt="" width="26" height="26" class="brand-icon">Precept</span>
      <span class="boot-state">loading…</span>
    </div>
```

- [ ] **Step 11: Replace the bar's rules in the stylesheet**

In `src/Precept.Dashboard.Client/wwwroot/css/app.css`:

Delete the whole "Top bar" block: the rules from `/* Top bar */` through `.menu-field select { height: 28px; }` (the `.bar`, `.bar .tabs`, `.pill`, `.bar .icon-btn`, `.bar .theme`, `#settings-menu`, `.theme svg`, `.theme .moon`, the two `[data-theme]`/`prefers-color-scheme` sun-and-moon blocks, `.menu`, `.menu-title`, `.menu a`, `.menu-field` rules). Keep `.brand` and `.brand-icon`.

Delete `.banner` and `.banner .spinner`.

In the first `@media (max-width: 900px)` block, delete the three bar rules: `.bar { flex-wrap… }`, `.brand-icon { width: 24px; height: 24px; }` and `.bar .tabs { order: 3… }`, and the comment above them.

Then run this to find anything else that still names a deleted class, and delete what it finds in `app.css`:

```bash
grep -n "\.bar\b\|\.pill\b\|\.menu\b\|\.menu-scrim\|\.banner\b" src/Precept.Dashboard.Client/wwwroot/css/app.css
```

Where the "Top bar" block was, add:

```css
/* Shell. MudBlazor draws the bar and its controls; these rules place them in the page's column. */
.shell { flex: 1; display: flex; flex-direction: column; min-height: 0; overflow-x: clip; }
/* The library gives its bar a z-index above everything. The views not yet moved onto it still open
   their dialogs and the detail sheet as fixed layers numbered in the forties, which that would cover. */
.app-bar { z-index: auto; border-bottom: 1px solid var(--line); }
.app-bar .mud-toolbar { gap: 12px; }
.brand { display: inline-flex; align-items: center; gap: 9px; font-size: 16px; font-weight: 700; letter-spacing: -.01em; }
.brand-icon { display: block; width: 26px; height: 26px; border-radius: 6px; }
.view-tabs { gap: 4px; }
.bottom-nav { justify-content: space-around; padding: 4px 8px calc(4px + env(safe-area-inset-bottom)); border-top: 1px solid var(--line); background: var(--bg); }
.settings { display: flex; flex-direction: column; gap: 12px; min-width: 240px; padding: 12px 16px; }
/* What index.html shows until .NET has loaded: the brand where the bar will put it. */
.boot { display: flex; align-items: center; gap: 16px; min-height: 48px; padding: 0 16px; border-bottom: 1px solid var(--line); }
.boot-state { margin-left: auto; font-size: 12px; color: var(--muted); }
```

(The `.brand` and `.brand-icon` lines above replace the two kept from the old block; do not leave them twice.)

- [ ] **Step 12: Build and run the suite**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj
```

Expected: the build succeeds with no warnings and every test passes. `NoInlineStyleInComponents` passing proves none of the new components set a `Style`.

- [ ] **Step 13: Check it by hand**

```bash
dotnet run --project src/Precept.Dashboard -- --no-browser
```

Open the printed link and check each line. All of them must hold before the commit:

| Check | Expected |
|---|---|
| Console | No errors, no Content-Security-Policy reports. |
| 1280px wide | Brand, Runs and Projects tabs, connection chip "live" in green, settings, theme toggle, in one row. No bottom navigation. |
| Tabs | Each navigates, the current one is outlined, the address changes between `#/live` and `#/projects`. |
| Settings menu | Opens under its button. Both selects open and choose. Changing the editor survives a reload. The documentation link opens a new tab. |
| Theme toggle | The bar **and** the views below switch together. A reload keeps the choice with no flash of the other theme. |
| No stored choice | In the browser's dev tools run `localStorage.removeItem("precept-theme")` and reload: the page follows the OS. Emulate the other `prefers-color-scheme` in dev tools: the bar and the views both follow without a reload. |
| 375px wide | The tabs are gone from the bar and appear as a bar at the bottom. Nothing in the app bar wraps or overflows. The view scrolls above the bottom bar, not under it. |
| Old overlays | On Projects, open "Add folder": the dialog covers the whole page, app bar included. At 375px open a project, then a test: the detail sheet covers the app bar. |
| Old views | Both tabs look as before below the bar: inputs, selects, buttons and links are not restyled. |
| Reconnecting | Stop the dashboard (Ctrl+C): the chip says "reconnecting…", the warning banner shows, tabs still navigate, the theme toggle still works. |
| Locked | Start the dashboard again (it prints a new key) and reload the old tab: the locked card shows, with no tabs, no settings menu and no bottom navigation; the theme toggle works. |

If Mud's stylesheet has restyled something in an old view, do not patch the old view: find the Mud rule in the browser's inspector and add the narrowest rule that restores it under a `/* Until this view moves to MudBlazor */` comment at the end of `app.css`, so plan 6 can find and delete it.

- [ ] **Step 14: Commit**

```bash
git add -A src/Precept.Dashboard.Client
git commit -m "feat: the dashboard's shell is MudBlazor's, with a bottom bar on a phone and one theme for both halves"
```

---

### Task 3: Transitions between views

**Files:**
- Create: `src/Precept.Dashboard.Client/Shell/ViewMoves.cs`
- Create: `src/Precept.Dashboard.Client/Shell/ViewTransition.razor`
- Modify: `src/Precept.Dashboard.Client/App.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css`
- Test: `tests/Precept.Tests/DashboardClientPageTests.cs`

**Interfaces:**
- Consumes: `Route` (`Tab`, `ProjectId`), `PageTab` (`Live` = 0, `Projects` = 1) from `Precept.Dashboard.Client.Navigation`; `App.razor` from Task 2.
- Produces:
  - `enum ViewMove { None, FromRight, FromLeft, In, Out }` in `Precept.Dashboard.Client.Shell`.
  - `static ViewMove ViewMoves.Between(Route from, Route to)`.
  - `static string? ViewMoves.CssClass(ViewMove move)` — `"from-right"`, `"from-left"`, `"in"`, `"out"`, or null.
  - `<ViewTransition Route="…">…</ViewTransition>`.
  - CSS classes `view`, `from-right`, `from-left`, `in`, `out`, `a`, `b` — plan 5 reuses them for opening a run.

- [ ] **Step 1: Write the failing tests**

In `tests/Precept.Tests/DashboardClientPageTests.cs`, add with the other aliases at the top:

```csharp
using ViewMove = client::Precept.Dashboard.Client.Shell.ViewMove;
using ViewMoves = client::Precept.Dashboard.Client.Shell.ViewMoves;
```

and add these tests to the class:

```csharp
    [Test("A change of tab slides in from the side the tab is on")]
    public void TabChangeSlides()
    {
        Check.Equal(ViewMove.FromRight, ViewMoves.Between(Route.LiveList, Route.Projects), "Projects is to the right of Runs");
        Check.Equal(ViewMove.FromLeft, ViewMoves.Between(Route.Projects, Route.LiveList), "and Runs to the left of Projects");
        Check.Equal(ViewMove.FromLeft, ViewMoves.Between(Route.Project("a"), Route.LiveList), "from inside a project too: the tab changed");
        Check.Equal(ViewMove.FromRight, ViewMoves.Between(Route.Parse("#/live/grid"), Route.Project("a")), "and straight into a project from Runs");
    }

    [Test("Opening a project moves inward, and going back moves outward")]
    public void ProjectOpensInward()
    {
        Check.Equal(ViewMove.In, ViewMoves.Between(Route.Projects, Route.Project("a")), "list to project");
        Check.Equal(ViewMove.Out, ViewMoves.Between(Route.Project("a"), Route.Projects), "project to list, which is also what Back does");
        Check.Equal(ViewMove.In, ViewMoves.Between(Route.Project("a"), Route.Project("b")), "one project to another is still arriving somewhere");
    }

    [Test("A change that stays on the same view does not move")]
    public void SameViewDoesNotMove()
    {
        Check.Equal(ViewMove.None, ViewMoves.Between(Route.LiveList, Route.LiveList), "nothing changed");
        Check.Equal(ViewMove.None, ViewMoves.Between(Route.LiveList, Route.Parse("#/live/grid")), "list and grid are two layouts of one view");
        Check.Equal(ViewMove.None, ViewMoves.Between(Route.Project("a"), Route.Project("a")), "the same project");
    }

    [Test("Every move but none has a class, and none has none")]
    public void MovesHaveClasses()
    {
        Check.True(ViewMoves.CssClass(ViewMove.None) is null, "no class, so no animation");
        Check.Equal("from-right", ViewMoves.CssClass(ViewMove.FromRight), "from the right");
        Check.Equal("from-left", ViewMoves.CssClass(ViewMove.FromLeft), "from the left");
        Check.Equal("in", ViewMoves.CssClass(ViewMove.In), "inward");
        Check.Equal("out", ViewMoves.CssClass(ViewMove.Out), "outward");
    }
```

- [ ] **Step 2: Run them to see them fail**

```bash
dotnet build tests/Precept.Tests/Precept.Tests.csproj
```

Expected: FAIL to compile, `ViewMove` and `ViewMoves` do not exist in `Precept.Dashboard.Client.Shell`.

- [ ] **Step 3: Write the direction**

Create `src/Precept.Dashboard.Client/Shell/ViewMoves.cs`:

```csharp
using Precept.Dashboard.Client.Navigation;

namespace Precept.Dashboard.Client.Shell;

/// <summary>How a view arrives when the route changes.</summary>
public enum ViewMove
{
    None,
    FromRight,
    FromLeft,
    In,
    Out,
}

/// <summary>
/// Which way the page moves between two routes. The tabs sit in a row, so a change of tab comes from
/// the side the new tab is on; a project is inside the list, so opening one moves inward and leaving
/// it moves outward — which is what Back looks like too, since Back is only another route change.
/// </summary>
public static class ViewMoves
{
    public static ViewMove Between(Route from, Route to)
    {
        if (from.Tab != to.Tab)
        {
            return to.Tab > from.Tab ? ViewMove.FromRight : ViewMove.FromLeft;
        }

        // The grid and the list are two layouts of one view, and say so in Layout, not here.
        if (from.ProjectId == to.ProjectId)
        {
            return ViewMove.None;
        }

        return to.ProjectId is null ? ViewMove.Out : ViewMove.In;
    }

    public static string? CssClass(ViewMove move) => move switch
    {
        ViewMove.FromRight => "from-right",
        ViewMove.FromLeft => "from-left",
        ViewMove.In => "in",
        ViewMove.Out => "out",
        _ => null,
    };
}
```

- [ ] **Step 4: Run the tests to see them pass**

```bash
dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardClientPageTests/*"
```

Expected: PASS, the four new tests among them.

- [ ] **Step 5: Write the component**

Create `src/Precept.Dashboard.Client/Shell/ViewTransition.razor`:

```razor
@*
    Replays a short animation when the route changes. The view inside is not recreated: a @key would
    restart the animation too, and would also throw away the view's components and everything they hold.
    Instead the class alternates between two animations that are the same but for their name, and a
    browser restarts an animation whose name changed.
*@
<div class="@Class">@ChildContent</div>

@code {
    private Route? _shown;
    private ViewMove _move;
    private bool _second;

    [Parameter, EditorRequired]
    public Route Route { get; set; } = null!;

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    private string Class => ViewMoves.CssClass(_move) is { } move ? $"view {move} {(_second ? "b" : "a")}" : "view";

    protected override void OnParametersSet()
    {
        if (_shown is { } was && was != Route)
        {
            _move = ViewMoves.Between(was, Route);
            if (_move != ViewMove.None)
            {
                _second = !_second;
            }
        }

        _shown = Route;
    }
}
```

- [ ] **Step 6: Wrap the routed view**

In `src/Precept.Dashboard.Client/App.razor`, replace the `<main>…</main>` element (not the one inside `LockedNotice`) with:

```razor
        <ViewTransition Route="route">
            <main>
                @switch (route)
                {
                    case { Tab: PageTab.Projects }:
                        <ProjectsView />
                        break;
                    default:
                        <LiveRuns Layout="route.Layout" />
                        break;
                }
            </main>
        </ViewTransition>
```

- [ ] **Step 7: Add the animation**

In `src/Precept.Dashboard.Client/wwwroot/css/app.css`, after the shell rules added in Task 2:

```css
/* The routed view. It takes the column's remaining height, as <main> did when it was the body's child. */
.view { flex: 1; display: flex; flex-direction: column; min-height: 0; }
.view.from-right { --view-x: 24px; }
.view.from-left { --view-x: -24px; }
.view.in { --view-s: .985; }
.view.out { --view-s: 1.015; }
/* Two names for one animation: ViewTransition alternates them, and a changed name is what restarts it.
   No fill mode, so no transform is left behind: a transformed ancestor would become the containing
   block of every fixed layer inside the view, and the old dialogs are fixed. */
.view.a { animation: view-a 150ms ease-out; }
.view.b { animation: view-b 150ms ease-out; }
@keyframes view-a { from { opacity: 0; transform: translateX(var(--view-x, 0)) scale(var(--view-s, 1)); } }
@keyframes view-b { from { opacity: 0; transform: translateX(var(--view-x, 0)) scale(var(--view-s, 1)); } }
@media (prefers-reduced-motion: reduce) { .view.a, .view.b { animation: none; } }
```

- [ ] **Step 8: Build and run the suite**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj
```

Expected: no warnings, every test passes.

- [ ] **Step 9: Check it by hand**

```bash
dotnet run --project src/Precept.Dashboard -- --no-browser
```

Open the printed link, add `samples/Precept.Sample.Tests`'s folder on the Projects tab if no project is listed, and check:

| Check | Expected |
|---|---|
| Runs → Projects | The view fades in while sliding from the right. |
| Projects → Runs | It slides from the left. |
| Open a project | It fades in growing slightly. |
| Browser's Back from the project | It fades in shrinking slightly. |
| Runs list ↔ grid | No animation. |
| Click the two tabs quickly, several times | Every change animates; afterwards the view sits exactly where it should, with no offset. |
| During a slide | No horizontal scrollbar appears. |
| In a project, open "Add folder" from the list, and a test's detail at 375px, right after a transition | The dialog and the sheet cover the whole window, not just the view. |
| Scroll a long list, switch layout list ↔ grid and back | The view was not rebuilt: the selected run and filters are as they were. |
| Emulate `prefers-reduced-motion: reduce` in dev tools | No animation on any change. |

- [ ] **Step 10: Commit**

```bash
git add -A src/Precept.Dashboard.Client tests/Precept.Tests/DashboardClientPageTests.cs
git commit -m "feat: the dashboard's views move in from where they are, and stay put for a reader who asked for no motion"
```

---

## Done when

- `dotnet build Precept.slnx` has no warnings and `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj` passes.
- Both by-hand tables (Task 2 Step 13, Task 3 Step 9) hold in light and dark.
- The size of `Precept.Dashboard.dll` before and after is written down for the pull request.
- Every view below the bar looks and behaves as it did; only the shell is new.

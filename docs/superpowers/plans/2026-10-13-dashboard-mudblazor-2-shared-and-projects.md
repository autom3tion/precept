# Dashboard on MudBlazor, plan 2: shared pieces and the Projects list — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build the small pieces every later view uses (status look, environment chip, outcome bar, empty state, the one run button), draw toasts with MudBlazor, and move the Projects list onto them, so a card's Run button names the environment it launches against.

**Architecture:** Pure decisions live in classes that are tested without a browser: `StatusStyle`, `EnvironmentColor`, `OutcomeSegments`, and three additions to `ProjectPage` and `CatalogText`. Components only draw. `RunButton` is the single way to start a run and reads the environment itself, so no caller can leave it out. The Projects list is rebuilt on Mud components; the project page (the explorer) is not touched here.

**Tech Stack:** .NET 10, Blazor WebAssembly, MudBlazor 9.11.0, Precept's own test framework (`[TestSuite]`/`[Test]`, the `Check` helper).

**Spec:** `docs/superpowers/specs/2026-10-13-dashboard-mudblazor-design.md` (sections 4.3, 4.6, 5, 6.2 and 7; step 2 of section 13).

## Where this plan sits

Plan 1 (foundation and shell) has landed. This is plan 2 of 6. Plan 3 is the test explorer.

Three places where this plan departs from the spec, each on purpose:

- **Toasts stay on the `Toasts` service and its own host; only their look becomes MudBlazor's.** The spec said `MudSnackbar`. `Toasts` owns each toast's lifetime, its busy action button and two separate live regions (an error interrupts a screen reader, a confirmation waits). `MudSnackbar` has a lifetime and an action model of its own, so using it would mean keeping two sets of timers in step and giving up the busy button. Drawing each toast as a `MudAlert` inside the existing host gets the look with none of that.
- **`StatusFilter` moves to plan 3.** Its shape depends on the explorer's filter state, which plan 3 designs. Nothing in the Projects list filters by status.
- **`Counts.razor` stays** until its last user, the run bar, moves in plan 3. `OutcomeBar` is added beside it.

Leftovers from plan 1's review are Task 1.

## Global Constraints

- No `MarkupString`, `innerHTML` or the like in the page's sources. `DashboardClientSecurityTests` must pass.
- No inline `style=` and no Mud `Style=` parameter in our own `.razor` files. A width that depends on data is an SVG attribute, as `Bar.razor` does it.
- The state classes keep their APIs. This plan adds members to `ProjectPage` and `CatalogText`; it removes none.
- What a run command carries does not change: only the reader's own pick of environment is sent, and no pick sends none.
- Environment colours carry no meaning. The same name gives the same colour everywhere. The palette has exactly 8 slots, `env-0` to `env-7`.
- A project that offers no environments shows no environment anywhere, and its run button says only what it runs.
- Every button that sends a command carries the class `needs-connection`, which is what blocks it while the dashboard is unreachable.
- Hot rows stay plain markup. `EnvironmentChip` and `StatusIcon` are used on cards and headers here; plan 3 decides what a test row draws.
- Tests use the `Check` helper in `tests/Precept.Tests/Assert.cs`.
- Run a subset with `dotnet run --project tests/Precept.Tests --no-build -- --precept-filter "class:*Name*"`. This test application does not accept `--treenode-filter`.
- Comments explain why, not what.
- MudBlazor names below are written for 9.11.0. `TreatWarningsAsErrors` is on; where a name differs in that version, use the one the compiler or the package's XML documentation gives and change nothing else.

## Review Focus

1. **A wrong-target run.** The label on the button and the environment in the command must always agree: after a pick, after the project stops offering the picked environment, with one environment, with none. Pinned by Task 4's tests on `RunLabel` and the existing `RunAll` tests, which must pass unchanged.
2. **One failure among a thousand tests.** A single failed test must be visible in the outcome bar, not rounded to nothing. Pinned by Task 3's test for the minimum segment.
3. **Clicking Run on a card.** It must start the run and not also open the project; clicking anywhere else on the card must open it; and the card must be reachable and operable by keyboard. Pinned by Task 6's by-hand table.
4. **A run started while the dashboard is unreachable.** Every new Mud button that sends a command must be inert and look inert while reconnecting. Pinned by the `needs-connection` rule in Task 4 and Task 6's by-hand table.
5. **Odd environment names.** Names that differ only in case, very long names, and names with spaces or non-ASCII letters must get a colour, not throw, and not break the card's layout. Pinned by Task 2's tests and Task 6's by-hand table.

---

### Task 1: Leftovers from plan 1's review

**Files:**
- Modify: `src/Precept.Dashboard.Client/Shell/AppBar.razor`
- Modify: `src/Precept.Dashboard.Client/App.razor`
- Modify: `src/Precept.Dashboard.Client/Shell/LockedNotice.razor`
- Modify: `src/Precept.Dashboard.Client/Shell/ViewMoves.cs`
- Modify: `src/Precept.Dashboard.Client/Components/Bar.razor:1-5`
- Modify: `src/Precept.Dashboard.Client/wwwroot/js/page.js:268-270`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css`
- Modify: `tests/Precept.Tests/DashboardClientSecurityTests.cs`

**Interfaces:**
- Consumes: plan 1's `AppBar`, `ThemeMode`, `ViewMoves`.
- Produces: `AppBar` gains `[Parameter] public bool IsDark`. `ViewMove` and `ViewMoves` become `internal`. Nothing else changes shape.

- [ ] **Step 1: Make the theme toggle's icon follow an OS change**

`AppBar` is redrawn only when a parameter changes, and it read `Theme.IsDark` from a service, so its icon went stale when the OS switched.

In `Shell/AppBar.razor`, change the icon button to read the parameter:

```razor
    <MudIconButton Icon="@(IsDark ? Icons.Material.Outlined.DarkMode : Icons.Material.Outlined.LightMode)"
                   aria-label="Switch between light and dark" OnClick="Theme.Toggle" />
```

and add to `@code`:

```csharp
    /// <summary>A parameter, not read from the service: this component redraws only when one changes.</summary>
    [Parameter]
    public bool IsDark { get; set; }
```

In `App.razor`, pass it:

```razor
    <AppBar State="Connection.State" Tab="route.Tab" RunningCount="running" IsDark="Theme.IsDark" />
```

- [ ] **Step 2: Give the locked notice its section and heading back**

Replace `Shell/LockedNotice.razor` with:

```razor
@* Plain markup: a region with a name and a real heading, which a paper component does not give. *@
<main class="locked">
    <section class="card locked-card" aria-label="Locked">
        <img src="/icon.svg" alt="" width="40" height="40" class="locked-icon">
        <h2>Precept dashboard</h2>
        <p>Open the link <code>precept-dashboard</code> printed. It includes a key that only you can read.</p>
    </section>
</main>
```

`app.css` still has `.locked-card h2` and `.locked-card p`, which style it.

- [ ] **Step 3: Make the transition's types internal, like their neighbours**

In `Shell/ViewMoves.cs`, change `public enum ViewMove` to `internal enum ViewMove` and `public static class ViewMoves` to `internal static class ViewMoves`. The tests reach them through `InternalsVisibleTo`.

- [ ] **Step 4: Correct the comments that still blame the policy**

The policy now allows inline styles; the page's own rule does not. Reword four places.

`Components/Bar.razor`, the comment at the top:

```razor
@*
    A bar filled to a fraction: a card's breakdown row, or a determinate progress bar. Drawn in SVG
    because its width is an attribute there. A width set as a style would be a style attribute, and
    the page's components set none: DashboardClientSecurityTests fails on one.
*@
```

`wwwroot/js/page.js`, the comment above `startAnimationAt`:

```js
// An element drawn part-way through its animation (a Grid tile fading out, a new project card fading
// in) carries on from where it would be. Set through the style object: the page's components carry
// no style attribute, and this is script, not markup.
```

`wwwroot/css/app.css`, the two comments near the end:

```css
/* The Grid's tile sizes, by attribute: the page's components carry no style attribute. */
```

```css
/* Bar.razor: an SVG rect sized by attribute, since the page's components carry no style attribute. */
```

`tests/Precept.Tests/DashboardClientSecurityTests.cs`, in `NoInlineCode`, the last message:

```csharp
        Check.Equal(0, InlineStyle().Count(html), "no style attributes or elements: the policy allows them for MudBlazor, and the page's own markup still has none");
```

In the same file, add to the class's `<remarks>`:

```csharp
/// The scan reads the page's own sources. MudBlazor's are not read: the page hands it text through
/// parameters that render as text, and the one way to hand it markup is a MarkupString, which the
/// scan does catch here.
```

- [ ] **Step 5: Delete a dead rule and an unused provider**

In `app.css`, change

```css
.icon-btn:not(:disabled):hover, .icon-btn[aria-expanded=true] { background: var(--bg-2); color: var(--text); }
```

to

```css
.icon-btn:not(:disabled):hover { background: var(--bg-2); color: var(--text); }
```

In `App.razor`, delete the line `<MudSnackbarProvider />`. Nothing uses a snackbar (see "Where this plan sits").

- [ ] **Step 6: Build and run the suite**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj --no-build
```

Expected: no warnings; every test passes.

- [ ] **Step 7: Commit**

```bash
git add -A src/Precept.Dashboard.Client tests/Precept.Tests/DashboardClientSecurityTests.cs
git commit -m "fix: the theme toggle's icon follows the OS, and the locked notice is a region with a heading again"
```

---

### Task 2: What a status and an environment look like

**Files:**
- Create: `src/Precept.Dashboard.Client/Theme/StatusStyle.cs`
- Create: `src/Precept.Dashboard.Client/Theme/EnvironmentColor.cs`
- Create: `src/Precept.Dashboard.Client/Shared/StatusIcon.razor`
- Create: `src/Precept.Dashboard.Client/Shared/EnvironmentChip.razor`
- Modify: `src/Precept.Dashboard.Client/_Imports.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css`
- Test: `tests/Precept.Tests/DashboardClientThemeTests.cs` (new)

**Interfaces:**
- Consumes: `Precept.Dashboard.Client.Catalog.TestStatus` (`Idle`, `Passed`, `Skipped`, `Stopped`, `Running`, `Failed`).
- Produces:
  - `internal sealed record StatusLook(Color Color, string Icon, string Label, string Tone)`.
  - `internal static StatusLook StatusStyle.Of(TestStatus status)`. `Tone` is one of `"pass"`, `"fail"`, `"skip"`, `"run"`, `"stop"`, `"idle"`.
  - `internal static int EnvironmentColor.SlotOf(string name)` (0–7) and `internal static string EnvironmentColor.CssClass(string name)` (`"env-0"`…`"env-7"`). `EnvironmentColor.Slots` is `8`.
  - `<StatusIcon Status="…" />`.
  - `<EnvironmentChip Name="…" DotOnly="false" />`: draws nothing for a null or empty name.

- [ ] **Step 1: Write the failing tests**

Create `tests/Precept.Tests/DashboardClientThemeTests.cs`:

```csharp
extern alias client;

using MudBlazor;
using EnvironmentColor = client::Precept.Dashboard.Client.Theme.EnvironmentColor;
using StatusStyle = client::Precept.Dashboard.Client.Theme.StatusStyle;
using TestStatus = client::Precept.Dashboard.Client.Catalog.TestStatus;

namespace Precept.Tests;

/// <summary>What the page's statuses and environments look like, decided without a browser.</summary>
[TestSuite("Dashboard page theme")]
[TestCategory("unit")]
public class DashboardClientThemeTests
{
    [Test("Every status has a look of its own")]
    public void EveryStatusHasALook()
    {
        var looks = Enum.GetValues<TestStatus>().Select(StatusStyle.Of).ToList();

        Check.Equal(looks.Count, looks.Select(l => l.Icon).Distinct().Count(), "no two statuses share an icon: colour alone does not tell them apart");
        Check.Equal(looks.Count, looks.Select(l => l.Label).Distinct().Count(), "nor a label");
        Check.Equal(looks.Count, looks.Select(l => l.Tone).Distinct().Count(), "nor a tone");
        Check.True(looks.All(l => l.Label.Length > 0 && l.Icon.Length > 0), "and none is blank");
    }

    [Test("A verdict takes the colour a reader expects")]
    public void VerdictColours()
    {
        Check.Equal(Color.Success, StatusStyle.Of(TestStatus.Passed).Color, "passed is green");
        Check.Equal(Color.Error, StatusStyle.Of(TestStatus.Failed).Color, "failed is red");
        Check.Equal(Color.Warning, StatusStyle.Of(TestStatus.Skipped).Color, "skipped is amber");
        Check.Equal(Color.Primary, StatusStyle.Of(TestStatus.Running).Color, "running is the accent");
        Check.Equal(Color.Default, StatusStyle.Of(TestStatus.Idle).Color, "not run has no colour");
        Check.Equal("not run", StatusStyle.Of(TestStatus.Idle).Label, "and says so, not 'idle'");
    }

    // Pinned values: string.GetHashCode is seeded per process, and a colour that changed on every
    // reload would be worse than none. These are FNV-1a of the lower-cased name, modulo 8.
    [Test("An environment's colour is the same on every visit")]
    public void EnvironmentSlotIsStable()
    {
        Check.Equal(0, EnvironmentColor.SlotOf("local"), "local");
        Check.Equal(6, EnvironmentColor.SlotOf("staging"), "staging");
        Check.Equal(2, EnvironmentColor.SlotOf("production"), "production");
        Check.Equal(7, EnvironmentColor.SlotOf("qa"), "qa");
    }

    [Test("An environment's colour ignores case and survives any name")]
    public void EnvironmentSlotAcceptsAnyName()
    {
        Check.Equal(EnvironmentColor.SlotOf("staging"), EnvironmentColor.SlotOf("Staging"), "precept.Staging.json and precept.staging.json are one environment on most disks");

        foreach (var name in new[] { "", " ", "a b", "äöü-прод", new string('x', 500) })
        {
            var slot = EnvironmentColor.SlotOf(name);
            Check.True(slot is >= 0 and < EnvironmentColor.Slots, $"'{name}' lands inside the palette");
            Check.Equal($"env-{slot}", EnvironmentColor.CssClass(name), "and its class names that slot");
        }
    }
}
```

- [ ] **Step 2: Run to see it fail**

```bash
dotnet build tests/Precept.Tests/Precept.Tests.csproj -v q -nologo
```

Expected: FAIL to compile, `EnvironmentColor` and `StatusStyle` do not exist in `Precept.Dashboard.Client.Theme`.

- [ ] **Step 3: Write the status look**

Create `src/Precept.Dashboard.Client/Theme/StatusStyle.cs`:

```csharp
using MudBlazor;
using Precept.Dashboard.Client.Catalog;

namespace Precept.Dashboard.Client.Theme;

/// <summary>How one status is drawn: a theme colour, an icon, the word for it, and its class in the stylesheet.</summary>
internal sealed record StatusLook(Color Color, string Icon, string Label, string Tone);

/// <summary>
/// The one place a status becomes a colour and a shape. Each has an icon of its own as well as a
/// colour, because about one reader in twelve cannot tell the red from the green.
/// </summary>
internal static class StatusStyle
{
    private static readonly StatusLook Idle = new(Color.Default, Icons.Material.Outlined.Circle, "not run", "idle");
    private static readonly StatusLook Passed = new(Color.Success, Icons.Material.Filled.CheckCircle, "passed", "pass");
    private static readonly StatusLook Failed = new(Color.Error, Icons.Material.Filled.Cancel, "failed", "fail");
    private static readonly StatusLook Skipped = new(Color.Warning, Icons.Material.Filled.RemoveCircle, "skipped", "skip");
    private static readonly StatusLook Running = new(Color.Primary, Icons.Material.Filled.PlayCircle, "running", "run");
    private static readonly StatusLook Stopped = new(Color.Default, Icons.Material.Filled.StopCircle, "stopped", "stop");

    public static StatusLook Of(TestStatus status) => status switch
    {
        TestStatus.Passed => Passed,
        TestStatus.Failed => Failed,
        TestStatus.Skipped => Skipped,
        TestStatus.Running => Running,
        TestStatus.Stopped => Stopped,
        _ => Idle,
    };
}
```

- [ ] **Step 4: Write the environment colour**

Create `src/Precept.Dashboard.Client/Theme/EnvironmentColor.cs`:

```csharp
namespace Precept.Dashboard.Client.Theme;

/// <summary>
/// Which of the palette's colours an environment takes. The colour means nothing — there is no
/// "production is red" — it only makes the same name look the same on every card, button and run,
/// so a reader notices when the target is not the one they expected.
/// </summary>
internal static class EnvironmentColor
{
    /// <summary>How many colours app.css defines, as <c>env-0</c> to <c>env-7</c>.</summary>
    public const int Slots = 8;

    /// <summary>
    /// FNV-1a over the lower-cased name. Not <see cref="string.GetHashCode()"/>: that is seeded per
    /// process, so the colour would change on every reload.
    /// </summary>
    public static int SlotOf(string name)
    {
        var hash = 2166136261;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(name.ToLowerInvariant()))
        {
            hash = unchecked((hash ^ b) * 16777619);
        }

        return (int)(hash % Slots);
    }

    public static string CssClass(string name) => $"env-{SlotOf(name)}";
}
```

- [ ] **Step 5: Run the tests to see them pass**

```bash
dotnet build Precept.slnx
dotnet run --project tests/Precept.Tests --no-build -- --precept-filter "class:*DashboardClientThemeTests*"
```

Expected: PASS, 4 tests.

- [ ] **Step 6: Write the two components**

Create `src/Precept.Dashboard.Client/Shared/StatusIcon.razor`:

```razor
@{
    var look = StatusStyle.Of(Status);
}
<MudIcon Icon="@look.Icon" Color="@look.Color" Size="Size" Title="@look.Label" />

@code {
    [Parameter, EditorRequired]
    public TestStatus Status { get; set; }

    [Parameter]
    public Size Size { get; set; } = Size.Small;
}
```

Create `src/Precept.Dashboard.Client/Shared/EnvironmentChip.razor`:

```razor
@*
    An environment by name, in its colour. Plain markup, so a list can hold hundreds of them. Nothing
    at all for a project with no environments: an empty chip would say there is one.
*@
@if (!string.IsNullOrEmpty(Name))
{
    <span class="env-chip @EnvironmentColor.CssClass(Name) @(DotOnly ? "dot-only" : null)" title="@(DotOnly ? Name : null)">
        <span class="env-dot" aria-hidden="true"></span>
        @if (DotOnly)
        {
            <span class="visually-hidden">@Name</span>
        }
        else
        {
            <span class="env-name">@Name</span>
        }
    </span>
}

@code {
    [Parameter]
    public string? Name { get; set; }

    /// <summary>Only the coloured dot, for a small button; the name stays for a screen reader and a tooltip.</summary>
    [Parameter]
    public bool DotOnly { get; set; }
}
```

In `_Imports.razor`, add in alphabetical place:

```razor
@using Precept.Dashboard.Client.Shared
```

- [ ] **Step 7: Add the palette to the stylesheet**

In `app.css`, after the view-transition rules plan 1 added (the `@media (prefers-reduced-motion: reduce) { .view.a, .view.b …` line), add:

```css
/* Environments. Eight colours with no meaning: EnvironmentColor picks one from the name, so the same
   environment looks the same wherever it is named. Chosen to read on both themes' backgrounds. */
.env-0 { --env: #7c8cff; } .env-1 { --env: #f472b6; } .env-2 { --env: #fb923c; } .env-3 { --env: #a78bfa; }
.env-4 { --env: #22d3ee; } .env-5 { --env: #facc15; } .env-6 { --env: #34d399; } .env-7 { --env: #f87171; }
.env-chip { display: inline-flex; align-items: center; gap: 6px; max-width: 100%; min-width: 0; padding: 0 8px; line-height: 20px; font-size: 12px; font-weight: 600; border-radius: 999px; color: var(--text); background: color-mix(in srgb, var(--env) 16%, transparent); border: 1px solid color-mix(in srgb, var(--env) 45%, transparent); vertical-align: middle; }
.env-chip.dot-only { padding: 0; border: 0; background: none; }
.env-dot { flex: none; width: 8px; height: 8px; border-radius: 50%; background: var(--env); }
.env-name { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.visually-hidden { position: absolute; width: 1px; height: 1px; overflow: hidden; clip-path: inset(50%); white-space: nowrap; }
```

- [ ] **Step 8: Build, run the suite, commit**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj --no-build
git add -A src/Precept.Dashboard.Client tests/Precept.Tests/DashboardClientThemeTests.cs
git commit -m "feat: one place decides what a status looks like, and an environment has a colour of its own"
```

Expected: no warnings; every test passes.

---

### Task 3: The outcome bar and the empty state

**Files:**
- Create: `src/Precept.Dashboard.Client/Shared/OutcomeSegments.cs`
- Create: `src/Precept.Dashboard.Client/Shared/OutcomeBar.razor`
- Create: `src/Precept.Dashboard.Client/Shared/EmptyState.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css`
- Test: `tests/Precept.Tests/DashboardClientThemeTests.cs`

**Interfaces:**
- Consumes: nothing from earlier tasks.
- Produces:
  - `internal sealed record OutcomeSegment(string Tone, double X, double Width)`: `Tone` is `"fail"`, `"pass"`, `"skip"` or `"idle"`; `X` and `Width` are in the bar's 0–100 units.
  - `internal static IReadOnlyList<OutcomeSegment> OutcomeSegments.Of(int passed, int failed, int skipped, int notRun = 0)`.
  - `<OutcomeBar Passed="…" Failed="…" Skipped="…" NotRun="0" ShowCounts="true" />`.
  - `<EmptyState Icon="…" Text="…">optional action</EmptyState>`.

- [ ] **Step 1: Write the failing tests**

In `tests/Precept.Tests/DashboardClientThemeTests.cs`, add the alias:

```csharp
using OutcomeSegments = client::Precept.Dashboard.Client.Shared.OutcomeSegments;
```

and these tests:

```csharp
    [Test("The outcome bar's segments fill it, failures first")]
    public void SegmentsFillTheBar()
    {
        var segments = OutcomeSegments.Of(passed: 6, failed: 2, skipped: 2);

        Check.Equal("fail,pass,skip", string.Join(",", segments.Select(s => s.Tone)), "failures lead: they are what the reader came for");
        Check.Equal(100.0, Math.Round(segments.Sum(s => s.Width), 6), "together they fill the bar");
        Check.Equal(0.0, segments[0].X, "the first starts at the left edge");
        Check.Equal(Math.Round(segments[0].Width, 6), Math.Round(segments[1].X, 6), "and each starts where the last ended");
    }

    // 1 failure in 1,000 tests is 0.1% of the bar: a tenth of a pixel on most cards, which draws nothing.
    [Test("One failure among a thousand tests can still be seen")]
    public void SmallSegmentIsVisible()
    {
        var segments = OutcomeSegments.Of(passed: 999, failed: 1, skipped: 0);

        var failed = segments.Single(s => s.Tone == "fail");
        Check.True(failed.Width >= OutcomeSegments.MinimumWidth, $"the failed segment is {failed.Width} wide");
        Check.Equal(100.0, Math.Round(segments.Sum(s => s.Width), 6), "and the bar is still exactly full");
    }

    [Test("A kind with no tests has no segment, and no tests at all have no bar")]
    public void EmptySegments()
    {
        Check.Equal("pass", string.Join(",", OutcomeSegments.Of(5, 0, 0).Select(s => s.Tone)), "only what there is");
        Check.Equal(0, OutcomeSegments.Of(0, 0, 0).Count, "nothing ran: nothing to draw");
        Check.Equal("pass,idle", string.Join(",", OutcomeSegments.Of(3, 0, 0, notRun: 7).Select(s => s.Tone)), "tests not run close the bar in grey");
        Check.Equal(0, OutcomeSegments.Of(-1, -5, 0).Count, "a count below zero is no tests, not a crash");
    }
```

- [ ] **Step 2: Run to see it fail**

```bash
dotnet build tests/Precept.Tests/Precept.Tests.csproj -v q -nologo
```

Expected: FAIL to compile, `OutcomeSegments` does not exist in `Precept.Dashboard.Client.Shared`.

- [ ] **Step 3: Write the segments**

Create `src/Precept.Dashboard.Client/Shared/OutcomeSegments.cs`:

```csharp
namespace Precept.Dashboard.Client.Shared;

/// <summary>One stretch of an outcome bar: its tone, where it starts and how wide it is, out of 100.</summary>
internal sealed record OutcomeSegment(string Tone, double X, double Width);

/// <summary>
/// Splits a run's counts into the stretches of one bar. Failures come first, and no kind that has
/// tests is drawn narrower than <see cref="MinimumWidth"/>: one failure in a thousand tests is a
/// tenth of a percent of the bar, which is nothing on screen, and it is the one the reader needs.
/// </summary>
internal static class OutcomeSegments
{
    /// <summary>The narrowest a kind with any tests is drawn, in the bar's 100 units.</summary>
    public const double MinimumWidth = 2;

    public static IReadOnlyList<OutcomeSegment> Of(int passed, int failed, int skipped, int notRun = 0)
    {
        var counts = new[] { ("fail", failed), ("pass", passed), ("skip", skipped), ("idle", notRun) }
            .Where(kind => kind.Item2 > 0)
            .ToList();
        var total = counts.Sum(kind => (double)kind.Item2);
        if (total <= 0)
        {
            return [];
        }

        // Widen what is too narrow, then take that width back from the rest in proportion, so the
        // bar stays exactly full.
        var widths = counts.Select(kind => kind.Item2 / total * 100).ToList();
        var small = widths.Select(width => width < MinimumWidth).ToList();
        var given = small.Count(isSmall => isSmall) * MinimumWidth;
        var rest = widths.Where((_, i) => !small[i]).Sum();
        var segments = new List<OutcomeSegment>(counts.Count);
        var x = 0.0;
        for (var i = 0; i < counts.Count; i++)
        {
            var width = small[i] ? MinimumWidth : widths[i] / rest * (100 - given);
            segments.Add(new OutcomeSegment(counts[i].Item1, x, width));
            x += width;
        }

        return segments;
    }
}
```

- [ ] **Step 4: Run the tests to see them pass**

```bash
dotnet build Precept.slnx
dotnet run --project tests/Precept.Tests --no-build -- --precept-filter "class:*DashboardClientThemeTests*"
```

Expected: PASS, 7 tests.

- [ ] **Step 5: Write the two components**

Create `src/Precept.Dashboard.Client/Shared/OutcomeBar.razor`:

```razor
@using System.Globalization

@*
    A run's verdict as one bar and, beneath it, the counts. Drawn in SVG because a stretch's width is
    an attribute there, and the page's components carry no style attribute.
*@
@{
    var segments = OutcomeSegments.Of(Passed, Failed, Skipped, NotRun);
}
<div class="outcome">
    <svg class="outcome-bar" viewBox="0 0 100 1" preserveAspectRatio="none" role="img" aria-label="@Summary">
        @foreach (var segment in segments)
        {
            <rect class="outcome-@segment.Tone" x="@Number(segment.X)" width="@Number(segment.Width)" height="1" />
        }
    </svg>
    @if (ShowCounts)
    {
        <div class="outcome-counts" aria-hidden="true">
            @if (Failed > 0) { <span class="failed-text">@Failed failed</span> }
            @if (Passed > 0) { <span class="passed-text">@Passed passed</span> }
            @if (Skipped > 0) { <span class="skipped-text">@Skipped skipped</span> }
            @if (NotRun > 0) { <span class="faint">@NotRun not run</span> }
        </div>
    }
</div>

@code {
    [Parameter]
    public int Passed { get; set; }

    [Parameter]
    public int Failed { get; set; }

    [Parameter]
    public int Skipped { get; set; }

    /// <summary>Tests the run did not reach, drawn in grey after the rest.</summary>
    [Parameter]
    public int NotRun { get; set; }

    [Parameter]
    public bool ShowCounts { get; set; } = true;

    // Said once, on the bar: the counts beneath repeat it for the eye and are hidden from a screen reader.
    private string Summary => string.Join(", ", new[]
    {
        Failed > 0 ? $"{Failed} failed" : null,
        Passed > 0 ? $"{Passed} passed" : null,
        Skipped > 0 ? $"{Skipped} skipped" : null,
        NotRun > 0 ? $"{NotRun} not run" : null,
    }.OfType<string>());

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
```

Create `src/Precept.Dashboard.Client/Shared/EmptyState.razor`:

```razor
@* Nothing to show here: what is missing, in one sentence, and the one thing that fixes it. *@
<div class="empty-state">
    <MudIcon Icon="@Icon" Size="Size.Large" Class="empty-state-icon" aria-hidden="true" />
    <p>@Text</p>
    @ChildContent
</div>

@code {
    [Parameter, EditorRequired]
    public string Icon { get; set; } = "";

    [Parameter, EditorRequired]
    public string Text { get; set; } = "";

    /// <summary>The action that fixes it, if there is one.</summary>
    [Parameter]
    public RenderFragment? ChildContent { get; set; }
}
```

- [ ] **Step 6: Add their rules**

In `app.css`, after the environment rules from Task 2:

```css
/* OutcomeBar: one bar for a run's verdict. The tones are the page's own status colours. */
.outcome { display: flex; flex-direction: column; gap: 6px; min-width: 0; }
.outcome-bar { display: block; width: 100%; height: 6px; border-radius: 3px; background: var(--line-2); overflow: hidden; }
.outcome-fail { fill: var(--fail); } .outcome-pass { fill: var(--pass); } .outcome-skip { fill: var(--skip); } .outcome-idle { fill: var(--idle); }
.outcome-counts { display: flex; flex-wrap: wrap; gap: 2px 12px; font-size: 12px; font-variant-numeric: tabular-nums; }
/* EmptyState */
.empty-state { display: flex; flex-direction: column; align-items: center; gap: 8px; max-width: 46em; margin: 48px auto; padding: 0 16px; text-align: center; color: var(--muted); }
.empty-state p { margin: 0; }
.empty-state-icon { opacity: .6; }
```

Check that `passed-text`, `failed-text`, `skipped-text` and `faint` are still defined in `app.css` (`grep -n "\.passed-text\|\.failed-text\|\.skipped-text\|\.faint" src/Precept.Dashboard.Client/wwwroot/css/app.css`). They are used by `Counts.razor` today, so they are.

- [ ] **Step 7: Build, run the suite, commit**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj --no-build
git add -A src/Precept.Dashboard.Client tests/Precept.Tests/DashboardClientThemeTests.cs
git commit -m "feat: a run's verdict is one bar in which a single failure can be seen"
```

Expected: no warnings; every test passes.

---

### Task 4: The run button

**Files:**
- Modify: `src/Precept.Dashboard.Client/Catalog/ProjectPage.cs` (beside `EnvironmentOf`, line 134)
- Modify: `src/Precept.Dashboard.Client/Catalog/CatalogText.cs`
- Create: `src/Precept.Dashboard.Client/Shared/RunButton.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/js/page.js:60`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css:95`
- Test: `tests/Precept.Tests/DashboardClientCatalogTests.cs`

**Interfaces:**
- Consumes: `EnvironmentChip` (Task 2). Existing `ProjectPage.EnvironmentOf(ProjectView)`, `ChooseEnvironment(string, string)`, `CanRun(ProjectView)`, `IsPending(string, string)`.
- Produces:
  - `public string ProjectPage.RunLabel(ProjectView project, string what)`: `"{what} on {environment}"`, or `what` alone for a project with no environments.
  - `public static string CatalogText.DefaultNote(string origin)`: `"default"`, or `"default, from {origin}"`.
  - `<RunButton Project="…" Label="Run all 128" Key="run-all" OnRun="…" Compact="false" />`.
  - The class `needs-connection`: a control carrying it is inert while the page is offline.

- [ ] **Step 1: Write the failing tests**

In `tests/Precept.Tests/DashboardClientCatalogTests.cs`, add these tests to the class. They use the file's existing `World()`, `Page(…)`, `RecordingChannel`, `Project`, `ProjectId` and `Facts`:

```csharp
    [Test("A run button's label names the environment the run will use")]
    public void RunLabelNamesTheEnvironment()
    {
        var (projects, _, projectRuns) = World();
        var page = Page(projects, projectRuns, new RecordingChannel(), new Toasts());

        Check.Equal("Run all 3 on local", page.RunLabel(Project, "Run all 3"), "the default, before any pick");

        page.ChooseEnvironment(ProjectId, "ci");
        Check.Equal("Run all 3 on ci", page.RunLabel(Project, "Run all 3"), "the reader's pick");

        var narrowed = Project with { Facts = Facts with { Environments = ["local"] } };
        Check.Equal("Run all 3 on local", page.RunLabel(narrowed, "Run all 3"), "a pick the project no longer offers falls back to its default, as the command does");
    }

    [Test("A project with no environments is not said to run on one")]
    public void RunLabelWithoutEnvironments()
    {
        var (projects, _, projectRuns) = World();
        var page = Page(projects, projectRuns, new RecordingChannel(), new Toasts());

        var none = Project with { Facts = Facts with { Environments = [], DefaultEnvironment = "" } };
        Check.Equal("Run all 3", page.RunLabel(none, "Run all 3"), "nothing to name");
        Check.Equal("Run all 3", page.RunLabel(Project with { Facts = null }, "Run all 3"), "nor for a project not inspected yet");
    }

    [Test("The default environment says where it comes from, unless that is only the built-in default")]
    public void DefaultNote()
    {
        Check.Equal("default", CatalogText.DefaultNote("default"), "the built-in default has no origin worth naming");
        Check.Equal("default", CatalogText.DefaultNote(""), "nor does an unknown one");
        Check.Equal("default, from PRECEPT_ENVIRONMENT", CatalogText.DefaultNote("PRECEPT_ENVIRONMENT"), "a variable is named");
    }
```

- [ ] **Step 2: Run to see it fail**

```bash
dotnet build tests/Precept.Tests/Precept.Tests.csproj -v q -nologo
```

Expected: FAIL to compile, `ProjectPage` has no `RunLabel` and `CatalogText` no `DefaultNote`.

- [ ] **Step 3: Write the two functions**

In `src/Precept.Dashboard.Client/Catalog/ProjectPage.cs`, after `ChooseEnvironment`:

```csharp
    /// <summary>
    /// What a run button says: what it runs, and on which environment. Read from
    /// <see cref="EnvironmentOf"/>, the same answer the command is built from, so the button cannot
    /// name one environment and the run use another. A project that offers none is not said to run
    /// on one.
    /// </summary>
    public string RunLabel(ProjectView project, string what) =>
        EnvironmentOf(project) is { Length: > 0 } environment ? $"{what} on {environment}" : what;
```

In `src/Precept.Dashboard.Client/Catalog/CatalogText.cs`, after `FirstLine`:

```csharp
    /// <summary>
    /// The note beside a project's default environment in the picker: where the default comes from,
    /// when that is somewhere a reader could go and change it.
    /// </summary>
    public static string DefaultNote(string origin) =>
        origin is "" or "default" ? "default" : $"default, from {origin}";
```

- [ ] **Step 4: Run the tests to see them pass**

```bash
dotnet build Precept.slnx
dotnet run --project tests/Precept.Tests --no-build -- --precept-filter "class:*DashboardClientCatalogTests*"
```

Expected: PASS, the three new tests among them, and the existing `RunAll` tests unchanged.

- [ ] **Step 5: Let a Mud button be blocked while offline**

In `src/Precept.Dashboard.Client/wwwroot/js/page.js`, change the selector (line 60) to:

```js
const offlineControls = ".btn:not(.keep-online), .icon-btn:not(.keep-online), .chip-x, .needs-connection";
```

In `src/Precept.Dashboard.Client/wwwroot/css/app.css`, change the offline rule (line 95) to:

```css
body.offline .btn:not(.keep-online), body.offline .icon-btn:not(.keep-online), body.offline .chip-x, body.offline .needs-connection { pointer-events: none; opacity: .5; }
```

A hand-written button opts out with `keep-online`; a Mud button opts in with `needs-connection`, because most of the shell's Mud buttons (tabs, theme, settings) must keep working.

- [ ] **Step 6: Write the button**

Create `src/Precept.Dashboard.Client/Shared/RunButton.razor`:

```razor
@inject ProjectPage Page

@*
    The one way to start a run. It names the environment itself, from the same answer the command is
    built from, so no caller can start a run without showing its target.
*@
@{
    var environments = Project.Facts?.Environments ?? [];
    var environment = Page.EnvironmentOf(Project);
    var busy = Page.IsPending(Project.Id, Key);
    var off = Disabled || busy || !Page.CanRun(Project);
    var says = Page.RunLabel(Project, Label);
}

@if (Compact)
{
    <MudTooltip Text="@says">
        <span class="run-compact needs-connection">
            <MudIconButton Icon="@Icons.Material.Filled.PlayArrow" Size="Size.Small" Color="Color.Primary" Disabled="off"
                           aria-label="@says" aria-busy="@Busy(busy)" OnClick="OnRun" />
            <EnvironmentChip Name="@environment" DotOnly="true" />
        </span>
    </MudTooltip>
}
else
{
    <MudButtonGroup Variant="Variant.Filled" Color="Color.Primary" DropShadow="false" Class="run-button needs-connection">
        <MudButton StartIcon="@(busy ? null : Icons.Material.Filled.PlayArrow)" Disabled="off" aria-busy="@Busy(busy)" OnClick="OnRun">
            @if (busy)
            {
                <MudProgressCircular Size="Size.Small" Indeterminate="true" Class="mr-2" aria-hidden="true" />
            }
            <span>@Label</span>
            @if (environment.Length > 0)
            {
                <span class="run-on">on</span>
                <EnvironmentChip Name="@environment" />
            }
        </MudButton>
        @* One environment is nothing to choose between. *@
        @if (environments.Count > 1)
        {
            <MudMenu Icon="@Icons.Material.Filled.ArrowDropDown" AriaLabel="Choose the environment" Dense="true"
                     AnchorOrigin="Origin.BottomRight" TransformOrigin="Origin.TopRight">
                @foreach (var name in environments)
                {
                    <MudMenuItem Icon="@Mark(name == environment)" OnClick="@(() => Page.ChooseEnvironment(Project.Id, name))">
                        <span class="env-option">
                            <EnvironmentChip Name="@name" />
                            @if (name == Project.Facts!.DefaultEnvironment)
                            {
                                <span class="faint">@CatalogText.DefaultNote(Project.Facts.DefaultEnvironmentOrigin)</span>
                            }
                        </span>
                    </MudMenuItem>
                }
            </MudMenu>
        }
    </MudButtonGroup>
}

@code {
    [Parameter, EditorRequired]
    public ProjectView Project { get; set; } = null!;

    /// <summary>What it runs: "Run all 128", "Run suite". The environment is added here, not by the caller.</summary>
    [Parameter, EditorRequired]
    public string Label { get; set; } = "";

    /// <summary>The key the click's pending run is filed under, so this button and no other shows busy.</summary>
    [Parameter, EditorRequired]
    public string Key { get; set; } = "";

    [Parameter]
    public EventCallback OnRun { get; set; }

    /// <summary>An icon with the environment's dot, for a row or a header; the label is its tooltip.</summary>
    [Parameter]
    public bool Compact { get; set; }

    /// <summary>A reason of the caller's own for the button to be off, beside the page's.</summary>
    [Parameter]
    public bool Disabled { get; set; }

    private static string Busy(bool busy) => busy ? "true" : "false";

    // One of several, so a radio mark, as in the settings menu.
    private static string Mark(bool chosen) => chosen ? Icons.Material.Filled.RadioButtonChecked : Icons.Material.Filled.RadioButtonUnchecked;
}
```

- [ ] **Step 7: Add its rules**

In `app.css`, after the `EmptyState` rules from Task 3:

```css
/* RunButton */
.run-button .mud-button-label { gap: 6px; }
.run-on { opacity: .8; font-weight: 400; }
/* On the filled button the chip sits on the accent, not on the page: its own tint would vanish there. */
.run-button .env-chip { color: inherit; background: color-mix(in srgb, currentColor 14%, transparent); border-color: color-mix(in srgb, currentColor 35%, transparent); }
.run-compact { display: inline-flex; align-items: center; gap: 2px; }
.env-option { display: inline-flex; align-items: center; gap: 8px; }
```

- [ ] **Step 8: Build, run the suite, commit**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj --no-build
git add -A src/Precept.Dashboard.Client tests/Precept.Tests/DashboardClientCatalogTests.cs
git commit -m "feat: one run button, which names the environment the run will use"
```

Expected: no warnings; every test passes. The button is first seen on screen in Task 6.

---

### Task 5: Toasts in MudBlazor's look

**Files:**
- Modify: `src/Precept.Dashboard.Client/Feedback/ToastView.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css:153-163`

**Interfaces:**
- Consumes: `Toasts` (`Click(Toast)`, `CloseAsync(Toast)`), `Toast` (`Text`, `Kind`, `Action`, `Busy`, `Leaving`), `ToastKind`. None of them changes.
- Produces: nothing new. `ToastHost.razor` and `Toasts.cs` are not touched, and the existing toast tests must pass unchanged.

- [ ] **Step 1: Draw a toast as an alert**

Replace `src/Precept.Dashboard.Client/Feedback/ToastView.razor` with:

```razor
@inject Toasts Toasts

@*
    One toast. The service decides how long it lives and what its button does; this only draws it.
    Closing and the action are this page's own buttons rather than the alert's, so a busy action can
    show its spinner and stay where it is.
*@
<MudAlert Severity="@Look" Variant="Variant.Outlined" Dense="true" Elevation="4" Class="@($"toast {(Toast.Leaving ? "leaving" : null)}")">
    <span class="toast-row">
        <span class="toast-text">@Toast.Text</span>
        @if (Toast.Action is { } action)
        {
            <MudButton Size="Size.Small" Variant="Variant.Text" Color="Color.Inherit" Class="needs-connection" Disabled="Toast.Busy"
                       aria-busy="@(Toast.Busy ? "true" : "false")" OnClick="@(() => Toasts.Click(Toast))">
                @if (Toast.Busy)
                {
                    <MudProgressCircular Size="Size.Small" Indeterminate="true" Class="mr-2" aria-hidden="true" />
                }
                @action.Label
            </MudButton>
        }
        <MudIconButton Icon="@Icons.Material.Filled.Close" Size="Size.Small" Color="Color.Inherit" aria-label="Dismiss"
                       OnClick="@(() => Toasts.CloseAsync(Toast))" />
    </span>
</MudAlert>

@code {
    [Parameter, EditorRequired]
    public Toast Toast { get; set; } = null!;

    private Severity Look => Toast.Kind switch
    {
        ToastKind.Success => Severity.Success,
        ToastKind.Error => Severity.Error,
        _ => Severity.Info,
    };
}
```

A toast's action sends a command, so it carries `needs-connection`; Dismiss does not, as before (`keep-online`).

- [ ] **Step 2: Replace the toast's own box with the alert's**

In `app.css`, the stack rules (`.toasts`, `.toast-stack`) stay. Replace the rules from `.toast {` through `.toast.leaving {` (lines 157–163: `.toast`, `.toast-text`, `.toast.success`, `.toast.error`, `.toast .btn`, `.toast .icon-btn`, `.toast.leaving`) with:

```css
/* The alert draws the box and the colour; these place it in the stack and move it in and out. An
   outlined alert is see-through, and a toast sits over the page, so it takes the surface colour. */
.toast { pointer-events: auto; max-width: 420px; background: var(--bg-1); animation: rise-in var(--fast) ease-out; transition: opacity var(--fast), transform var(--fast); }
.toast-row { display: flex; align-items: center; gap: 8px; }
.toast-text { flex: 1; min-width: 0; overflow-wrap: anywhere; }
.toast.leaving { opacity: 0; transform: translateY(4px); }
```

Then check the narrow-screen rule still applies: `grep -n "\.toast { max-width: none; }" src/Precept.Dashboard.Client/wwwroot/css/app.css` must find it inside the 900px media query.

- [ ] **Step 3: Build and run the suite**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj --no-build
```

Expected: no warnings; every test passes, the toast tests in `DashboardClientPageTests` among them, unchanged.

- [ ] **Step 4: Check it by hand**

Run the dashboard (`dotnet run --project src/Precept.Dashboard -- --no-browser`) and open the printed link.

| Check | Expected |
|---|---|
| Remove a folder in Manage folders | A green outlined toast, bottom right, "… removed from the list". It leaves by itself after five seconds, fading down. |
| Start a run from a project page | The toast with "Open live run" appears; its button opens the run. |
| Cause an error toast (stop the dashboard mid-run, restart, or run a project that cannot build) | A red toast that stays until Dismiss is pressed. |
| Dismiss | Closes the toast at once. |
| Light and dark | The toast is readable and solid on both, not see-through. |
| 375px wide | The toast spans the width with a margin, above the bottom navigation. |
| Screen reader tree (`read_page` or the browser's accessibility panel) | Errors are inside the `role="alert"` stack, the rest inside `role="status"`. |

- [ ] **Step 5: Commit**

```bash
git add -A src/Precept.Dashboard.Client
git commit -m "feat: toasts take MudBlazor's look and keep their own timing and live regions"
```

---

### Task 6: The Projects list

**Files:**
- Modify: `src/Precept.Dashboard.Client/Catalog/ProjectPage.cs`
- Modify: `src/Precept.Dashboard.Client/Catalog/CatalogText.cs`
- Modify: `src/Precept.Dashboard.Client/Catalog/ProjectsGrid.razor`
- Modify: `src/Precept.Dashboard.Client/Catalog/ProjectCard.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css:358-416`
- Test: `tests/Precept.Tests/DashboardClientCatalogTests.cs`

**Interfaces:**
- Consumes: `RunButton` (Task 4), `OutcomeBar` and `EmptyState` (Task 3), `EnvironmentChip` (Task 2). Existing: `ProjectsState.Projects`, `Note`, `Problems`, `Launch(id)`, `ArrivedAt(id)`, `Settle(id)`, `IsActive(launch)`; `ProjectPage.Search`, `Progress(launch)`, `RunAll(project)`, `Remove(id)`; `FolderCatalog.OpenAdd`, `OpenManage`, `Folders`; `Route.Project(id).ToFragment()`; `Browser.StartAnimationAt`; `IDialogService` from MudBlazor.
- Produces:
  - `public static bool ProjectPage.Matches(ProjectView project, string search)`.
  - `public static string CatalogText.LatestFacts(LastRun run, int? testCount, DateTimeOffset now)`: when, how long, and how much of the project ran. It does not name the environment; the chip does.
  - `public static int CatalogText.NotRun(LastRun run, int? testCount)`.

- [ ] **Step 1: Write the failing tests**

In `tests/Precept.Tests/DashboardClientCatalogTests.cs`, add:

```csharp
    [Test("A project is found by its name or by any part of its path, whatever the case")]
    public void ProjectSearch()
    {
        Check.True(ProjectPage.Matches(Project, "shop"), "by name");
        Check.True(ProjectPage.Matches(Project, "SHOP.TESTS"), "whatever the case");
        Check.True(ProjectPage.Matches(Project, "C:/shop"), "by its folder");
        Check.True(ProjectPage.Matches(Project, ""), "an empty search hides nothing");
        Check.True(!ProjectPage.Matches(Project, "billing"), "and not by what it does not say");
    }

    [Test("A card says when its latest run was, how long it took and how much of the project it ran")]
    public void LatestFacts()
    {
        var now = new DateTimeOffset(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);
        var run = new LastRun(Passed: 2, Failed: 1, Skipped: 0, At: now.AddHours(-2), Environment: "ci", StartedAt: now.AddHours(-2).AddSeconds(-90));

        var all = CatalogText.LatestFacts(run, testCount: 3, now);
        Check.Contains(CatalogText.Ago(run.At, now), all, "when");
        Check.Contains(CatalogText.Duration(TimeSpan.FromSeconds(90)), all, "how long");
        Check.True(!all.Contains(" of ", StringComparison.Ordinal), "a run of every test does not say '3 of 3'");
        Check.True(!all.Contains("ci", StringComparison.Ordinal), "the environment is the chip's to say, not this line's");

        Check.Contains("3 of 10 run", CatalogText.LatestFacts(run, testCount: 10, now), "a partial run says how much");
        Check.Equal(7, CatalogText.NotRun(run, 10), "and that many were not run");
        Check.Equal(0, CatalogText.NotRun(run, 3), "none, when all ran");
        Check.Equal(0, CatalogText.NotRun(run, null), "none that we know of, for a project not counted yet");
        Check.Equal(0, CatalogText.NotRun(run, 2), "and never fewer than none, when tests were removed since");

        var old = run with { StartedAt = null };
        Check.Equal(CatalogText.Ago(old.At, now), CatalogText.LatestFacts(old, 3, now), "a run saved before its start was recorded says only when");
    }
```

- [ ] **Step 2: Run to see it fail**

```bash
dotnet build tests/Precept.Tests/Precept.Tests.csproj -v q -nologo
```

Expected: FAIL to compile, `ProjectPage.Matches`, `CatalogText.LatestFacts` and `CatalogText.NotRun` do not exist.

- [ ] **Step 3: Write the three functions**

In `src/Precept.Dashboard.Client/Catalog/ProjectPage.cs`, beside the `Search` property (line 90):

```csharp
    /// <summary>Whether the Projects list shows a project for a search: by its name or any part of its path.</summary>
    public static bool Matches(ProjectView project, string search) =>
        CatalogText.NameOf(project).Contains(search, StringComparison.OrdinalIgnoreCase) ||
        project.Path.Contains(search, StringComparison.OrdinalIgnoreCase);
```

In `src/Precept.Dashboard.Client/Catalog/CatalogText.cs`, after `DefaultNote`:

```csharp
    /// <summary>
    /// A card's line about its latest run: when, how long, and how much of the project it ran. The
    /// environment is not in it: the chip beside it says that, in its colour.
    /// </summary>
    public static string LatestFacts(LastRun run, int? testCount, DateTimeOffset now)
    {
        var ran = run.Passed + run.Failed + run.Skipped;
        var facts = new List<string> { Ago(run.At, now) };
        if (run.StartedAt is { } started)
        {
            facts.Add(Duration(run.At - started));
        }

        if (testCount is { } count && ran < count)
        {
            facts.Add($"{ran} of {count} run");
        }

        return string.Join(" · ", facts);
    }

    /// <summary>How many of the project's tests its latest run did not reach; none when the project has not been counted.</summary>
    public static int NotRun(LastRun run, int? testCount) =>
        Math.Max(0, (testCount ?? 0) - (run.Passed + run.Failed + run.Skipped));
```

- [ ] **Step 4: Run the tests to see them pass**

```bash
dotnet build Precept.slnx
dotnet run --project tests/Precept.Tests --no-build -- --precept-filter "class:*DashboardClientCatalogTests*"
```

Expected: PASS, the two new tests among them.

- [ ] **Step 5: Rebuild the list**

Replace `src/Precept.Dashboard.Client/Catalog/ProjectsGrid.razor` with:

```razor
@inherits LiveComponent
@inject ProjectsState Projects
@inject ProjectPage Page
@inject FolderCatalog Folders
@inject RenderSchedule Schedule

@{
    var all = Projects.Projects.OrderBy(CatalogText.NameOf, StringComparer.OrdinalIgnoreCase).ToList();
    var search = Page.Search.Trim();
    var shown = search.Length == 0 ? all : all.Where(p => ProjectPage.Matches(p, search)).ToList();
    var now = DateTimeOffset.UtcNow;
}

<div class="projects-bar">
    <h1 class="page-title">Projects</h1>
    <MudTextField T="string" Value="@Page.Search" ValueChanged="Searched" Immediate="true" Clearable="true"
                  Placeholder="Search by name or path" Variant="Variant.Outlined" Margin="Margin.Dense"
                  Adornment="Adornment.Start" AdornmentIcon="@Icons.Material.Filled.Search" Class="projects-search"
                  aria-label="Search projects" autocomplete="off" />
    <MudButton Variant="Variant.Outlined" Class="needs-connection" OnClick="Folders.OpenManage">Manage folders · @Folders.Folders.Count</MudButton>
    <MudButton Variant="Variant.Filled" Color="Color.Primary" DropShadow="false" Class="needs-connection" StartIcon="@Icons.Material.Filled.Add" OnClick="Folders.OpenAdd">Add folder</MudButton>
</div>
<div id="projects">
    @if (Projects.Note is { } note)
    {
        <MudAlert Severity="Severity.Info" Dense="true" Class="mb-2">@note</MudAlert>
    }
    @foreach (var problem in Projects.Problems)
    {
        <MudAlert Severity="Severity.Error" Dense="true" Class="mb-2">@problem</MudAlert>
    }

    @if (all.Count == 0)
    {
        <EmptyState Icon="@Icons.Material.Outlined.FolderOpen"
                    Text="No projects yet. Add a folder that holds your test projects. Projects you run while the dashboard is open also appear here.">
            <MudButton Variant="Variant.Filled" Color="Color.Primary" DropShadow="false" Class="needs-connection" StartIcon="@Icons.Material.Filled.Add" OnClick="Folders.OpenAdd">Add a folder</MudButton>
        </EmptyState>
    }
    else if (shown.Count == 0)
    {
        <EmptyState Icon="@Icons.Material.Outlined.SearchOff" Text="@($"No project matches \"{search}\".")">
            <MudButton Variant="Variant.Text" OnClick="@(() => Searched(string.Empty))">Clear the search</MudButton>
        </EmptyState>
    }
    else
    {
        <div class="group">@(search.Length > 0 ? $"{shown.Count} of {all.Count} projects" : CatalogText.Plural(all.Count, "project"))</div>
        <div class="cards">
            @foreach (var project in shown)
            {
                <ProjectCard @key="project.Id" Project="project" Now="now" />
            }
        </div>
    }
</div>

@code {
    private void Searched(string? text)
    {
        Page.Search = text ?? string.Empty;
        Schedule.Request();
    }
}
```

The three folder buttons carry `needs-connection` because the old ones were plain `.btn`, which are blocked while the dashboard is unreachable: both dialogs talk to it. The search and "Clear the search" do not, since they only filter what the page already holds.

- [ ] **Step 6: Rebuild the card**

Replace `src/Precept.Dashboard.Client/Catalog/ProjectCard.razor` with:

```razor
@inject ProjectsState Projects
@inject ProjectPage Page
@inject Toasts Toasts
@inject BrowserPage Browser
@inject IDialogService Dialogs

@{
    var name = CatalogText.NameOf(Project);
    var launch = Projects.Launch(Project.Id);
    var active = ProjectsState.IsActive(launch);
    var busy = active || Project.State == ProjectState.Inspecting;
}

<div @ref="_card" class="@(IsNew ? "project-card new" : "project-card")">
    @* The top edge says the card is working, so the card's height never changes when it starts or stops. *@
    <div class="project-card-edge">
        @if (busy)
        {
            <MudProgressLinear Color="Color.Primary" Indeterminate="@(Fraction(launch) is null)" Value="@((Fraction(launch) ?? 0) * 100)" aria-label="@Working(launch)" />
        }
    </div>
    <div class="project-card-head">
        @* The name is the card's link, stretched over the whole card by the stylesheet: one thing to
           focus and one thing to click, with the buttons lifted above it. *@
        <a class="project-card-name" href="@Route.Project(Project.Id).ToFragment()" title="@Project.Path">@name</a>
        <span class="project-card-path">@CatalogText.ShortPath(Project.Path)</span>
        @if (Project.Facts?.PreceptVersion is { } version)
        {
            <span class="project-card-meta">Precept @version</span>
        }
    </div>
    <div class="project-card-count">
        @if (Project.TestCount is { } count)
        {
            <span class="count-number">@count.ToString("N0")</span><span class="count-label">@(count == 1 ? "test" : "tests")</span>
        }
        else
        {
            <span class="count-number unknown">—</span><span class="count-label">tests · open to count</span>
        }
    </div>
    <div class="project-card-latest">
        @if (active)
        {
            <span class="project-card-working">@Working(launch)</span>
        }
        else if (Project.State == ProjectState.Inspecting)
        {
            <span class="faint">Reading project…</span>
        }
        else if (Project.State == ProjectState.Error)
        {
            <span class="project-card-error" title="@Project.Error">Error: @CatalogText.FirstLine(Project.Error)</span>
        }
        else if (Project.LastRun is not { } last)
        {
            <span class="faint">Not run yet</span>
        }
        else
        {
            <span class="project-card-facts"><EnvironmentChip Name="@last.Environment" /><span class="faint">@CatalogText.LatestFacts(last, Project.TestCount, Now)</span></span>
            <OutcomeBar Passed="last.Passed" Failed="last.Failed" Skipped="last.Skipped" NotRun="CatalogText.NotRun(last, Project.TestCount)" />
        }
    </div>
    <div class="project-card-actions">
        <RunButton Project="Project" Label="@RunAllLabel" Key="run-all" OnRun="@(() => Page.RunAll(Project))" />
        <MudIconButton Icon="@Icons.Material.Outlined.Delete" Size="Size.Small" Class="needs-connection" aria-label="@($"Remove {name} from the list")"
                       aria-haspopup="dialog" OnClick="@(() => ConfirmRemoveAsync(name))" />
    </div>
</div>

@code {
    // How long a project that arrived while the page was open is marked new.
    private static readonly TimeSpan NewFor = TimeSpan.FromSeconds(2);

    private ElementReference _card;
    private bool _startedAnimation;

    [Parameter, EditorRequired]
    public ProjectView Project { get; set; } = null!;

    [Parameter]
    public DateTimeOffset Now { get; set; }

    private string RunAllLabel => Project.TestCount is { } count ? $"Run all {count}" : "Run all";

    private bool IsNew
    {
        get
        {
            if (Projects.ArrivedAt(Project.Id) is not { } at)
            {
                return false;
            }

            if (Now - at < NewFor)
            {
                return true;
            }

            Projects.Settle(Project.Id);
            return false;
        }
    }

    // The fade-in carries on from where it would be when the card is drawn again part-way through.
    protected override void OnAfterRender(bool firstRender)
    {
        if (!_startedAnimation && Projects.ArrivedAt(Project.Id) is { } at && Now - at < NewFor)
        {
            _startedAnimation = true;
            Browser.StartAnimationAt(_card, Now - at);
        }
    }

    private string Working(LaunchView? launch) =>
        launch is null || !ProjectsState.IsActive(launch) ? "Reading project…"
        : launch.State == LaunchState.Building ? "Building…"
        : Page.Progress(launch).Text;

    // Null sweeps the bar: a build, a read, or a run that has not said how many tests it has.
    private double? Fraction(LaunchView? launch) =>
        launch is { State: LaunchState.Running } ? Page.Progress(launch).Fraction : null;

    // Taking a project off the list loses its last run and its place on the page, so it asks first.
    private async Task ConfirmRemoveAsync(string name)
    {
        var yes = await Dialogs.ShowMessageBoxAsync("Remove this project?", $"Remove {name} from the list? Add its folder again to bring it back.", yesText: "Remove", cancelText: "Cancel");
        if (yes == true && Page.Remove(Project.Id))
        {
            Toasts.Show($"{name} removed from the list", ToastKind.Success);
        }
    }
}
```

`ProjectPage.Progress` returns a tuple `(string Text, double? Fraction)`, which is what `Working` and `Fraction` read.

- [ ] **Step 7: Replace the cards' rules**

In `app.css`, delete the old card rules: every rule from `.cards {` (line 364) through `.card .inspecting { margin-top: 4px; }` (line 416) whose selector starts with `.cards`, `.card-wrap`, `.card-head`, `.card-name`, `.card-path`, `.card-meta`, `.card-hero`, `.card-count`, `.count-number`, `.count-label`, `.card-ring`, `.ring-`, `.card-latest`, `.card-running`, `.card-reading`, `.card-error`, `.card-rows`, `.card-row`, `.row-label`, `.row-dot`, `.row-bar`, `.row-fill`, `.row-count`, `.row-pct`, `.card .inspecting`, and the `.card-wrap > .card.new` rule with its reduced-motion rule (lines 403 and 410). Keep the `@keyframes card-new` block itself (lines 404-409): the new card uses it. Also delete `.row-bar .bar-fill { fill: var(--tone); }` (line 688), `.empty .btn { margin-top: 4px; }`, `#project-search …` in the 900px media query, and `.cards { grid-template-columns: minmax(0, 1fr); }` in the same query. Keep `.card, .panel` (line 119): the locked notice and other views use it. Keep `.toolbar` and `.empty`: other views use them.

Then confirm nothing still uses what was deleted:

```bash
grep -rn "card-wrap\|card-hero\|card-ring\|card-row\|row-bar\|row-pct\|card-latest\|card-running\|card-reading\|project-search" src/Precept.Dashboard.Client --include="*.razor" --include="*.js" | grep -v "/obj/"
```

Expected: no output.

Where the old rules were, add:

```css
/* The Projects list */
.projects-bar { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
.projects-search { flex: 1 1 220px; min-width: 0; }
/* One column on a phone, as many as fit after that, and never more than four. */
.cards { display: grid; grid-template-columns: repeat(auto-fill, minmax(max(300px, (100% - 48px) / 4), 1fr)); gap: 16px; }
.project-card { position: relative; display: flex; flex-direction: column; gap: 14px; min-width: 0; padding: 0 16px 14px; background: var(--bg-1); border: 1px solid var(--line); border-radius: var(--r-card); overflow: hidden; transition: border-color var(--fast), background var(--fast), box-shadow var(--fast); }
.project-card:hover, .project-card:focus-within { border-color: var(--line-2); background: var(--bg-2); box-shadow: var(--shadow); }
/* Four pixels kept whether or not the bar is in it, so a card that starts working does not grow. */
.project-card-edge { height: 4px; margin: 0 -16px; }
.project-card-head { display: flex; flex-direction: column; gap: 2px; min-width: 0; }
.project-card-name { font-size: 15px; font-weight: 600; color: var(--text); text-decoration: none; overflow-wrap: anywhere; }
/* The link covers the card, so the whole card opens the project. */
.project-card-name::after { content: ""; position: absolute; inset: 0; }
.project-card-name:focus-visible { outline: none; }
.project-card:has(.project-card-name:focus-visible) { outline: 2px solid var(--accent); outline-offset: 2px; }
.project-card-path, .project-card-meta { font-size: 12px; color: var(--muted); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.project-card-path { font-family: var(--mono); }
.project-card-count { display: flex; align-items: baseline; gap: 8px; }
.count-number { font-size: 32px; font-weight: 600; line-height: 1; letter-spacing: -.02em; font-variant-numeric: tabular-nums; }
.count-number.unknown, .count-label { color: var(--muted); }
.count-label { font-size: 13px; }
/* A fixed floor, so a card with a run and one without are the same height in a row. */
.project-card-latest { display: flex; flex-direction: column; justify-content: center; gap: 8px; min-height: 56px; padding-top: 12px; border-top: 1px solid var(--line); }
.project-card-facts { display: flex; flex-wrap: wrap; align-items: center; gap: 4px 8px; min-width: 0; font-size: 12px; }
.project-card-working { color: var(--accent); }
.project-card-error { color: var(--fail); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
/* Above the stretched link, or a click on Run would open the project instead. */
.project-card-actions { position: relative; z-index: 1; display: flex; align-items: center; justify-content: space-between; gap: 8px; margin-top: auto; }
/* The frames are the kept @keyframes card-new. */
.project-card.new { animation: card-new 2000ms ease-out both; }
@media (prefers-reduced-motion: reduce) { .project-card.new { animation: none; box-shadow: 0 0 0 2px var(--accent); } }
```

- [ ] **Step 8: Build and run the suite**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj --no-build
```

Expected: no warnings; every test passes.

- [ ] **Step 9: Check it by hand**

Run the dashboard with a real project list and open the printed link, on the Projects tab.

| Check | Expected |
|---|---|
| 1280px, 768px, 375px wide | Four columns at most, fewer as the width shrinks, one on a phone. No card overflows; the toolbar wraps with the search on a line of its own when it must. |
| A card with a latest run | Name, path, Precept version, test count, the environment chip in its colour, when and how long, the outcome bar with counts. |
| A card whose latest run failed one test of many | The red stretch is visible at the left of the bar. |
| A card never run | "Not run yet", at the same height as its neighbours. |
| The Run button | Says "Run all N on" and the environment chip. Its arrow opens the environments, the current one marked, the default noted. Picking one changes the button's chip at once. |
| A project with one environment | The button names it and has no arrow. A project with none says only "Run all N". |
| Click Run | The run starts; the page stays on the list; the card's top edge shows progress and its line says "Building…", then "Running n / m". The run's environment on the Runs tab is the one the button named. |
| Click anywhere else on a card | The project opens, with the inward transition. |
| Keyboard | Tab reaches each card once (a ring around the whole card), then its Run button, the arrow, and Remove. Enter on the card opens it. |
| Remove | A dialog asks first. Cancel keeps the project; Remove takes it off and shows a toast. |
| Search | Typing filters at once; the count line says "n of m projects"; no match shows the empty state with "Clear the search", which restores the list. |
| No projects (use a fresh `PRECEPT_DASHBOARD_FILE`) | One centred empty state with "Add a folder". |
| A new project arriving (add a folder) | Its card is marked for two seconds. |
| Stop the dashboard | Run, the arrow, Remove and the folder buttons are greyed and do nothing; the search still filters; opening a card still works. |
| A long environment name, and one with spaces | The chip truncates with an ellipsis inside the card; nothing overflows. |
| Light and dark | Both read well; the chip on the filled Run button is legible on both. |

- [ ] **Step 10: Commit**

```bash
git add -A src/Precept.Dashboard.Client tests/Precept.Tests/DashboardClientCatalogTests.cs
git commit -m "feat: the Projects list is MudBlazor's, and a card's Run button names the environment it launches against"
```

---

## Done when

- `dotnet build Precept.slnx` has no warnings and `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj` passes.
- The by-hand tables of Task 5 and Task 6 hold in light and dark, checked against a dashboard that has at least one project with a finished run, one never run, and one run in progress. An empty dashboard does not exercise them.
- The project page, the Runs tab and the folder dialogs look and behave as they did.

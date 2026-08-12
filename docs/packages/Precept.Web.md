# Precept.Web

Browser automation for Precept, built on [Playwright](https://playwright.dev/dotnet/): per-scenario
isolation and automatic screenshot, trace and video capture on failure.

```bash
dotnet add package Precept.Web
```

```csharp
services.AddPreceptWeb();
```

```csharp
var page = await Browser.PageAsync();

await Assert.That(page).ToHaveTitleAsync(new Regex("Checkout"));
await Assert.That(page.GetByRole(AriaRole.Alert)).Not.ToBeVisibleAsync();
await Assert.That(page.GetByTestId("total"), "the basket total")
            .Within(TimeSpan.FromSeconds(10))
            .ToHaveTextAsync("£42.00");
```

Playwright's web-first assertions are mapped onto Precept's sentence, and the retrying stays
Playwright's — Precept never polls on top of it — so these need no wait in front of them. A failure
keeps Playwright's call log, which is the part that says what the page actually looked like on each
attempt.

The module needs Playwright's browsers on the machine. After the first build:

```bash
pwsh bin/Debug/net10.0/playwright.ps1 install chromium
```

---

Part of **[Precept](https://github.com/autom3tion/precept#readme)**, a .NET 10 test automation framework.
Full documentation: [assertions on a page](https://github.com/autom3tion/precept#on-a-page) ·
[page objects](https://github.com/autom3tion/precept#page-objects) ·
[installing browsers](https://github.com/autom3tion/precept#browsers) ·
[artifacts and logging](https://github.com/autom3tion/precept#artifacts-and-logging)

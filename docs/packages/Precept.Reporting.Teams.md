# Precept.Reporting.Teams

Microsoft Teams reporting for Precept: one Adaptive Card per run, posted to an incoming webhook,
listing what failed.

```bash
dotnet add package Precept.Reporting.Teams
```

```csharp
public sealed class Startup : IPreceptStartup
{
    public void ConfigureServices(IServiceCollection services, PreceptSettings settings) =>
        services.AddPreceptTeamsReporting();
}
```

```json
{
  "Reporting": {
    "Teams": {
      "NotifyOn": "Failure",
      "Title": "Checkout regression",
      "RunUrl": "https://dev.azure.com/acme/web/_build/results?buildId=4821",
      "Facts": { "Branch": "main" }
    }
  }
}
```

The webhook URL is a credential — anyone holding it can post to the channel — so supply it from CI
as `PRECEPT_REPORTING__TEAMS__WEBHOOKURL` rather than committing it. Create it from the channel's
**Workflows** connector; the payload is the Adaptive Card envelope a workflow URL expects, not the
retired Office 365 connector's `MessageCard`.

One HTTP call, after the last test, built from the summary Precept already keeps. Nothing is sent
per test: a channel does not want one message per scenario, and reporting never runs on a test's
thread in any case.

`NotifyOn` takes `Always`, `Failure` or `FailureOrFlaky` — the last of which is how a green-but-retried
run still gets noticed.

---

Part of **[Precept](https://github.com/autom3tion/precept#readme)**, a .NET 10 test automation framework.
Full documentation: [reporting](https://github.com/autom3tion/precept#reporting) ·
[configuration](https://github.com/autom3tion/precept#configuration) ·
[writing your own reporter](https://github.com/autom3tion/precept#writing-a-reporter)

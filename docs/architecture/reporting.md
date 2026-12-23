# Reporting

How results reach the reporters without holding up a test, and why a reporter meant for the pipeline stays quiet on a laptop.

## The shape of it

```mermaid
flowchart TD
    tests["<b>Tests</b><br/>many threads"]
    observers["<b>PreceptRunObservers</b>"]
    gate["<b>CreateAsync</b><br/>enabled? CI gate?"]
    dispatcher["<b>PreceptReportDispatcher</b>"]

    subgraph queues["Reporters"]
        rp["<b>ReportPortal</b>"]
        ado["<b>Azure DevOps</b>"]
        teams["<b>Teams</b>"]
    end

    links[("<b>PreceptRunLinks</b>")]

    tests --> observers
    observers -->|"once, as a run starts"| gate
    gate -->|"reporters that take part"| dispatcher
    observers -->|"each test's events"| dispatcher
    dispatcher -->|"TryWrite"| rp
    dispatcher -->|"TryWrite"| ado
    dispatcher -->|"TryWrite"| teams
    rp -->|"posts"| links
    ado -->|"posts"| links
    links -->|"read"| teams
```

The contract, `IPreceptReporter`, is in `src/Precept.Core/Reporting`. The pipeline is in `src/Precept.TestPlatform/Reporting`, and each shipped reporter is a `src/Precept.Reporting.*` project. The run's record and live feed are not reporters: [dashboard.md](dashboard.md) covers them.

[HTML and TRX reports](runner.md#html-and-trx-reports) come from the platform. They bypass the dispatcher,
so neither `Reporting:Enabled` nor the CI gate affects them.

Three rules to keep:

1. **Reporting never touches the execution path.** No test waits for a destination.
2. **The CI gate is applied before a reporter is started**, never inside it.
3. **Reporters do not wait for each other.**

## Publishing

`PreceptReportDispatcher` gives each `IPreceptReporter` a bounded channel and a pump task of its own. Publishing is one record and a `TryWrite` per reporter.

- **A hung destination delays no test and no other reporter.** Only its own backlog grows.
- **A reporter needs no locking**, because its pump calls it one event at a time.
- **The channel is `FullMode.Wait` *with* `TryWrite`, not `DropWrite`.** Both refuse to block the writer, but only that pair reports which it did. A report missing results has to be able to say so.
- **The pump keeps reading after a reporter is quarantined.** A reader that walks away lets the channel fill, and turns every later write into a phantom "dropped event".
- **The pipeline is built when a run asks for it, not in a constructor.** `PreceptRunObservers.StartReportingAsync` does it, so `--list-tests` and a discovery request open no launch and post to no channel.

### When a reporter fails

A reporter's trouble is named on the console, and never fails a test.

| What happens | What the dispatcher does |
| --- | --- |
| A constructor, `IsEnabled` or `CiOnly` throws during selection | One error is reported and reporting is off for the whole run, even for healthy reporters |
| `OnRunStartingAsync` throws | That reporter is off for the run |
| It throws later | It is off after `MaxFailures` throws |
| Its channel is full | The event is dropped, and the drops are counted and reported at the end |
| It is still sending when the run ends | All reporters share one `ShutdownTimeoutSeconds`, then what is left is abandoned |

The run's summary is the one event that is not dropped on a full channel: it waits for room, until that same deadline.

## The CI gate

The three shipped reporters default to `CiOnly`. `PreceptReportDispatcher.CreateAsync` drops them from a run where `PreceptSettings.IsContinuousIntegration` is false. `Reporting:CiOnly` overrides what every reporter says for itself.

- **A gated reporter never reaches `OnRunStartingAsync`.** So on a laptop it never throws about the API key that machine was never given.
- **That throw stays a throw.** It is the right behaviour once a run *has* established it should report, which is why the check did not move into the gate.
- **`IsContinuousIntegration` is an ordinary bound setting.** Its default is detected from the agents' own variables, so `PRECEPT_ISCONTINUOUSINTEGRATION` and an overlay both override it.
- **The framework's own tests state it**, rather than inheriting whatever the machine looks like.

## Links between reporters

**`PreceptRunLinks` is a noticeboard, not a protocol.** ReportPortal and Azure DevOps assign their ids when a launch or a run is opened, so a link to one cannot be configured. Each reporter posts what it opened, and the Teams card shows whatever is there when it is written.

Reporters run on pumps of their own, so nothing orders one opening its launch against another building its card. A reporter that waited on another one's web service would be a worse trade than a button that is very occasionally missing.

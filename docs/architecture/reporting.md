# Reporting

How results reach the reporters without holding up a test, and why a reporter meant for the pipeline stays quiet on a laptop.

## Reporting never touches the execution path

`PreceptReportDispatcher` gives each `IPreceptReporter` a bounded channel and a pump task of its own; publishing is one record and a `TryWrite` per reporter, so a hung destination delays no test and no other reporter, and a reporter is called one event at a time and therefore needs no locking. The channel is `FullMode.Wait` *with* `TryWrite` rather than `DropWrite` — both refuse to block the writer, but that pair reports which it did, and a report missing results has to be able to say so. The pump keeps reading after a reporter is quarantined, because a reader that walks away lets the channel fill and turns every later write into a phantom "dropped event". `PreceptRunObservers` builds the pipeline when `RunAsync` asks for it, not in a constructor, so `--list-tests` and a discovery request open no launch and post to no channel.

## The CI gate is applied before a reporter is started, not inside it

The three shipped reporters default to `CiOnly`, and `PreceptReportDispatcher.CreateAsync` drops them from a run where `PreceptSettings.IsContinuousIntegration` is false — so a reporter meant for the pipeline never reaches `OnRunStartingAsync` on a laptop, and therefore never throws about the API key that machine was never given. That throw is the right behaviour once a run *has* established it should report, which is why the check stayed a throw and moved nowhere. `IsContinuousIntegration` is an ordinary bound setting whose default is detected from the agents' own variables, so `PRECEPT_ISCONTINUOUSINTEGRATION` and an overlay both override it, and the framework's own tests state it rather than inheriting whatever the machine looks like.
- **`PreceptRunLinks` is a noticeboard, not a protocol.** ReportPortal and Azure DevOps assign their ids when a launch or a run is opened, so a link to one cannot be configured. Each reporter posts what it opened, and the Teams card shows whatever is there when it is written. Reporters run on pumps of their own, so nothing orders one reporter opening its launch against another building its card. A reporter that waited on another one's web service would be a worse trade than a button that is very occasionally missing.

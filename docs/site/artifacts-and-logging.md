# Artifacts and logging

`PreceptTestContext.Current` is ambient for the running test and flows across `await`. `Log(...)` lines become that test's standard output; `AttachAsync(...)` records files. `RegisterForDisposal(...)` ties a resource to the test — disposed after the after-scenario hook, so hooks can still capture diagnostics from it.

What a test logged is reported as the platform's `StandardOutputProperty`, so it reaches a TRX as `<StdOut>`, a test explorer's output pane, and every [reporter](reporting.md#reporting) — whether the test passed or failed. A failure additionally repeats the log under its message, so a failed test explains itself even where output is suppressed.

## Seeing the Gherkin steps a scenario ran

Reqnroll traces each step as it executes, and Precept routes that trace into the running test rather than to the process console. That is what puts the steps in the TRX, in a test explorer, and on a ReportPortal test item — and it is why two scenarios running in parallel no longer interleave their steps.

The console is the platform's decision, not Precept's, and it takes two flags — `Normal` output does not list passing tests at all, so there is nowhere to hang their output:

```bash
dotnet run --project tests/Acme.Tests -- --output Detailed --show-stdout All
```

```
пройдено Adding two numbers (105ms)
  Standard output
    Given a clean calculator
    -> done: CalculatorSteps.GivenACleanCalculator() (0,0s)
    When I press add
    add(50 + 70) = 120
    -> done: CalculatorSteps.WhenIPressAdd() (0,0s)
```

Anything a step logs itself lands in the right place in that sequence. Under `dotnet test` the same flags work for failing and skipped tests, but the SDK's own logger never lists passing ones, so a passing scenario's steps are only in the TRX and the reporters. Whether successful steps are traced at all stays Reqnroll's call, through `trace.traceSuccessfulSteps` in `reqnroll.json`.

Each test writes into its own directory under `ArtifactDirectory`. The directory is named after the test but deliberately kept short — Windows caps a full path at 260 characters, and past that an artifact is still written while the TRX writer's copy of it fails with "attachment not found".

Recorded files are reported to the platform as file artifacts of the test that produced them. With `--report-trx` they are copied next to the `.trx` and listed as `<ResultFile>` entries of that test's result, which is what Azure DevOps' `PublishTestResults` task uploads as attachments:

```yaml
- task: PublishTestResults@2
  inputs:
    testResultsFormat: VSTest
    testResultsFiles: '**/*.trx'
    publishRunAttachments: true
```

Precept implements the platform's `ITrxReportCapability`, so a TRX also carries the declaring class name, the test's categories as `<TestCategory>` entries, the lines it logged as `<StdOut>`, and its failure split into `<ErrorInfo><Message>` and `<StackTrace>`.

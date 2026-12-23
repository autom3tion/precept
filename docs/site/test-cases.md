# Azure DevOps test cases

If your team keeps its manual test cases in Azure DevOps, the automated scenario can report its result
to the same work item. The test case then shows its latest automated outcome, and a test plan shows
what the run covered. This needs the [Azure DevOps reporter](Precept.Reporting.AzureDevOps.md).

## Linking scenarios to Azure DevOps test cases

A scenario names its test case in its title or in a tag, so there is no separate mapping to maintain:

```gherkin
Scenario: [41207] A customer checks out with a stored card
```

```gherkin
@smoke @tc:41207
Scenario: A customer checks out with a stored card
```

Either way the result is filed against Test Case 41207. A scenario covering two
test cases names both, as `[41207][41208]` or two tags, and is reported against each. Naming one
work item in both places still files one result.

The title is read with `TestCaseTitlePattern`, a regular expression with a group named `id`, so
the convention is yours:

```json
{
  "Reporting": {
    "AzureDevOps": {
      "TestCaseTitlePattern": "^\\s*(?<id>\\d+)\\s*[:-]\\s*",
      "TestCaseTagPrefix": ""
    }
  }
}
```

Set either setting to `""` to switch that source off.

The default is `^\s*(?:\[(?<id>\d+)\]\s*)+`, which looks only at the start of the title. Keep that in a
pattern of your own. One that looks anywhere also finds ids nobody wrote, such as
`Scenario: The cart shows [3] items`. Azure DevOps rejects a whole batch of results when one of them
names a work item that is not a Test Case. When that is the last batch, the run is still marked
completed, without those results.

A test that names no work item at all
is still part of the run unless `OnlyMappedTests` says otherwise.

## Who a run belongs to

Azure DevOps shows a run's *Run by* as `Unassigned` unless it is told who ran it. It does not take
that from the token that posted the results.

Precept therefore asks the organization who the token is, and files the run and every result under that
identity: your own account from a laptop, the build service from a pipeline. It is one call at the start
of the run. A token not allowed to make it leaves the field empty rather than failing the run.

`RunBy` attributes a run to somebody else, as an identity GUID or a unique name for Azure DevOps to
resolve:

```json
{ "Reporting": { "AzureDevOps": { "RunBy": "qa@acme.com" } } }
```

This is unrelated to `BuildId`, which associates the run with a build so it appears on that build's
**Tests** tab, and nothing more.

## Running against a test plan

`TestPlanId` turns the run into a *planned* one. Azure DevOps then accepts a result only when it
names the **test point** it fills, and not just the Test Case work item. A test point is a test case in
a suite under a configuration. Precept resolves those points from the ids the scenarios already
carry, so the mapping stays in the feature files:

```json
{
  "Reporting": {
    "AzureDevOps": { "TestPlanId": 412, "TestSuiteId": 413 }
  }
}
```

`TestSuiteId` is optional. It names the branch of the plan this run is for: that suite and every
suite below it. Without it, the run covers the whole plan. This is how one static plan serves several
automated runs, each naming its own suite. A suite that groups its test cases into child suites
still gets every result.

A test case held twice in that branch, in two suites or under two configurations, is two planned
slots, and the scenario covering it is reported into each. Precept reads the points once per run, from
the plan itself, so test cases shared with other plans make no difference. Reading them is a test
API, so `Test Management (read & write)` is still the whole requirement.

A planned result also has to carry the test case's revision, and *that* is a work item read, a
scope a token filing test results does not otherwise need. Precept asks for it, takes a refusal as
the answer, and files revision 1 rather than failing the run. Azure DevOps records the number it is
given without checking it. Add `Work Items (read)` to the token for the real one. Either way the
run says which it did.

What a planned run cannot hold is a result that fills no slot. A test naming no work item, or
naming one that is not in the plan, is left out of it. That is not silent: the count and the reason
are written into the run's comment when it completes:

```
Precept run 3f2a…, 240 tests against 'staging'. 12 test(s) named no Test Case work item and were
left out of this planned run. 3 result(s) named a Test Case with no test point in plan 412.
```

Leave `TestPlanId` unset if that is not what you want. The link to the work item comes from the
result's test case, not from the plan. An unplanned run still updates each Test Case's latest automated
outcome, and it keeps the unmapped tests.

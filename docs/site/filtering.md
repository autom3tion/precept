# Filtering

Precept has two filters, and they use one expression language:

- `--precept-filter` on the command line **selects** among the tests a run has.
- The `Filter` section of `precept.json` decides **which tests the run has at all**.

## Selecting from the command line

```bash
dotnet run --project Checkout.Tests -- --precept-filter "smoke and not slow"
dotnet run --project Checkout.Tests -- --precept-filter "(@api or @web) and not @wip"
dotnet run --project Checkout.Tests -- --precept-filter "name:*checkout*"
```

> The value must not **start** with `@`. Microsoft.Testing.Platform reads a leading `@` as a
> response-file reference and looks for a file by that name. Write `"smoke and not @slow"`, or wrap
> the whole expression in parentheses.

Two more options select tests by ID. The dashboard uses both, and scripts can too.

| Option | What it does |
| --- | --- |
| `--precept-tests-file <file>` | Runs only the tests whose IDs are in the file, one ID per line. Blank lines are ignored. With `--precept-filter`, a test must match both. An ID that no test has [fails the run](#test-ids-in-a-file). |
| `--precept-list-tests-json <file>` | With `--list-tests`, also writes the listed tests to the file as JSON: each test's `id`, `name`, `suite`, `className`, `tags`, `file`, `line` and `maxAttempts`. The `id` values are what `--precept-tests-file` takes. Without `--list-tests` the option is refused. On Linux and macOS only you can read the file. |

```bash
dotnet run --project Checkout.Tests -- --list-tests --precept-list-tests-json tests.json
dotnet run --project Checkout.Tests -- --precept-tests-file ids.txt
```

A misspelled tag is not an error. `smokee` selects nothing, and `smoke and not slwo` excludes nothing.
To see what a filter selects, add `--list-tests` to the command. A [coding agent](coding-agents.md#the-mcp-server)
can ask `precept_validate_filter`, which names the terms that match no test in earlier runs.

### Test IDs in a file

An ID contains the values of its `[TestCase]` or `Examples` row, and a value can contain a line break.
Write such an ID as a JSON string, in quotes. Any ID may be written that way, so `jq` without `-r` makes
a file that is always right:

```bash
jq '.tests[].id' tests.json > ids.txt
```

An ID that no test has does not stop the others from running, but the run then exits with code 10 and names it.
Usually the test was renamed or removed, or the environment's [`Filter`](#removing-tests-from-an-environment) leaves it out.

## Removing tests from an environment

Some tests have no business running in some environments: a suite that creates and deletes
records, a pack that needs a payment sandbox, browser tests on an agent with no browsers. `[Ignore]`
is the wrong tool for that. It reports them as skipped, they still clutter the report, and they still
sit in the test explorer waiting for someone to click Run.

```json
{
  "Filter": {
    "Include": "smoke or regression",
    "Exclude": "wip or name:*PayPal* or class:*.LegacyTests"
  }
}
```

A test survives when `Include` is empty or matches it, and `Exclude` is empty or does not match it.
Anything else is removed before discovery reports anything. It is not published to the test
explorer, not reachable by `--precept-filter`, and not reachable by uid from a stale explorer tree.
When a class loses every test it had, its `[BeforeSuite]` and `[AfterSuite]` hooks never run either.

Both keys are single expressions rather than lists of tags, which is what makes them overridable.
`precept.prod.json` replaces the base filter outright, an empty string clears it, and
`PRECEPT_FILTER__EXCLUDE` overrides both from CI:

```json
{ "Filter": { "Exclude": "wip" } }
```

A JSON array could do neither: `IConfiguration` merges arrays element by element across overlays,
and an empty one clears nothing.

## The expression language

| Form | Matches |
| --- | --- |
| `smoke`, `@smoke`, `tag:smoke` | a test category |
| `name:Checkout` | the test's display name |
| `class:LegacyTests` | the declaring class, by name or full name |

Operands combine with `and`, `or`, `not` and parentheses. The `&&`, `||` and `!` spellings work
too. `not` binds tightest, then `and`, then `or`. Matching is case-insensitive throughout, and the
leading `@` on a tag is optional.

Every operand is a glob: `*` matches any run of characters and `?` matches one. A substring match is
`name:*checkout*`, and a pattern with no wildcard is an exact match. Wrap anything with spaces in
double quotes, which also protects parentheses and operator words:

```
name:"A customer checks out (with a card)"
```

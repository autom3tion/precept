# Working with a coding agent

A coding agent writes better Precept tests when it can look things up instead of guessing. There are
three things to give it:

- the [MCP server](#the-mcp-server), which answers questions about your project
- [this documentation](#the-documentation-for-an-agent), in a form an agent can read
- [an `AGENTS.md`](#an-agents.md-for-your-suite), with the rules for your suite

A suite made from a [project template](project-templates.md) already has the `.mcp.json` and the
`AGENTS.md` below.

## The MCP server

Some questions are not answered anywhere in a project's own files. Which environment will this run
use? Why did a green build find no tests? What does this filter select? The
[MCP server](Precept.Mcp.md) answers them by looking at the project, and it explains each module from
the real code.

Put this in a file called `.mcp.json` at the root of the repository:

```json
{
  "mcpServers": {
    "precept": {
      "type": "stdio",
      "command": "dnx",
      "args": ["Precept.Mcp", "--yes"]
    }
  }
}
```

The agent asks, and the server answers from four places:

```mermaid
flowchart TD
    accTitle: The MCP server answers a coding agent from Precept itself, the project, its run records and the built assembly
    agent["<b>Coding agent</b>"]
    server["<b>Precept.Mcp</b><br/>only reads"]
    framework[("<b>Precept itself</b><br/>modules, settings")]
    project[("<b>Your project</b><br/>its files")]
    records[("<b>Run records</b><br/>what failed")]
    build[("<b>Built assembly</b><br/>step definitions")]

    agent --> server
    server --> framework
    server --> project
    server --> records
    server --> build
```

After a run, `precept_read_results` tells the agent which tests failed, where, and with what message,
and gives one test's log and stack trace on request. It also says when the run failed outside its
tests, for example in an `[AfterSuite]` hook. It reads the [run record](artifacts-and-logging.md#the-run-record)
that every local run leaves, so it also sees a run you started from an IDE or the dashboard. A test's
log becomes part of the conversation, so do not log a password or a token.

For a browser test that left a [Playwright trace](browser-recordings.md), the answer about that test
also has the commands that read the trace as text. See [Browser tests](#browser-tests).

With `compareTo`, the same tool compares two runs. `previous` is the run before, and a run's ID names
any other that is still on disk. The answer separates tests that are newly failing, still failing and
fixed from those that did not run this time, which an agent could otherwise take for fixed. It warns
when the two runs used different environments or when one did not finish.

`precept_validate_filter` checks a filter before it is used. Given the project as well, it lists the
tests from earlier runs that the filter matches, and names a term that matches none, which is usually
a misspelled tag.

In a Gherkin suite, `precept_find_steps` tells the agent whether a sentence already has a step
definition, so that it does not write a second one. It answers with the method and its source line, or
with the definitions that are worded most like it. Without a sentence it lists every definition and
checks the feature files for steps that are undefined, ambiguous or outside their scope. It reads the
built assembly, so build the project first. Two things it cannot see are a definition the project
registers in code, and the sentence of an attribute of your own that derives from `[Given]`.

Nothing has to be installed first. The server only reads. It reports what it finds with the edit that
would fix it, and leaves the edit to you or your agent.

## Browser tests

A failed browser test leaves a Playwright trace. Playwright can print it as text, so an agent can
see each action, the failed requests, and the page as it was when the locator found nothing. Ask
`precept_read_results` for the test by name, and it gives the commands for your project. They run the
Playwright that the build put beside the test app, so nothing has to be installed. They need
Playwright 1.61 or newer.

A trace can hold cookies, tokens and passwords that the test typed. An agent that reads a trace
reads those too, so use test accounts.

To find a locator for a page that has no test yet, the agent needs a browser of its own. Precept's
server does not drive one. Playwright has [a command line](https://playwright.dev/dotnet/docs/getting-started-cli)
and [an MCP server](https://playwright.dev/docs/getting-started-mcp) for that:

| The question | What answers it |
| --- | --- |
| How is this suite set up, and what did the run do? | Precept's MCP server |
| Why did this browser test fail? | The trace, with the commands from `precept_read_results` |
| What is on this page now? | Playwright's command line or MCP server |

## The documentation, for an agent

[`llms.txt`](https://autom3tion.github.io/precept-docs/llms.txt) lists every page of this site with a
line about what it answers. Each page is also published as plain Markdown: replace `.html` with `.md`
in its address.

## An `AGENTS.md` for your suite

Most coding agents read a file called `AGENTS.md` at the root of the repository. This one covers what
an agent most often gets wrong in a Precept suite. Copy it, and add what is special about yours.

```markdown
# Tests

This suite runs on Precept, a .NET 10 test framework. Its documentation, for agents:
https://autom3tion.github.io/precept-docs/llms.txt

- Before writing a test, read `precept.json`, the `IPreceptStartup` class and one test in the same
  area. Match what is there: C# or Gherkin, page objects or screenplay, the tags in use.
- Look an API up, do not guess it: ask the `precept` MCP server (`precept_explain_module`) or read
  the documentation.
- Make every test `async Task` and await every assertion: `await Assert.That(x).ToBeEqualAsync(y)`.
  Without the `await` the test passes whatever the value is.
- For something that takes time, use `await Assert.Eventually(() => …)`. Never add a sleep.
- Reach the system through `Rest`, `Browser`, `Db`, `TestData` and `Rpc`. Do not construct a client,
  browser or connection.
- List tests with `dotnet run --project <dir> -- --list-tests`. Run some of them with
  `--precept-filter "smoke and not wip"`. A filter must not start with `@`.
- Before writing a Gherkin step or its definition, build, and look the sentence up with
  `precept_find_steps`. Use an existing step when it means the same.
- If a run needs credentials, call `precept_explain_secrets` and use the command it gives. Do not
  open the file and do not ask for the values.
- After a run, call `precept_read_results` for what failed, and again with a test's name for its log.
- After a fix, run the suite again and call `precept_read_results` with `compareTo: "previous"`. A test
  that did not run is not fixed.
- When a test fails, find the cause. Do not hide it with a retry, a longer timeout, less
  parallelism or a changed expected value. Report a product bug as one.
- Finish by running what you changed, and report the result as it was.
```

If the repository already has a `CLAUDE.md`, Claude Code reads that file instead. Add a line with
`@AGENTS.md` to it, and both are read.

## Running with secrets

An agent's shell usually has none of the variables your IDE sets, so a suite that needs credentials
fails when the agent runs it. Keep them in one of two places: under
[Variables in the dashboard](dashboard-variables.md#run-variables), or in a `.runsettings` or `.env` file beside
the project or the solution, outside source control. `precept_explain_secrets` finds what an
environment needs and gives the agent a command that passes it to the run with
[`--precept-variables`](environment-variables.md#variables-from-a-file).

It looks in the dashboard first. When a file for the same environment holds a variable the dashboard
does not, the agent asks you which to use. It also asks when it is not clear which environment a file
is for.

The tool returns names and never values. The `AGENTS.md` above tells the agent not to open the file.
That is guidance and not a barrier: an agent that can run commands can read any file you can.

The Precept Test Explorer for VS Code keeps its variables where only it can read them. Export them
from there as a `.runsettings` or `.env` file.

## GitHub Copilot

Where Copilot looks for the MCP server depends on where you use it:

| Copilot in | MCP server |
| --- | --- |
| The command line | The `.mcp.json` above. |
| VS Code | The `.mcp.json` above in current versions. If the server does not show up, put it in `.vscode/mcp.json`, where the first key is `servers` instead of `mcpServers`. |
| The cloud agent on GitHub | Paste the JSON above into the repository's settings, under **Copilot**, **MCP servers**, and add `"tools": ["*"]` to the `precept` entry. |

In VS Code, Copilot reads `AGENTS.md` by itself. If it seems to ignore the file, turn on the setting
`chat.useAgentsMdFile`.

## Keeping them in step

The MCP server answers from its own copy of Precept, and every answer names the version. When it
differs from the version your project references, trust the project: that is the code the agent
compiles against. [`Precept.Mcp`](Precept.Mcp.md#which-precept-is-answering) shows how to pin the
server to one version.

Precept used to publish a set of skills for agents as well. They are retired, and their content is on
these pages: [migrating](migrating.md), [upgrading](upgrading.md) and
[what to check when a run goes wrong](running.md#when-something-goes-wrong). You can delete any
installed `precept-*` skill folders, and the `precept.agent.md` and `precept.instructions.md` files
under `.github`.

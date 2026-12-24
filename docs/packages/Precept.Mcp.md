# Precept.Mcp

An [MCP](https://modelcontextprotocol.io) server that lets a coding agent inspect a Precept test
project. It answers the questions Precept cannot answer for itself at runtime: why a green build
found no tests, which of five sources decided the environment, why raising `MaxParallelism` changed
nothing, what a filter expression will select, and how the suite's test data is meant to be
written. After a run, it says which tests failed and why.

This is a **tool**, not a library. Nothing in your test code references it.

[Working with a coding agent](https://autom3tion.github.io/precept-docs/coding-agents.html) has what
else to give an agent: the documentation in a form it can read, and an `AGENTS.md` to copy.

```bash
dotnet tool install --global Precept.Mcp
```

Then point an MCP client at it. Checked into the repository as `.mcp.json`, this is picked up by
Claude Code and other clients that read that file:

```json
{
  "mcpServers": {
    "precept": {
      "command": "precept-mcp"
    }
  }
}
```

To skip the install entirely, use `"command": "dnx"` with `"args": ["Precept.Mcp", "--yes"]`. The
package is then fetched and run on demand.

## What it does

| Tool | Answers |
| --- | --- |
| `precept_diagnose_project` | Feature files that generate no code-behind, duplicate scenarios from a stray `.feature` under `bin`, settings or test data files that never reach the test binary, `dotnet test` pointed at the wrong runner, a `.runsettings` file whose settings are not applied, an environment with no overlay, a reporter the CI gate will drop. |
| `precept_explain_environment` | Which of the five sources decided the environment, and which `precept.{environment}.json` that loads. |
| `precept_explain_secrets` | Where the secrets for an environment are kept, in the dashboard or in a `.runsettings` or `.env` file, and the command that runs the suite with them. Variable names only, never values. |
| `precept_explain_parallelism` | The effective width of a run, and why a higher `MaxParallelism` may schedule nothing extra. |
| `precept_explain_failure` | Maps an error message or symptom onto its known cause, and says so when it matches none: an ordinary test failure gets no framework explanation. |
| `precept_read_results` | What the newest run did: its failures with message, source line and files, or one test's whole stack trace and log, with the commands that read its Playwright trace as text. It says when a run crashed, is still going, or is older than the last build. With `compareTo`, what changed since another run: newly failing, still failing, fixed, or not run this time. |
| `precept_find_steps` | Which step definition a Gherkin sentence is bound to, with its method and source line, or the closest ones when there is none. Without a sentence, every definition, and the steps in the feature files that have none, are ambiguous or do not fit. |
| `precept_explain_module` | What a module is for, its registration, its entry point and settings section with the real defaults, the assertions it adds, and which modules the project already references, registers and configures. |
| `precept_explain_testdata` | How `Precept.TestData` is used: files and overlays, `{{token}}` generators, the type-to-set convention, factories and pools, plus what the project already has and whether its data files reach the output directory. |
| `precept_validate_filter` | Parses a filter with the runner's own parser, and catches the leading `@` that the test platform reads as a response file. Given the project, says which recorded tests the filter matches and which of its terms match none, such as a misspelled tag. |

Every check of the project targets one of Precept's *silent* failure modes, where the build is green, the run is
green, and the answer is quietly wrong. The explanations cover the conventions and precedence rules
that are nowhere in the project's own source, which is what an agent otherwise guesses at.

The server is read-only. It reports each finding with the edit that would fix it and leaves the
edit to you.

## Which Precept is answering

The server references every Precept package and reads its answers out of those assemblies:
settings sections with their real defaults, the assertions each module adds, the test data naming
convention, and which `{{token}}` names are built in.

A tool package bundles its dependencies, so the server answers from *its* version of Precept, not
necessarily the project's. A global install is one version for the whole machine, so it can answer
a second repository with the first one's rules. Every answer names the version behind it, and
`precept_diagnose_project` reports `PMCP008` when the two are far enough apart to disagree. To pin
the server to a project, run it per invocation:

```json
{
  "mcpServers": {
    "precept": { "command": "dnx", "args": ["Precept.Mcp@0.16.0", "--yes"] }
  }
}
```

---

Part of **[Precept](https://autom3tion.github.io/precept-docs/)**, a .NET 10 test framework built on Microsoft.Testing.Platform.
Full documentation: [working with a coding agent](https://autom3tion.github.io/precept-docs/coding-agents.html#working-with-a-coding-agent) ·
[configuration](https://autom3tion.github.io/precept-docs/configuration.html#configuration) ·
[environments](https://autom3tion.github.io/precept-docs/environments.html#environments) ·
[execution model](https://autom3tion.github.io/precept-docs/execution-model.html#execution-model) ·
[filtering](https://autom3tion.github.io/precept-docs/filtering.html#filtering) ·
[reporting](https://autom3tion.github.io/precept-docs/reporting.html#reporting)

# Working with a coding agent

Precept ships two things for a coding agent that writes tests in your project:

- The [MCP server](Precept.Mcp.md) answers questions the project cannot answer for itself: which
  environment a run will use, why a green build found no tests, what a filter selects.
- The **skills** are the workflows: the steps to add a test, debug a run, migrate a suite, upgrade
  Precept and set up a pipeline. Each is one task, not one module — the API itself the agent reads
  from the MCP server and these pages. A Copilot agent and an instructions file come with them.

The skills are published as [autom3tion/precept-skills](https://github.com/autom3tion/precept-skills)
in the [Agent Skills](https://agentskills.io) format, which GitHub Copilot, Claude Code, Cursor and
other agents that read `SKILL.md` files understand:

```bash
npx skills add autom3tion/precept-skills
```

| Skill | The agent loads it when |
| --- | --- |
| `precept-writing-tests` | Adding or changing a test, a Gherkin step, or the setting or registration it needs. See [Writing tests](writing-tests.md) and [Assertions](assertions.md). |
| `precept-debugging-runs` | A run fails, finds no tests, lists them twice or ignores a setting. See [Running](running.md). |
| `precept-migrating` | Moving a suite in from NUnit, xUnit, MSTest, SpecFlow, FluentAssertions, Selenium or RestSharp. |
| `precept-upgrading` | Moving the suite to a newer Precept. See [Upgrading](installing.md#upgrading). |
| `precept-pipelines` | Running the suite on Azure Pipelines with the shipped [pipeline and job template](azure-devops.md). |

The installer only adds. After an update that removes a skill, delete the `precept-*` folders that
are no longer in the published set.

## Running with secrets

An agent's shell usually has none of the variables your IDE sets, so a suite that needs credentials
fails when the agent runs it. Keep them in one of two places: under
[Variables in the dashboard](dashboard.md#run-variables), or in a `.runsettings` or `.env` file beside
the project or the solution, outside source control. `precept_explain_secrets` finds what an
environment needs and gives the agent a command that passes it to the run with
[`--precept-variables`](environment-variables.md#variables-from-a-file).

It looks in the dashboard first. When a file for the same environment holds a variable the dashboard
does not, the agent asks you which to use. It also asks when it is not clear which environment a file
is for.

The tool returns names and never values. The skills tell the agent not to open the file. That is guidance and not a
barrier: an agent that can run commands can read any file you can.

The Precept Test Explorer for VS Code keeps its variables where only it can read them. Export them
from there as a `.runsettings` or `.env` file.

## GitHub Copilot

Copy `.github/agents` and `.github/instructions` from the published repository into your own
`.github/` folder, and put the skills under `.github/skills/`. The installer above already puts them
there for Copilot.

The **Precept** agent declares the MCP server itself, launched with `dnx Precept.Mcp`, so a project
that adopts the agent needs no separate MCP configuration. The agent loads the skill for the task,
follows its steps, and finishes by running what it changed.

## Keeping them in step

The skills name Precept's API: the entry points, the assertions, the settings keys. They are versioned with Precept. The published README says which
Precept version it describes, and every release republishes them.

Use the version your project references. If the MCP server reports a different version, trust the
project's: that is the code the agent will compile against.

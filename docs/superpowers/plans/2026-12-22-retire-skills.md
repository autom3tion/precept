# Retire the Skills Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The five skills and everything that publishes them are gone, and every fact they or `CLAUDE.md` held can be found in the documentation, in `docs/architecture/` or in `AGENTS.md`.

**Architecture:** Content moves first and removal comes last, so no commit has a gap. Contributor notes move word for word out of `.claude/CLAUDE.md`. The docs builder publishes a Markdown copy of each page and an `llms.txt` that lists them.

**Tech Stack:** Markdown, C# (`eng/DocsBuilder`, Markdig), GitHub Actions.

**Spec:** `docs/superpowers/specs/2026-12-22-road-to-1.0-design.md`, part 4

## Global Constraints

- Every page address and heading id that exists today keeps working. nuget.org pages of released versions link to them.
- No public API changes. No behaviour of a package changes. The templates and the sample are not touched.
- Architecture notes move word for word. The only words that change are links, and references to things this part removes.
- Every API name, setting, command and error text written into a page is checked against the source, not copied on trust from a skill.
- Documentation is plain and written for people. A fact lives on one page, and other pages link to it.
- Work happens on `feat/release_10`, with `docs:` and `chore:` commits. Nothing is pushed.
- Do not put a literal `Precept.Mcp` version pin in this file: `eng/set-version.sh` stamps every `.md` under `docs/`.

## Review Focus

- A quirk in `CLAUDE.md` that ends up in no file, or is shortened on the way.
- An agent that used to get every architecture note at start now gets only `AGENTS.md`. It has to be told which file to read before changing which area.
- A code sample containing something that looks like a link, a heading or a `{#id}`: the Markdown copy must leave fenced blocks exactly as written.
- The migration table is copied by people into real suites. A wrong name there does not compile, and a wrong count (`[Retry]`) changes behaviour silently.
- After the removal, a workflow that still names a deleted action fails the release, and only on `main`.

## Where the skills' content goes

"Covered" means the page says it today. "Add" is work in this plan.

| Skill content | New home |
| --- | --- |
| **Debugging**: rerun one test with full output | Add: `running.md`, new section "When something goes wrong" |
| Debugging: symptom table | Add: same section, one row per symptom, linking to the page that owns it. Covered elsewhere already: `global.json` (`installing.md`), retries and timeouts (`execution-model.md`), strict discovery (`writing-tests.md`), a throwing `BeforeRunAsync` (`startup.md`), CI-only reporters (`reporting.md`), unread sections (`configuration.md`), pipeline rows (`azure-devops.md`) |
| Debugging: never fix with a sleep, a retry or a wider timeout; do not lower `MaxParallelism` for one class; do not change the expected value to match the product | Add: the consumer `AGENTS.md` on `coding-agents.md` |
| **Migrating**: steps and mapping table | Add: new page `migrating.md` |
| **Upgrading**: the three checks, `PMCP008`, stale `.feature.cs` | Moves from `installing.md` to new page `upgrading.md` |
| Upgrading: commands that show installed and published versions, bump in one place, "a renamed type looks like a removed one", where a change hides | Add: `upgrading.md` |
| **Pipelines**: files, steps, secrets, exit codes, timeouts, symptoms | Covered: `azure-devops.md` |
| Pipelines: prove the pipeline with one run that has a deliberately failing test | Add: `azure-devops.md`, "Before the first run" |
| **Writing tests**: attributes, hooks, assertions, context, retries, settings | Covered: `writing-tests.md`, `assertions.md`, `artifacts-and-logging.md`, `configuration.md`, `startup.md` |
| Writing tests: a Gherkin tag becomes a category; `*.feature.cs` is generated and never edited or committed | Add: `writing-tests.md`, "Gherkin" |
| Writing tests: match an existing test, prove it with `--list-tests` and a filtered run | Add: the consumer `AGENTS.md` |
| Copilot agent and instructions file | Replaced by the consumer `AGENTS.md` and the MCP server |
| `contributing.instructions.md` | Covered: every line is in `CLAUDE.md` today and moves with it |

Errors in the skills, corrected on the way:

- The migration table says NUnit's `[Category]` has the same name in Precept. It is `[TestCategory]`.
- `ToThrowAsync` exists only for a `Func<Task>`, so a synchronous call has to be wrapped in one. The table does not say so.

## Where `CLAUDE.md` goes

| Section today | New home |
| --- | --- |
| Commands | `AGENTS.md` |
| "Things that bite" | `docs/architecture/building-and-testing.md` in full; one line each in `AGENTS.md` |
| Architecture: pipeline diagram, what each project is | `docs/architecture/README.md`, which also lists the other files |
| Where the container is built · Two filters · What `PreceptTestFramework` is · Scheduling · Source location | `runner.md` |
| Reporting never touches the execution path · The CI gate | `reporting.md` |
| The run record · The dashboard reaches a run · History · The feed · The page's key | `dashboard.md` |
| Reqnroll's step trace · Packaging of the Reqnroll integration · `Update` on an item · Configured from `precept.json` | `reqnroll.md` |
| Environment selection · The JSON schema | `settings.md` |
| Assertions | `assertions.md` |
| The MCP server | `mcp-server.md` |
| Conventions | `conventions.md` |
| Testing the framework | `building-and-testing.md` |
| Releasing | `releasing.md` |
| The documentation site | `documentation-site.md` |

One note is not moved, because it describes what this part deletes: "The agent guidance under `.github/` is published the same way".

---

### Task 1: Move the architecture notes

**Files:**
- Create: `docs/architecture/` with `README.md`, `runner.md`, `reporting.md`, `dashboard.md`, `reqnroll.md`, `settings.md`, `assertions.md`, `mcp-server.md`, `conventions.md`, `building-and-testing.md`, `releasing.md`, `documentation-site.md`
- Create: `AGENTS.md`
- Modify: `.claude/CLAUDE.md`, `CONTRIBUTING.md`, `README.md` ("Working in this repository")

**Interfaces:**
- Produces: the architecture files later tasks update; `AGENTS.md`, which Task 5 checks for skill references.

- [ ] **Step 1: Save the old file** to the plan's workspace: `git show HEAD:.claude/CLAUDE.md > <workspace>/old-claude.md`.
- [ ] **Step 2: Write the check** in the workspace (not committed). It splits the old file into sentences outside code fences, normalises whitespace, link targets and bullet or heading marks, and prints every sentence found in none of `AGENTS.md` and `docs/architecture/*.md`. Run it now. Expected: it prints nearly everything.
- [ ] **Step 3: Create the files.** Each note's bold lead becomes a `##` heading, and the text beneath is unchanged. A file starts with one sentence saying what it covers. Links to source files are relative and resolve on GitHub.
- [ ] **Step 4: Write `AGENTS.md`**, about a page:
  1. What Precept is, in two sentences, including that it is made for end-to-end testing.
  2. The commands block and the "running a subset" block from `CLAUDE.md`.
  3. The traps, one line each, linking to `building-and-testing.md`.
  4. The rules that apply to any change: update the docs page that owns a behaviour; never bump a version by hand; the pull request title decides the release, and `major:` or `release:` publishes the next major; package versions go in `Directory.Packages.props`; usings go in `GlobalUsings.cs`; the framework's tests assert with `Check`; comments say why.
  5. "Read before you change": a table from area (source folder) to architecture file, headed by the instruction to read that file first.
- [ ] **Step 5: Replace `.claude/CLAUDE.md`** with the single line `@../AGENTS.md`.
- [ ] **Step 6: Point the others at the new files.** `CONTRIBUTING.md` links to `docs/architecture/README.md` where it named `.claude/CLAUDE.md`, and its sentence calling `README.md` the complete documentation names `docs/site` instead. `README.md` gets one line under "Working in this repository".
- [ ] **Step 7: Run the check.** Expected: it prints only the skills note and the opening lines of `CLAUDE.md` about the file itself. Any other sentence goes back in.
- [ ] **Step 8: Check the import and the stamping.** `eng/set-version.sh --check` passes. Every relative link in `AGENTS.md`, `CONTRIBUTING.md` and `docs/architecture/` points at a file that exists.
- [ ] **Step 9: Commit** `docs: move the architecture notes to docs/architecture and add AGENTS.md`

### Task 2: Migrating and Upgrading pages

**Files:**
- Create: `docs/site/migrating.md`, `docs/site/upgrading.md`
- Modify: `docs/site/nav.json` ("Getting started": `migrating.md` after `project-templates.md`, `upgrading.md` last), `docs/site/installing.md`, `docs/site/release-notes.md` (authored part only), `README.md` (page list)

- [ ] **Step 1: Write `migrating.md`**, "Migrating to Precept", for a person rather than an agent. Sections: Before you start (list the old suite's tests and keep the list); Set up the project first; Move one class at a time; Replace waits with assertions; Decide what may run in parallel; Move the configuration; Check nothing was lost. Then the mapping, as one table for each source: NUnit, xUnit, MSTest, SpecFlow, FluentAssertions, Selenium, Playwright's own test packages, RestSharp and `HttpClient`, configuration files. Apply the two corrections above.
- [ ] **Step 2: Compile the right-hand column.** A scratch project outside the repository references `Precept.TestPlatform`, `Precept.Api` and `Precept.Web` by project and uses every Precept type, attribute and member the tables name. Expected: it builds with no error. Fix the page, not the scratch project, when a name is wrong.
- [ ] **Step 3: Write `upgrading.md`** from the "Upgrading" section of `installing.md` plus the additions in the map. The tooling block keeps `dotnet tool update --global Precept.Mcp` and loses the `npx skills` line.
- [ ] **Step 4: Shorten `installing.md`.** "Upgrading" keeps its heading, because `installing.html#upgrading` is linked from outside, with two sentences and a link. The MCP section no longer mentions skills or a Copilot agent.
- [ ] **Step 5: Build the site.** Run: `dotnet run --project eng/DocsBuilder`. Expected: exit 0 and no `[docs]` problem line.
- [ ] **Step 6: Commit** `docs: add pages for migrating to Precept and upgrading it`

### Task 3: What the existing pages lack

**Files:**
- Modify: `docs/site/running.md`, `docs/site/writing-tests.md`, `docs/site/azure-devops.md`

- [ ] **Step 1: `running.md`, "When something goes wrong"**: the command that reruns one test with its full output, where screenshots and traces are, then the symptom table. A row gives the symptom, the cause in a sentence and a link.
- [ ] **Step 2: `writing-tests.md`, "Gherkin"**: `@smoke` on a scenario is the category `smoke`; `*.feature.cs` is generated, so it is neither edited nor committed.
- [ ] **Step 3: `azure-devops.md`, "Before the first run"**: prove the pipeline once with a failing test, and look for a red job, the published TRX and its attachments.
- [ ] **Step 4: Go through the map row by row.** For each "Covered", open the page and find the sentence. A fact that is missing is added to the page that owns it and noted in the ledger.
- [ ] **Step 5: Build the site** as in Task 2. Expected: exit 0. **Commit** `docs: say what to check when a run goes wrong`

### Task 4: `llms.txt` and Markdown copies

**Files:**
- Create: `eng/DocsBuilder/MarkdownCopy.cs`, `eng/DocsBuilder/LlmsIndex.cs`, `eng/DocsBuilder/AssemblyInfo.cs` (`InternalsVisibleTo("Precept.Tests")`)
- Modify: `eng/DocsBuilder/SiteBuilder.cs`, `eng/DocsBuilder/theme/page.html`, `docs/site/nav.json`, `docs/architecture/documentation-site.md`
- Modify: `tests/Precept.Tests/Precept.Tests.csproj` (project reference)
- Test: `tests/Precept.Tests/DocsBuilderTests.cs`

**Interfaces:**
- Produces: `static string MarkdownCopy.Create(string markdown, string baseUrl)`
- Produces: `static string LlmsIndex.Create(Nav nav, IReadOnlyList<Page> pages)`
- `Nav` gains `IReadOnlyDictionary<string, string> Summaries`, keyed by file name (`running.md`, `Precept.Web.md`), one plain sentence each.

Summaries are written by hand in `nav.json`. Taking a page's first sentence was tried on all pages, and it fails for several: `running.md` and `assertions.md` open with code, and `reporting.md` opens with "A TRX is a file on the agent."

- [ ] **Step 1: Write the failing tests**
  - `CopyLinksToMarkdown`: `[a](https://autom3tion.github.io/precept-docs/filtering.html#x)` becomes `[a](https://autom3tion.github.io/precept-docs/filtering.md#x)`; `href="installing.html"` becomes `href="installing.md"`; `[b](filtering.md)`, `[c](azure-pipelines.yml)` and `[d](https://example.com/page.html)` are unchanged.
  - `CopyDropsWhatOnlyTheBuilderReads`: `## 0.16.0 {#v0-16-0}` becomes `## 0.16.0`, and the `<!-- generated: … -->` lines are gone.
  - `CopyLeavesCodeAlone`: a fenced block holding all of the above comes out byte for byte the same.
  - `IndexListsEveryPageUnderItsGroup`: for two groups, the text is `# Precept`, `> <tagline>`, then `## <group>` with `- [<title>](<baseUrl>/<slug>.md): <summary>` in the order of `nav.json`.
  - `BuildWritesACopyOfEachPage`: a two-page site in a temporary folder gives `<slug>.html`, `<slug>.md` and `llms.txt`, and returns 0.
  - `APageWithoutASummaryFailsTheBuild`: the same site with one summary missing returns 1, and the problem names the file. So does a summary for a page that is not listed.
- [ ] **Step 2: Run them.** Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DocsBuilderTests/*"`. Expected: they do not compile, then fail once the signatures exist.
- [ ] **Step 3: Implement**, with a line-by-line pass that tracks fences. `page.html` gets `<link rel="alternate" type="text/markdown" href="{{slug}}.md">` in its head.
- [ ] **Step 4: Write a summary for every page** in `nav.json`, the two new ones included.
- [ ] **Step 5: Run the tests, then build the real site.** Expected: tests pass; exit 0; `artifacts/site` has as many `.md` as page `.html` files; every address in `llms.txt` has its file; no `.md` holds `{#` or a precept-docs `.html` link outside a code block.
- [ ] **Step 6: Record it** in `documentation-site.md`: what is generated, and that a page without a summary fails the build.
- [ ] **Step 7: Commit** `docs: publish llms.txt and a Markdown copy of every page`

### Task 5: Rewrite `coding-agents.md`, then remove the skills

**Files:**
- Modify: `docs/site/coding-agents.md`, `docs/packages/Precept.Mcp.md`, `README.md`, `.github/workflows/release-on-merge.yml`
- Delete: `.github/skills/`, `.github/agents/`, `.github/instructions/`, `eng/skills/`, `.github/actions/publish-skills/`, `.github/workflows/skills.yml`

- [ ] **Step 1: Rewrite `coding-agents.md`.** Order: the MCP server and what to ask it; `llms.txt` and the `.md` address of any page; the `AGENTS.md` below; "Running with secrets"; "GitHub Copilot"; "Keeping them in step". The title and those three headings stay, because they are linked from outside. "Running with secrets" keeps its content without the skills. "GitHub Copilot" says how to add the MCP server, checked against GitHub's and VS Code's current documentation. One sentence says the skills were retired and that installed `precept-*` folders can be deleted.

  The text a consumer pastes:

  ```markdown
  # Tests

  This suite runs on Precept, a .NET 10 test framework. Its documentation, for agents:
  https://autom3tion.github.io/precept-docs/llms.txt

  - Before writing a test, read `precept.json`, the `IPreceptStartup` class and one test in the same
    area. Match what is there: C# or Gherkin, page objects or screenplay, the tags in use.
  - Look an API up, do not guess it: ask the `precept` MCP server (`precept_explain_module`) or read
    the documentation.
  - Every assertion is awaited: `await Assert.That(x).ToBeEqualAsync(y)`. For something that takes
    time, use `Assert.Eventually(() => …)`. Never add a sleep.
  - Reach the system through `Rest`, `Browser`, `Db`, `TestData` and `Rpc`. Do not construct a client,
    browser or connection.
  - List tests with `dotnet run --project <dir> -- --list-tests`. Run some of them with
    `--precept-filter "smoke and not wip"`. A filter must not start with `@`.
  - If a run needs credentials, call `precept_explain_secrets` and use the command it gives. Do not
    open the file and do not ask for the values.
  - When a test fails, find the cause. Do not hide it with a retry, a longer timeout, less
    parallelism or a changed expected value. Report a product bug as one.
  - Finish by running what you changed, and report the result as it was.
  ```

- [ ] **Step 2: Update the other mentions.** `docs/packages/Precept.Mcp.md` drops the paragraph about the skills and links to `coding-agents.html`. The README's line for the page reads "the MCP server, `llms.txt` and an `AGENTS.md` to copy".
- [ ] **Step 3: Check the map once more** with the skill files still present: every row marked "Add" is on its page.
- [ ] **Step 4: Remove** the listed folders and files, and the `skills` job with its comment in `release-on-merge.yml`. No other job needs it.
- [ ] **Step 5: Look for leftovers.** Run: `git grep -niE "skill" -- ':!docs/superpowers' ':!CHANGELOG.md' ':!docs/site/release-notes.md'`. Expected: only the sentence about the retired skills. Then parse every file in `.github/workflows` as YAML and check that each local `uses: ./…` exists.
- [ ] **Step 6: Commit** `chore: retire the agent skills`

### Task 6: Verify the whole part

- [ ] `dotnet build Precept.slnx --no-incremental`: 0 warnings, 0 errors
- [ ] The full suite: every test passes, and there are more than the 1,277 of part 3
- [ ] `eng/verify-packages.sh`: exit 0, no `CP` error
- [ ] `eng/test-versioning.sh`, `eng/set-version.sh --check`, `eng/schema.sh --check`, `eng/release-notes.sh --check`: all pass
- [ ] The docs build passes. Every heading id in the site built from `cae5e2b` exists in the new one, with no exception.
- [ ] Serve the site and look at `migrating.html`, `upgrading.html`, `coding-agents.html` and `running.html`, wide and narrow; open `llms.txt` and one `.md`
- [ ] One fresh reviewer reads the part, with the two maps above and the old files from git

## For Sergey, by hand, after the 1.0.0 merge

Not before it: until the merge, `main` still publishes the skills, and removing the key would fail that workflow.

1. Put a note in the README of `autom3tion/precept-skills` pointing to the "Working with a coding agent" page, then archive the repository.
2. Delete the `SKILLS_DEPLOY_KEY` secret in `autom3tion/precept`, and the matching deploy key in `precept-skills` if it is still listed there.

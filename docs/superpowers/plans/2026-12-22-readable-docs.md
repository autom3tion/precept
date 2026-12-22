# Readable Docs Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Someone who has never seen Precept learns who it is for on the first screen, and finds the common case of any topic without reading the rest.

**Architecture:** The docs builder first learns to forward a heading that moved, so pages can be split without breaking a link. Then the dashboard, browsers and reporting pages become a short guide plus detail pages. The introduction and a "Why Precept" page come next, and a prose pass over the remaining pages comes last.

**Tech Stack:** Markdown, C# (`eng/DocsBuilder`, Markdig), one small script in the site theme.

**Spec:** `docs/superpowers/specs/2026-12-22-road-to-1.0-design.md`, part 5

## Global Constraints

- Every page address and heading id that exists today keeps working. nuget.org pages of released versions link to them.
- No fact is lost. A split moves text; it does not summarise away a limit, a default, an error message or a warning.
- A fact lives on one page. A guide states the common case and links to the page that owns the rest.
- Nothing is claimed about another project unless its own documentation says it.
- Only documentation, `eng/DocsBuilder`, its tests and package descriptions change. No package behaviour, template or sample changes.
- `settings-reference.md` and `release-notes.md` are generated. Their generated blocks are not edited.
- Work happens on `feat/release_10` with `docs:` commits. Nothing is pushed.

## Review Focus

- An old link such as `browsers.html#through-a-proxy`, opened with and without JavaScript, has to lead to the moved text.
- A warning that disappears in a split: "traces hold credentials", "add only folders you trust", "a boolean must be spelled out".
- A shortened guide that is now wrong because it dropped a condition ("only on a build agent", "Chromium only").
- A sentence about TUnit, SpecFlow or SpecRun that its own documentation does not support.
- A page that reads well alone but no longer says where the rest is.

## What was measured

| Page | Words | Paragraphs over 80 words | Sentences over 30 words | Decision |
| --- | --- | --- | --- | --- |
| `dashboard.md` | 8,220 | 11 | 4 | Split (Task 2) |
| `browsers.md` | 4,753 | 8 | 9 | Split (Task 3) |
| `environment-variables.md` | 4,365 | 1 | 6 | Stays whole: a list looked up by name |
| `settings-reference.md` | 4,183 | 0 | 1 | Generated |
| `azure-devops.md` | 3,673 | 3 | 7 | Stays whole: followed from top to bottom |
| `reporting.md` | 3,509 | 11 | 10 | Split (Task 4) |
| `files.md`, `screenplay.md` | about 2,250 each | 5 and 1 | 0 and 2 | Prose pass only |

Two more findings:

- `browsers.md` opens with how browsers are installed and never shows a plain one-user test.
- The site search reads only the first 6,000 characters of a page (`SiteBuilder.PlainText`). Text further down a long page cannot be found unless it is in a heading.

## How a page is written

1. The first paragraph says what the thing is for and when you need it. Code comes after it.
2. The common case comes first and complete. Options, limits and rare cases follow.
3. One idea per sentence. A sentence over 30 words or a paragraph over 80 is split, unless it is an error text or a list.
4. Say what happens, then why, if the why helps the reader choose. History of the design goes to `docs/architecture`, or is dropped if it is already there.
5. Second person, present tense, plain words. No dash used as punctuation in new or rewritten prose.
6. Headings name what the reader wants to do. An existing heading's words, and so its id, stay unless the section moves.

---

### Task 1: Moved headings, and search over whole pages

**Files:**
- Modify: `eng/DocsBuilder/SiteBuilder.cs`, `eng/DocsBuilder/theme/site.js`, `eng/DocsBuilder/theme/site.css`
- Modify: `docs/architecture/documentation-site.md`
- Test: `tests/Precept.Tests/DocsBuilderTests.cs`

**Interfaces:**
- Produces: `nav.json` accepts `"moved": { "<page>.md": { "<old id>": "<page>.md#<new id>" } }`, `Nav.Moved` of type `IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>?`. Tasks 2 to 4 fill it.

A page with entries ends with a short section, "Moved from this page": one line per entry, `<li id="old-id"><a href="new.html#new-id">New heading's text</a></li>`. Without JavaScript the browser scrolls to that line. With it, `site.js` replaces the address with the link's target when the page's hash names such a line. The section is left out of the table of contents, the search index and `llms.txt`.

- [ ] **Step 1: Write the failing tests** in the style of `BuildWritesACopyOfEachPageAndTheIndex`:
  - `MovedHeadingLeadsToItsNewPlace`: with `"moved": {"a.md": {"old": "b.md#new"}}`, `a.html` contains `id="old"` and `href="b.html#new"`, and `search-index.json` does not contain "Moved from this page".
  - `MovedHeadingsAreChecked`, three cases, each a build problem naming the entry: the target page is missing; the target heading is missing; the old id is still a heading of the page.
  - `OwnLinksDoNotUseAMovedHeading`: a page linking to `a.md#old` still fails the build, so our own links are updated rather than forwarded.
  - `SearchFindsTheEndOfALongPage`: a page of 10,000 characters whose last word is `zebra` has `zebra` in `search-index.json`.
- [ ] **Step 2: Run them.** `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*DocsBuilderTests"`. Expected: the new tests fail, the 18 existing ones pass.
- [ ] **Step 3: Implement** `Nav.Moved`, its validation, the section and the redirect. Drop the 6,000-character cut in `PlainText`.
- [ ] **Step 4: Run the tests again.** Expected: all pass. Build the site and note the size of `search-index.json`. If it is over 1 MB, bring the cut back at 40,000 characters and say so in the commit.
- [ ] **Step 5: Save the baseline** the later tasks are checked against: every `page#id` pair of the built site, into the plan's workspace as `ids-before.txt`, and a copy of `docs/site` as `site-before/`.
- [ ] **Step 6: Describe `moved` in `documentation-site.md`. Commit** `docs: forward links to headings that move`.

### Task 2: The dashboard

**Files:**
- Modify: `docs/site/dashboard.md`, `docs/site/nav.json`, and pages linking to a heading that moves
- Create: `docs/site/dashboard-runs.md`, `dashboard-projects.md`, `dashboard-variables.md`, `dashboard-security.md`

| Page | Title | Holds |
| --- | --- | --- |
| `dashboard.md`, up to 1,800 words | Watching a run | What it is for, install, start, how it finds runs and turning it off, a short tour of Runs, Grid and Projects, "When a run does not appear" |
| `dashboard-runs.md` | Dashboard: runs and history | Opening a run, History, Filtering tests, Grid, Artifacts |
| `dashboard-projects.md` | Dashboard: running tests | Adding projects, the Add folder dialog, Manage folders, what a card shows, opening a project, suites and tags, the detail panel, running, one run per project, where the list is kept, closing the dashboard |
| `dashboard-variables.md` | Dashboard: variables and settings | Run variables with everything under it, Project settings |
| `dashboard-security.md` | Dashboard: security and background use | Keep it running, what it costs a run, Security |

The guide keeps the headings `Install it`, `Start it`, `How it finds runs`, `Turning it off`, `Runs`, `History`, `Grid`, `Projects`, `Run variables`, `Security` and `When a run does not appear`. Where the detail moved, the section is two to five sentences and a link. The rest go into `moved`.

- [ ] **Step 1: Move the sections** as they are, build, and fix every link the build reports.
- [ ] **Step 2: Write the guide sections**, then edit the moved text by the writing rules. The two tables with cells over 35 words (what a card shows, the Add folder dialog) become a table of names plus short paragraphs.
- [ ] **Step 3: Add one picture** of an open run to the guide, `assets/dashboard-run.png`, taken from the sample project in the light theme at 1280 px wide. It must show no user name, home path or page key.
- [ ] **Step 4: Check for lost facts** (see "Checks for a split").
- [ ] **Step 5: Commit** `docs: split the dashboard page into a guide and details`.

### Task 3: Browsers

**Files:**
- Modify: `docs/site/browsers.md`, `docs/site/upgrading.md`, `docs/site/nav.json`, and pages linking to a heading that moves
- Create: `docs/site/browser-sessions.md`, `browser-recordings.md`, `browser-settings.md`

| Page | Title | Holds |
| --- | --- | --- |
| `browsers.md`, up to 1,300 words | Browsers | A complete one-user test first, then installing a browser, choosing one, two users in short, signing in once in short, what is recorded by default, the warning about credentials in traces |
| `browser-sessions.md` | Several users and signing in | Named sessions, page objects for two users, saved sign-ins, keeping them between runs |
| `browser-recordings.md` | Screenshots, traces and logs | What a test records, more than one tab, credentials in traces and HARs in full, console errors, downloads |
| `browser-settings.md` | Browser settings | Emulating a device, viewport size, timeouts, locale, position and permissions, protected environments, proxy, browser switches, a browser somewhere else |

The section "The Playwright version" moves to `upgrading.md` as "Playwright 1.65", because it is read when updating. The guide keeps `Which browser`, `More than one user in a scenario`, `Signing in once`, `What a test records` and `Traces and HARs hold credentials`: package pages link to three of them. The rest go into `moved`.

- [ ] **Step 1: Write the opening test** and compile it in a scratch project against the packages in `artifacts/packages`. It uses `services.AddPreceptWeb()`, `Browser.GoToAsync`, `Browser.PageAsync` and one awaited web assertion.
- [ ] **Step 2: Move the sections**, build, fix links.
- [ ] **Step 3: Write the guide sections and edit the moved text** by the writing rules.
- [ ] **Step 4: Check for lost facts.**
- [ ] **Step 5: Commit** `docs: split the browsers page into a guide and details`.

### Task 4: Reporting

**Files:**
- Modify: `docs/site/reporting.md`, `docs/site/nav.json`, `docs/packages/Precept.Reporting.*.md` where a linked heading moves
- Create: `docs/site/test-cases.md`, `docs/site/writing-a-reporter.md`

- `reporting.md` opens with: a reporter sends a run's results to where your team already looks. It keeps registering a reporter, CI and local runs, what gets attached, the Teams card, links between reports, and what reporting costs.
- `test-cases.md`, "Azure DevOps test cases", takes "Linking scenarios to Azure DevOps test cases" with its two subsections.
- `writing-a-reporter.md` takes "Writing a reporter".
- `reporting.html#linking-scenarios-to-azure-devops-test-cases`, `#who-a-run-belongs-to`, `#running-against-a-test-plan` and `#writing-a-reporter` go into `moved`.

- [ ] **Step 1: Move, build, fix links.**
- [ ] **Step 2: Rewrite the opening and the 11 long paragraphs.** "CI and local runs" starts with the rule: the shipped reporters send nothing from your own machine unless you ask.
- [ ] **Step 3: Check for lost facts. Commit** `docs: split the reporting page and say first what it is for`.

### Task 5: Who Precept is for

**Files:**
- Create: `docs/site/why-precept.md`, second in "Getting started"
- Modify: `docs/site/index.md`, `docs/site/nav.json`, `docs/site/layout.md`, `README.md`, `docs/packages/Precept.TestPlatform.md`

The home page and `README.md` open with the spec's sentence:

> Precept is a test framework built specifically for end-to-end testing on .NET. It is inspired by TUnit's modern approach and by the SpecFlow and SpecRun workflow many teams grew up with.

- `index.md` after that: a test, what comes with it, "Start here". The `ITestFramework` paragraph and the diagram move below, under "How it works". All existing headings stay.
- `README.md`: the same opening, the module list, the quick start. The rest is untouched; part 6 corrects what it says about the repository being private.
- `Precept.TestPlatform.md`: the first sentence, in one line. The other package pages already say what they are and only end with the framework's name.
- The tagline in `nav.json`: "A .NET test framework built for end-to-end testing."

`why-precept.md`, up to 700 words:

1. **What end-to-end tests need.** They are slow, share an environment, and fail for reasons outside the code. So: a setting per environment, retries that are reported as such, a limit on what runs together, evidence kept from a failure, results sent to the team.
2. **What Precept took from each.** Allowed claims, and nothing beyond them:

| Project | What may be said | Source |
| --- | --- | --- |
| TUnit | Built on Microsoft.Testing.Platform; assertions are awaited; tests run in parallel by default; tests are found at compile time | tunit.dev, introduction and framework differences |
| SpecFlow | Gherkin for .NET. It reached end of life on 31 December 2024 | reqnroll.net news, 9 January 2025 |
| Reqnroll | A reboot of SpecFlow, and what Precept uses for `.feature` files | reqnroll.net |
| SpecRun, later SpecFlow+ Runner | A runner made for SpecFlow, with parallel threads, retries of failed tests, and an order based on earlier results | Its own documentation, seen only as search excerpts: the pages now redirect elsewhere. State it in one sentence without a link |

3. **Where Precept differs.** Precept finds tests by reflection and does not order them by earlier results. Say so where the table could suggest otherwise.
4. **When to use something else.** For unit tests of a library, a unit test framework is the better choice, and both can live in one solution. Precept needs .NET 10.

- [ ] **Step 1: Check the claims about Precept** against `src/Precept.TestPlatform` and `src/Precept.Core`: how tests are discovered, the default for parallelism, how a retry is reported. Correct the page if the code says otherwise.
- [ ] **Step 2: Write the pages.** Build.
- [ ] **Step 3: Commit** `docs: say who Precept is for, and where its ideas come from`.

### Task 6: The remaining pages

**Files:** Modify every other hand-written page in `docs/site`, only where it breaks a writing rule.

- [ ] **Step 1: Openings.** `running.md` and `assertions.md` open with code, `execution-model.md` with grouping, `artifacts-and-logging.md` with a type name, `roadmap.md` with a bullet. Each gets a first paragraph that says what the page helps with.
- [ ] **Step 2: Long paragraphs and sentences** in `files.md`, `writing-tests.md`, `azure-devops.md`, `environment-variables.md`, `configuration.md`, `execution-model.md`, `startup.md`, `screenplay.md`, `project-templates.md` and `environments.md`. The dashes in `environment-variables.md` and `azure-devops.md` go in the same pass.
- [ ] **Step 3: Left over from part 4.** `upgrading.md` mentions `testconfig.json`, and a relative link to `llms.txt` builds. The build rejects it because `SiteBuilder.ValidateRendered` does not exempt `LlmsIndex.FileName`, as `RewriteLinks` does. Test first.
- [ ] **Step 4: Bring the page list in `README.md` in line with `nav.json`. Commit** `docs: open every page with what it is for`.

### Task 7: Check everything

- [ ] **Step 1:** Compare `ids-before.txt` with the new site. Every pair exists as a heading or as a `moved` line. Expected: none missing.
- [ ] **Step 2:** Measure every page again. Expected: no guide over its limit, and no paragraph over 80 words or sentence over 30 outside error texts, lists and generated blocks. List what is left, with the reason.
- [ ] **Step 3:** In the browser, wide and at 375 px: the home page, "Why Precept", the three guides and one detail page of each. Open one moved link per split page, with and without JavaScript. Search for a word from the end of a long page.
- [ ] **Step 4:** Full build with no warnings, the full test suite, `eng/verify-packages.sh`, `eng/schema.sh --check`, `eng/release-notes.sh --check`, `eng/set-version.sh --check`, and the docs build.
- [ ] **Step 5:** One fresh reviewer over the whole part, with the Review Focus above.

## Checks for a split

Run after Tasks 2, 3 and 4, against `site-before/`:

1. Every code block of the old page is in the new pages, unchanged.
2. Every `inline code` name, number with a unit, and quoted message of the old page is in the new pages.
3. Every old sentence that has no close match in the new pages is listed and read. Each is either reworded, repeated elsewhere, or design history that `docs/architecture` holds. Anything else is a lost fact and goes back.

## Where this differs from the spec

- **Reporting is split too.** The spec names the dashboard and browsers. Reporting has the most long sentences and paragraphs, and mixes setting it up with writing your own reporter.
- **Two additions.** Search over whole pages, and one picture of the dashboard. A page about a screen is easier to follow with the screen on it, at the cost of retaking the picture when the page changes.
- **SpecRun is described in one sentence.** Its documentation is no longer online, so a detailed comparison could not be checked.

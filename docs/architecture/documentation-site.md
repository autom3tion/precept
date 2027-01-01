# The documentation site

How `docs/site` is built and published.

## The shape of it

```mermaid
flowchart TD
    changelog["<b>CHANGELOG.md</b>"]
    settings["<b>The settings classes</b>"]
    site["<b>docs/site</b><br/>the pages, nav.json"]
    packages["<b>docs/packages</b><br/>a page per package"]
    builder["<b>eng/DocsBuilder</b><br/>renders and validates"]
    output[("<b>artifacts/site</b><br/>HTML, Markdown, llms.txt")]
    published["<b>autom3tion/precept-docs</b><br/>the published site"]

    changelog -->|"eng/release-notes.sh"| site
    settings -->|"eng/schema.sh"| site
    site --> builder
    packages --> builder
    builder --> output
    output -->|"publish-docs"| published
```

To build it and look at it:

```bash
dotnet run --project eng/DocsBuilder            # → artifacts/site
python3 -m http.server -d artifacts/site 8099   # then open http://localhost:8099
```

Serve it rather than opening the files: search fetches its index, which `file://` blocks.

`eng/DocsBuilder` is a small Markdig-based generator. `eng/DocsBuilder/theme` is the whole of the design: one template, one stylesheet and one script, with no framework and no CDN.

Three rules to keep:

1. **Nothing is authored in `autom3tion/precept-docs`.** It holds built output, and publishing deletes everything else except its own `CNAME` and `README.md`.
2. **A generated block is never edited in its page.** Edit its source and run the script.
3. **An address that was published keeps working.** The package pages of released versions link to the site, and nuget.org never changes those pages.

## What `nav.json` holds

| Key | What it is | What fails the build |
| --- | --- | --- |
| `groups` | The sidebar | A page that is not listed, or a listed page that does not exist |
| `summaries` | The one-line description of each page in `llms.txt` | A page without a summary, or a summary without a page |
| `files` | Files a page links to rather than renders, such as the Azure Pipelines YAML | A link to one that is not listed, the same as a link to a missing page |
| `moved` | Headings that moved to another page | An entry whose target is gone, or whose heading is still on the page |

**Summaries are written by hand.** Taking a page's first sentence was tried, and failed on the pages that open with code.

### When a heading moves to another page

List it under `moved`:

```json
"page.md": { "old-id": "new-page.md#new-id" }
```

- **The old page ends with a line for each moved heading** that carries the old id, and `site.js` follows it at once.
- **The site's own links have to use the new place.**
- **The Markdown copy of a page does not list them.** Nothing follows an anchor there, and the guides link to every page their sections moved to.

## What the build writes

- **Fenced blocks are coloured while the site is generated**, by `Highlighter`, so a page needs no highlighting library at all. An unrecognised language is left plain rather than guessed at.
- **A `mermaid` block is drawn as an inline SVG** by `Diagram`, for the same reason: Mermaid itself is a large library that would run in every reader's browser. The SVG takes its colours from the stylesheet, so it follows the theme.
- **Every page is published a second time as Markdown**, `<page>.md` beside `<page>.html`, and `llms.txt` lists them all for a coding agent. `MarkdownCopy` points links at the copies, drops heading ids and generated-block markers, and leaves fenced blocks exactly as written.

### Diagrams on a page

`Diagram` draws a small part of Mermaid: `flowchart TD`, boxes `id["…"]`, stores `id[("…")]`, and arrows with or without a label. Anything else fails the build, `subgraph` included, because a line that was skipped would leave a diagram that looks finished and is wrong.

- **Every diagram needs an `accTitle:` line**, the sentence a screen reader says instead. GitHub's Mermaid reads it too.
- **The text is measured by estimate**, on the wide side, at the font sizes in `site.css`. Change a size in both places.
- **A page shows what its reader works with, not our classes.** The diagrams here name `RunWatcher`; the one on the dashboard page says "the run record". That is why they are separate drawings.
- **Not in `docs/packages`.** Those pages are the packages' READMEs too, and nuget.org shows a `mermaid` block as code.

## The release notes

`eng/release-notes.sh` renders `CHANGELOG.md` into the generated block of `docs/site/release-notes.md`, the same splice pattern the settings reference uses. The changelog stays the one place a release is written down.

- **The page differs from the changelog in two ways.** The compare link moves below the version, and a bare `(#39)` becomes a link, which GitHub does by itself and the site does not.
- **Each version heading carries an explicit id**, such as `{#v0-11-1}`. A heading that is only digits gets an auto id of `section-3`, which every later release renumbers.
- **`release-on-merge.yml` runs the script right after `eng/changelog.sh --write`**, so the page ships in the same `chore(release):` commit. `eng/release-notes.sh --check` runs in CI.

**The version is stamped into every `.md` under `docs/`**, not a listed few, because the install snippets moved onto site pages. `eng/set-version.sh` does it, and its `--check` runs in CI.

## Publishing

The `.github/actions/publish-docs` composite action rsyncs the built site over `autom3tion/precept-docs`, with `--delete`.

**Why a second repository:** publishing began there while this repository was private. It stays because the pages of every released package on nuget.org link to that address and cannot be changed.

Two workflows call the action:

| Workflow | When |
| --- | --- |
| `docs.yml` | On a merge that touches the documentation |
| `release-on-merge.yml` | After it stamps the version |

**The second is not redundant.** The site's version badge is read out of `Directory.Build.props`. The release's own bump commit is pushed with `GITHUB_TOKEN`, which never triggers a workflow, so `docs.yml` cannot see it.

It is a composite action for the same reason `publish-packages` is: it runs inside the calling job.

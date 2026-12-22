# Global Usings and Editor Config Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Every project in this repository names its namespaces once, in a `GlobalUsings.cs`, and an `.editorconfig` records the style the code already has.

**Architecture:** A one-off script moves the `using` lines, and is not committed. The compiler proves the move: the shipped assemblies must hold the same instructions before and after. The unused-using rule, on for `src`, then fails a build when a file repeats a global using.

**Tech Stack:** C# global usings, `.editorconfig`, the SDK's own code style analyzers.

**Spec:** `docs/superpowers/specs/2026-12-22-road-to-1.0-design.md`, part 2

## Global Constraints

- Nothing in a consumer's project changes. `src/Precept.Templates/templates`, `samples`, `eng/package-tests` and `eng/dashboard-benchmark` are not touched, nor is code inside string literals.
- No package's public API changes; package validation against 0.16.0 passes.
- The `.editorconfig` causes no reformat. `dotnet format` is not run.
- Work happens on `feat/release_10`, with `chore:` commits.

## Review Focus

- A file that means a different type or extension method once more namespaces are in scope: compiled code must be identical, not only compile.
- `Precept.Dashboard.Client` compiles four files from `Precept.Core`: both projects still build.
- The comment at the top of a file (`AssemblyInfo.cs`, `Precept.Mcp/Program.cs`) belongs to the code below it: it stays, as the file's first line.
- The packed templates and the package consumer project: build as before, untouched by the new `.editorconfig`.
- A contributor adds a `using` that the project already has globally: the build says so.

## What a trial of this showed

The whole move was tried on a copy of the branch at `ddb46a4`. It removed about 1,060 lines from 282 files and added 23 `GlobalUsings.cs` files, 333 lines in all. The solution built with no warnings and all 1,268 tests passed. In the 22 assemblies outside `tests/Precept.Tests`, the only methods that differed were ones the .NET regex generator writes.

---

### Task 1: Move the usings

**Files:**
- Create: `GlobalUsings.cs` in `eng/DocsBuilder`, `tests/Precept.Tests`, `tests/Precept.Tests.Fixtures` and the 20 projects under `src` that have C# files with usings (all but `Precept.Templates`)
- Modify: every `.cs` file in those projects that has a plain `using`
- Modify: `.claude/CLAUDE.md` ("Conventions")

- [ ] **Step 1: Keep a build to compare with**

Build `Precept.slnx` from the commit before this task in a second clone outside the repository, in Debug.

- [ ] **Step 2: Move the lines**

For each project, collect the plain `using X.Y;` lines at the head of its files, delete them, and write them as `global using X.Y;` to `GlobalUsings.cs`: no duplicates, `System` namespaces first, then the rest, alphabetical in each group. Leave aliases, `using static` and `extern alias` where they are. No file may start with a blank line. Never touch text after the first namespace, type, attribute or statement, because some files hold C# inside string literals.

- [ ] **Step 3: Put back the ones that clash**

These namespaces are not global in the project named, and stay as a plain `using` in the files listed:

| Project | Namespace | Files | Clashes on |
| --- | --- | --- | --- |
| `src/Precept.Files` | `ClosedXML.Excel` | `Excel.cs`, `ExcelSheet.cs`, `ExcelWorkbook.cs` | `LoadOptions` with `System.Xml.Linq` |
| `src/Precept.TestPlatform` | `Microsoft.Testing.Platform.Services` | `PreceptTestApplication.cs` | `GetService<T>` with `Microsoft.Extensions.DependencyInjection` |
| `tests/Precept.Tests` | `MudBlazor` | `DashboardClientThemeTests.cs` | `Severity` with `Precept.Mcp.Diagnostics` |
| `tests/Precept.Tests` | `Precept.Mcp.Schema` | `SettingsSchemaTests.cs` | `SettingsSchema` with `Precept.Dashboard.Projects` |

`SettingsSchemaTests.cs` also needs `using SettingsSchema = Precept.Mcp.Schema.SettingsSchema;`. A file's own `using` does not win over a global one; an alias does.

- [ ] **Step 4: Drop the ones nothing uses**

`System.Net.Http.Headers` from `Precept.Api`, `System.Text` from `Precept.Dashboard.Shared`, and `System.Text.Json.Serialization` from `Precept.Dashboard`.

- [ ] **Step 5: Build**

Run: `dotnet build Precept.slnx`
Expected: 0 warnings, 0 errors.

Run: `git grep -nE '^using [A-Za-z_][A-Za-z0-9_.]*;' -- src tests eng/DocsBuilder ':!src/Precept.Templates'`
Expected: exactly the six files in the table above.

- [ ] **Step 6: Prove that the compiled code did not change**

With a throwaway program outside the repository, read both builds of each project's assembly through `System.Reflection.Metadata` and compare, method by method in order, the name and the IL bytes.
Expected: the same number of methods everywhere, and no difference outside `System.Text.RegularExpressions.Generated`. `Precept.Tests.dll` is exempt: it is not shipped, and its tests are its proof.

- [ ] **Step 7: Run the tests**

Run: `tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests`
Expected: 1,268 passed.

- [ ] **Step 8: Write the convention down**

One bullet under "Conventions" in `.claude/CLAUDE.md`: a namespace goes in the project's `GlobalUsings.cs`; a plain `using` in a file means that the namespace clashes with another in that project; and the templates, the sample and the package tests keep their usings, because they show a consumer's code.

- [ ] **Step 9: Commit**

```bash
git add src tests eng/DocsBuilder .claude/CLAUDE.md
git commit -m "chore: name each project's namespaces once"
```

### Task 2: The editor config

**Files:**
- Create: `.editorconfig`
- Create: `eng/package-tests/.editorconfig`, `eng/package-tests/Directory.Build.targets`

**Interfaces:**
- Consumes: Task 1's usings. The unused-using rule fails the build before Task 1 is done.

- [ ] **Step 1: Add the root `.editorconfig`**

Checked against the whole solution: it builds with no warnings.

```ini
root = true

[*]
charset = utf-8
end_of_line = lf
insert_final_newline = true
trim_trailing_whitespace = true
indent_style = space
indent_size = 2

[*.sh]
indent_style = tab

[*.cs]
indent_size = 4
csharp_style_namespace_declarations = file_scoped:warning
csharp_using_directive_placement = outside_namespace:warning
dotnet_sort_system_directives_first = true
csharp_prefer_braces = true:suggestion
csharp_style_var_for_built_in_types = true:suggestion
csharp_style_var_when_type_is_apparent = true:suggestion
csharp_style_var_elsewhere = true:suggestion
dotnet_style_qualification_for_field = false:warning
dotnet_style_qualification_for_property = false:warning
dotnet_style_qualification_for_method = false:warning
dotnet_style_qualification_for_event = false:warning
dotnet_style_require_accessibility_modifiers = for_non_interface_members:warning

dotnet_naming_rule.private_fields.symbols = private_fields
dotnet_naming_rule.private_fields.style = underscore_camel
dotnet_naming_rule.private_fields.severity = warning
dotnet_naming_symbols.private_fields.applicable_kinds = field
dotnet_naming_symbols.private_fields.applicable_accessibilities = private
dotnet_naming_style.underscore_camel.required_prefix = _
dotnet_naming_style.underscore_camel.capitalization = camel_case

[src/**.cs]
dotnet_diagnostic.IDE0005.severity = warning
```

Add comments for the two choices that are not obvious. Braces are a suggestion, because three places in `ProjectsHub.cs` leave them out. The unused-using rule covers `src` alone, because it needs documentation files, which the sample and the test fixtures do not generate.

- [ ] **Step 2: Keep it out of the consumer project**

`eng/package-tests` stands in for somebody else's repository, and already has an empty `Directory.Build.props` for that reason. Give it an `.editorconfig` holding only `root = true`, and an empty `Directory.Build.targets`, which part 1 made necessary. Each says why in a comment, as the props file does.

- [ ] **Step 3: Check that the rule guards the convention**

Make each edit to `src/Precept.Data/Db.cs`, run `dotnet build src/Precept.Data`, then undo it.

- `using System.Data;` as the first line, which repeats a global. Expected: fails with `IDE0005`.
- `using System.Threading.Channels;` as the first line, which nothing uses. Expected: fails with `IDE0005`.

- [ ] **Step 4: Run everything**

Build first, then the rest side by side.

Run: `dotnet build Precept.slnx`
Expected: 0 warnings, 0 errors.

Run: `tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests`, `eng/verify-packages.sh`, `eng/schema.sh --check --configuration Debug --no-build`, `eng/test-versioning.sh`, and `dotnet run --project eng/DocsBuilder --no-build`
Expected: all succeed, with no `CP` error from the packing.

- [ ] **Step 5: Commit**

```bash
git add .editorconfig eng/package-tests
git commit -m "chore: record the code style in an editorconfig"
```
